using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Jobs;
using NSubstitute;

namespace NexusMods.Networking.HttpDownloader.Tests;

public class DownloadIntegrityTests
{
    private sealed class FakeHttp(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(answer(request));
    }

    [Theory]
    [InlineData("GET", 429, 2)]
    [InlineData("HEAD", 503, 2)]
    [InlineData("POST", 503, 1)]
    [InlineData("GET", 404, 1)]
    [InlineData("HEAD", 405, 1)]
    public async Task RetriesTransientReadsOnceWhenTheNextAttemptSucceeds(string method, int status, int calls)
    {
        var count = 0;
        var delays = new List<TimeSpan>();
        using var client = new HttpClient(new ReadRetryHandler(new FakeHttp(_ =>
        {
            var result = new HttpResponseMessage(++count == 1 ? (HttpStatusCode)status : HttpStatusCode.OK);
            result.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(5));
            return result;
        }), (delay, _) => { delays.Add(delay); return Task.CompletedTask; }));
        using var request = new HttpRequestMessage(new HttpMethod(method), "https://example.invalid/archive");
        using var response = await client.SendAsync(request);
        count.Should().Be(calls);
        if (calls == 2) delays.Should().Equal(TimeSpan.FromSeconds(5));
        else delays.Should().BeEmpty();
        ((int)response.StatusCode).Should().Be(calls == 2 ? 200 : status);
    }

    [Fact]
    public async Task PersistentServerFailureHasABoundedRetryBudget()
    {
        var count = 0;
        using var client = new HttpClient(new ReadRetryHandler(new FakeHttp(_ =>
        {
            count++;
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        }), (_, _) => Task.CompletedTask));
        using var response = await client.GetAsync("https://example.invalid/file");
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        count.Should().Be(4);
    }

    [Fact]
    public async Task CancellingDuringBackoffPreventsAnotherRequest()
    {
        using var cancel = new CancellationTokenSource();
        var count = 0;
        using var client = new HttpClient(new ReadRetryHandler(new FakeHttp(_ =>
        {
            count++;
            return new HttpResponseMessage(HttpStatusCode.RequestTimeout);
        }), (_, _) => { cancel.Cancel(); return Task.CompletedTask; }));
        var action = () => client.GetAsync("https://example.invalid/file", cancel.Token);
        await action.Should().ThrowAsync<OperationCanceledException>();
        count.Should().Be(1);
    }

    private static HttpResponseMessage Reply(string data, int size, string tag, HttpStatusCode status = HttpStatusCode.OK)
    {
        var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(data)) };
        response.Content.Headers.ContentLength = size;
        response.Headers.AcceptRanges.Add("bytes");
        response.Headers.ETag = new EntityTagHeaderValue($"\"{tag}\"");
        return response;
    }

    [Theory]
    [InlineData("resume", "abcdef")]
    [InlineData("ignored", "uvwxyz")]
    [InlineData("replaced", "abcdefg")]
    [InlineData("invalid", "")]
    [InlineData("noValidator", "abcdef")]
    public async Task TestResuming(string mode, string expected)
    {
        var count = 0;
        using var client = new HttpClient(new FakeHttp(request =>
        {
            var second = count != 0;
            var replaced = second && mode == "replaced";
            if (request.Method == HttpMethod.Head)
            {
                var response = Reply("", replaced ? 7 : 6, replaced ? "B" : "A");
                if (mode == "noValidator") response.Headers.ETag = null;
                return response;
            }
            count++;
            if (!second) return Reply("abc", 6, "A");
            if (replaced || mode == "noValidator")
            {
                request.Headers.Range.Should().BeNull();
                return Reply(expected, expected.Length, replaced ? "B" : "A");
            }
            request.Headers.Range!.ToString().Should().Be("bytes=3-5");
            request.Headers.IfRange!.EntityTag!.Tag.Should().Be("\"A\"");
            if (mode == "ignored") return Reply(expected, expected.Length, "B");
            var partial = Reply("def", 3, "A", HttpStatusCode.PartialContent);
            partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(mode == "invalid" ? 2 : 3, 5, 6);
            return partial;
        }));
        var context = Substitute.For<IJobContext<HttpDownloadJob>>();
        using var temporary = new TemporaryFileManager(FileSystem.Shared);
        await using var output = temporary.CreateFile();
        var job = NewJob(client, output.Path);
        var run = () => job.StartAsyncImpl(context).AsTask();
        await run.Should().ThrowAsync<HttpIOException>();
        File.ReadAllText(output.Path.ToString()).Should().Be("abc");
        ((IHttpDownloadState)job.GetJobStateData()!).TotalBytesDownloaded.Value.Should().Be(3);

        if (mode == "invalid")
        {
            await run.Should().ThrowAsync<HttpIOException>();
            File.ReadAllText(output.Path.ToString()).Should().Be("abc");
        }
        else
        {
            await run();
            File.ReadAllText(output.Path.ToString()).Should().Be(expected);
            ((IHttpDownloadState)job.GetJobStateData()!).TotalBytesDownloaded.Value.Should().Be((ulong)expected.Length);
        }
    }

    [Fact]
    public async Task HeadNotSupportedUsesGetAndTruncatesPreviousFile()
    {
        using var client = new HttpClient(new FakeHttp(request => request.Method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.MethodNotAllowed)
            : Reply("ok", 2, "C")));
        using var temporary = new TemporaryFileManager(FileSystem.Shared);
        await using var output = temporary.CreateFile();
        await File.WriteAllTextAsync(output.Path.ToString(), "old file");
        var job = NewJob(client, output.Path);
        await job.StartAsyncImpl(Substitute.For<IJobContext<HttpDownloadJob>>());
        File.ReadAllText(output.Path.ToString()).Should().Be("ok");
    }

    [Theory]
    [InlineData("same")]
    [InlineData("different")]
    [InlineData("changedPrefix")]
    [InlineData("validatorGone")]
    [InlineData("brokenRecord")]
    public async Task RestartsResumeOnlyAnIntactPrefixOfTheSameRemoteFile(string mode)
    {
        var calls = 0;
        using var http = new HttpClient(new FakeHttp(request =>
        {
            if (request.Method == HttpMethod.Head)
            {
                var meta = Reply("", 6, calls > 0 && mode == "different" ? "B" : "A");
                if (calls > 0 && mode == "validatorGone") meta.Headers.ETag = null;
                return meta;
            }

            if (++calls == 1) return Reply("abc", 6, "A");
            if (mode != "same")
            {
                request.Headers.Range.Should().BeNull();
                return Reply("abcdef", 6, mode == "different" ? "B" : "A");
            }
            request.Headers.Range!.ToString().Should().Be("bytes=3-5");
            request.Headers.IfRange!.EntityTag!.Tag.Should().Be("\"A\"");
            var tail = Reply("def", 3, "A", HttpStatusCode.PartialContent);
            tail.Content.Headers.ContentRange = new ContentRangeHeaderValue(3, 5, 6);
            return tail;
        }));
        var context = Substitute.For<IJobContext<HttpDownloadJob>>();
        using var temporary = new TemporaryFileManager(FileSystem.Shared);
        await using var output = temporary.CreateFile();
        var checkpoint = output.Path.ToString() + ".resume";
        try
        {
            var job = NewJob(http, output.Path) with { ResumeFromDisk = true };
            await FluentActions.Awaiting(() => job.StartAsyncImpl(context).AsTask()).Should().ThrowAsync<HttpIOException>();
            new FileInfo(checkpoint).Length.Should().Be(32);
            if (mode == "changedPrefix") await File.WriteAllTextAsync(output.Path.ToString(), "xyz");
            if (mode == "brokenRecord") await File.WriteAllTextAsync(checkpoint, "bad");
            var restarted = NewJob(http, output.Path) with { ResumeFromDisk = true };
            await restarted.StartAsyncImpl(context);
            File.ReadAllText(output.Path.ToString()).Should().Be("abcdef");
        }
        finally { File.Delete(checkpoint); }
    }

    [Fact]
    public async Task MismatchedGetAndHeadNeverWriteAnInvalidCheckpoint()
    {
        using var http = new HttpClient(new FakeHttp(request => request.Method == HttpMethod.Head
            ? Reply("", 6, "A") : Reply("xyz", 6, "B")));
        var context = Substitute.For<IJobContext<HttpDownloadJob>>();
        using var temporary = new TemporaryFileManager(FileSystem.Shared);
        await using var output = temporary.CreateFile();
        var job = NewJob(http, output.Path) with { ResumeFromDisk = true };
        await FluentActions.Awaiting(() => job.StartAsyncImpl(context).AsTask()).Should().ThrowAsync<HttpIOException>();
        new FileInfo(output.Path.ToString()).Length.Should().Be(0);
        File.Exists(output.Path.ToString() + ".resume").Should().BeFalse();
    }

    [Fact]
    public async Task DroppedHttpConnectionTransfersOnlyTheMissingSuffixAfterRestart()
    {
        // Real HTTP framing on an ephemeral loopback port. No account, external network or game files.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var ct = timeout.Token;
        var data = new byte[256 * 1024 + 41];
        new Random(42).NextBytes(data);
        const int partial = 98305;
        var url = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/archive.zip");
        async Task Serve()
        {
            for (var round = 0; round < 4; round++)
            {
                using var connection = await listener.AcceptTcpClientAsync(ct);
                await using var stream = connection.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var request = await reader.ReadLineAsync(ct);
                var head = round % 2 == 0;
                request.Should().StartWith(head ? "HEAD " : "GET ");
                var headers = new List<string>();
                while (await reader.ReadLineAsync(ct) is { Length: > 0 } line) headers.Add(line);
                var resume = round == 3;
                if (resume)
                {
                    headers.Should().Contain($"Range: bytes={partial}-{data.Length - 1}");
                    headers.Should().Contain("If-Range: \"archive-v1\"");
                }
                var status = resume ? "206 Partial Content" : "200 OK";
                var range = resume ? $"Content-Range: bytes {partial}-{data.Length - 1}/{data.Length}\r\n" : "";
                var count = resume ? data.Length - partial : data.Length;
                var reply = $"HTTP/1.1 {status}\r\nConnection: close\r\nAccept-Ranges: bytes\r\nETag: \"archive-v1\"\r\n" +
                    $"Content-Length: {count}\r\n{range}\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), ct);
                if (!head) await stream.WriteAsync(resume ? data.AsMemory(partial) : data.AsMemory(0, partial), ct);
            }
        }

        var serving = Serve();
        var context = Substitute.For<IJobContext<HttpDownloadJob>>();
        context.CancellationToken.Returns(ct);
        using var temporary = new TemporaryFileManager(FileSystem.Shared);
        await using var output = temporary.CreateFile();
        async Task Transfer()
        {
            using var client = new HttpClient(new HttpClientHandler { UseProxy = false });
            var job = NewJob(client, output.Path) with { Uri = url, ResumeFromDisk = true };
            await job.StartAsyncImpl(context);
        }
        var destination = output.Path.ToString();
        try
        {
            await FluentActions.Awaiting(Transfer).Should().ThrowAsync<HttpRequestException>();
            new FileInfo(destination).Length.Should().Be(partial);
            new FileInfo(destination + ".resume").Length.Should().Be(32);
            await Transfer();
            await serving;
            File.ReadAllBytes(destination).AsSpan().SequenceEqual(data).Should().BeTrue();
        }
        finally
        {
            await timeout.CancelAsync();
            File.Delete(destination + ".resume");
        }
    }

    private static HttpDownloadJob NewJob(HttpClient client, AbsolutePath target) => new()
    {
        Client = client, Uri = new Uri("https://test.invalid/file"), DownloadPageUri = new Uri("https://test.invalid/"),
        Destination = target, Logger = NullLogger.Instance,
    };
}
