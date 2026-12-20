using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Jobs;
using NSubstitute;

namespace NexusMods.Networking.HttpDownloader.Tests;

public sealed class DownloadPublicationTests
{
    private static readonly Md5Value Abc = Md5Value.From(Convert.FromHexString("900150983CD24FB0D6963F7D28E17F72"));

    private sealed class Server(Func<HttpMethod, HttpResponseMessage> action) : HttpMessageHandler
    {
        internal List<HttpMethod> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add(request.Method);
            return Task.FromResult(action(request.Method));
        }
    }

    private static HttpResponseMessage Content(HttpMethod method, string body = "abc")
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(method == HttpMethod.Head ? [] : System.Text.Encoding.ASCII.GetBytes(body)),
        };
        response.Content.Headers.ContentLength = body.Length;
        return response;
    }

    private static HttpDownloadJob Job(HttpClient client, AbsolutePath path) => new()
    {
        Client = client, Destination = path, Logger = NullLogger.Instance,
        Uri = new Uri("https://example.invalid/file?key=private-test-marker"),
        DownloadPageUri = new Uri("https://example.invalid/"),
    };

    private static Task<AbsolutePath> RunAsync(HttpDownloadJob job) =>
        job.StartAsync(Substitute.For<IJobContext<HttpDownloadJob>>()).AsTask();

    [Fact]
    public async Task BadDigestCannotReplaceThePreviousArchive()
    {
        using var server = new Server(method => Content(method, "abd"));
        using var client = new HttpClient(server);
        using var temp = new TemporaryFileManager(FileSystem.Shared);
        await using var folder = temp.CreateFolder();
        var path = folder.Path.Combine("обновление.zip");
        await path.WriteAllTextAsync("prior");
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(Job(client, path) with { SourceMd5 = Abc }));
        Assert.Contains("checksum", error.Message);
        Assert.DoesNotContain("private-test-marker", error.ToString());
        Assert.Equal("prior", await path.ReadAllTextAsync());
        Assert.Equal(path, Assert.Single(folder.Path.EnumerateFiles()));
        Assert.Equal([HttpMethod.Head, HttpMethod.Get], server.Calls);
    }

    [Fact]
    public async Task VerifiedContentsReplaceThePreviousArchive()
    {
        using var server = new Server(method => Content(method));
        using var client = new HttpClient(server);
        using var temp = new TemporaryFileManager(FileSystem.Shared);
        await using var folder = temp.CreateFolder();
        var path = folder.Path.Combine("архив.zip");
        await path.WriteAllTextAsync("prior");
        var result = await RunAsync(Job(client, path) with { SourceMd5 = Abc, ExpectedBytes = 3 });
        Assert.Equal(path, result);
        Assert.Equal("abc", await result.ReadAllTextAsync());
        Assert.Equal(path, Assert.Single(folder.Path.EnumerateFiles()));
        Assert.Equal([HttpMethod.Head, HttpMethod.Get], server.Calls);
    }

    [Fact]
    public async Task SourceLengthIsCheckedEvenWhenHeadIsUnsupported()
    {
        using var server = new Server(method => method == HttpMethod.Head
            ? new HttpResponseMessage(HttpStatusCode.MethodNotAllowed) : Content(method));
        using var client = new HttpClient(server);
        using var temp = new TemporaryFileManager(FileSystem.Shared);
        await using var file = temp.CreateFile();
        await file.Path.WriteAllTextAsync("prior");
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => RunAsync(Job(client, file.Path) with { ExpectedBytes = 4 }));
        Assert.Contains("length", error.Message);
        Assert.Equal("prior", await file.Path.ReadAllTextAsync());
        Assert.Equal([HttpMethod.Head, HttpMethod.Get], server.Calls);
    }

    [Fact]
    public async Task AccountChangedDuringBackoffCannotReuseSignedLink()
    {
        var current = true;
        using var server = new Server(method => method == HttpMethod.Head
            ? Content(method) : new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var client = new HttpClient(new ReadRetryHandler(server, (_, _) =>
        {
            current = false;
            return Task.CompletedTask;
        }));
        using var temp = new TemporaryFileManager(FileSystem.Shared);
        await using var file = temp.CreateFile();
        await file.Path.WriteAllTextAsync("prior");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(Job(client, file.Path) with { AccountIsCurrent = () => current }));
        Assert.Contains("account", error.Message);
        Assert.DoesNotContain("private-test-marker", error.ToString());
        Assert.Equal([HttpMethod.Head, HttpMethod.Get], server.Calls);
        Assert.Equal("prior", await file.Path.ReadAllTextAsync());
    }

    [Fact]
    public async Task DifferentAccountCannotPublishAReceivedResponse()
    {
        var session = 1;
        using var server = new Server(method =>
        {
            if (method == HttpMethod.Get) session++;
            return Content(method);
        });
        using var client = new HttpClient(server);
        using var temp = new TemporaryFileManager(FileSystem.Shared);
        await using var file = temp.CreateFile();
        await file.Path.WriteAllTextAsync("prior");
        await Assert.ThrowsAsync<InvalidOperationException>(() => RunAsync(Job(client, file.Path) with { AccountIsCurrent = () => session == 1 }));
        Assert.Equal("prior", await file.Path.ReadAllTextAsync());
        Assert.Equal([HttpMethod.Head, HttpMethod.Get], server.Calls);
    }

    [Fact]
    public void AllHttpOperationsShareOneAttemptLimit()
    {
        var budget = new DownloadBudget(null, TimeProvider.System);
        for (var i = 0; i < 8; i++)
        {
            using var request = new HttpRequestMessage(i % 2 == 0 ? HttpMethod.Get : HttpMethod.Head, "https://example.invalid");
            budget.Begin(request);
            Assert.True(request.Options.TryGetValue(DownloadBudget.Key, out var stored));
            Assert.Same(budget, stored);
        }
        using var excess = new HttpRequestMessage(HttpMethod.Head, "https://example.invalid");
        Assert.Throws<IOException>(() => budget.Begin(excess));
        Assert.False(budget.CanRetry(TimeSpan.Zero));
    }

    [Fact]
    public async Task ServerDelayCannotExceedTheRemainingRetryWindow()
    {
        using var server = new Server(_ =>
        {
            var reply = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            reply.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(3));
            return reply;
        });
        var waits = 0;
        using var client = new HttpClient(new ReadRetryHandler(server, (_, _) =>
        {
            waits++;
            return Task.CompletedTask;
        }));
        using var temp = new TemporaryFileManager(FileSystem.Shared);
        await using var file = temp.CreateFile();
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => RunAsync(Job(client, file.Path)));
        Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
        Assert.Equal(0, waits);
        Assert.Equal(HttpMethod.Head, Assert.Single(server.Calls));
    }
}
