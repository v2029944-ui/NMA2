using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Jobs;
using NSubstitute;

namespace NexusMods.Networking.HttpDownloader.Tests;

public sealed class PartialContentMetadataTests
{
    [Fact]
    public Task MissingRangeCannotAppend() =>
        RejectThenResumeAsync(response => response.Content.Headers.ContentRange = null);

    [Fact]
    public Task WrongTotalCannotAppend() =>
        RejectThenResumeAsync(response => response.Content.Headers.ContentRange = new ContentRangeHeaderValue(3, 5, 7));

    [Fact]
    public Task WrongEndCannotAppend() =>
        RejectThenResumeAsync(response => response.Content.Headers.ContentRange = new ContentRangeHeaderValue(3, 4, 6));

    [Fact]
    public Task ShortRangeWithoutContentLengthCannotAppend() =>
        RejectThenResumeAsync(response =>
        {
            response.Content.Dispose();
            response.Content = new ByteArrayContent(Encoding.ASCII.GetBytes("XY"));
            response.Content.Headers.ContentLength = null;
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(3, 4, 6);
            Assert.Null(response.Content.Headers.ContentLength);
        });

    [Fact]
    public Task ChangedTagCannotAppend() =>
        RejectThenResumeAsync(response => response.Headers.ETag = new EntityTagHeaderValue("\"other\""));

    private static async Task RejectThenResumeAsync(Action<HttpResponseMessage> invalidate)
    {
        using var files = new TemporaryFileManager(FileSystem.Shared);
        await using var folder = files.CreateFolder();
        var target = folder.Path.Combine("archive.zip");
        var checkpoint = HttpDownloadJob.CheckpointPath(target);
        using var server = new InterruptedTransfer(invalidate);
        using var client = new HttpClient(server);

        // Use fresh jobs so successful recovery must use the persisted prefix, not the in-memory offset.
        Task<AbsolutePath> DownloadAsync()
        {
            var job = new HttpDownloadJob
            {
                Client = client,
                Destination = target,
                Logger = NullLogger.Instance,
                Uri = new Uri("https://test.invalid/archive.zip"),
                DownloadPageUri = new Uri("https://test.invalid/"),
                ResumeFromDisk = true,
            };
            return job.StartAsyncImpl(Substitute.For<IJobContext<HttpDownloadJob>>()).AsTask();
        }

        var interrupted = await Assert.ThrowsAsync<HttpIOException>(DownloadAsync);
        Assert.Equal(HttpRequestError.ResponseEnded, interrupted.HttpRequestError);
        Assert.Equal("abc", File.ReadAllText(target.ToString()));
        var original = File.ReadAllBytes(checkpoint.ToString());
        Assert.NotEmpty(original);

        var rejected = await Assert.ThrowsAsync<HttpIOException>(DownloadAsync);
        Assert.Equal(HttpRequestError.InvalidResponse, rejected.HttpRequestError);
        Assert.Equal("abc", File.ReadAllText(target.ToString()));
        Assert.Equal(original, File.ReadAllBytes(checkpoint.ToString()));

        Assert.Equal(target, await DownloadAsync());
        Assert.Equal("abcdef", File.ReadAllText(target.ToString()));
        Assert.Equal(3, server.Requests);
    }

    private sealed class InterruptedTransfer(Action<HttpResponseMessage> invalidate) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Head)
                return Task.FromResult(Reply(HttpStatusCode.OK, "", 6));

            Assert.Equal(HttpMethod.Get, request.Method);
            if (++Requests == 1)
            {
                Assert.Null(request.Headers.Range);
                return Task.FromResult(Reply(HttpStatusCode.OK, "abc", 6));
            }

            Assert.Equal("bytes=3-5", request.Headers.Range?.ToString());
            Assert.Equal("\"original\"", request.Headers.IfRange?.EntityTag?.Tag);
            var partial = Reply(HttpStatusCode.PartialContent, Requests == 2 ? "XYZ" : "def", 3);
            partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(3, 5, 6);
            if (Requests == 2) invalidate(partial);
            return Task.FromResult(partial);
        }

        private static HttpResponseMessage Reply(HttpStatusCode status, string body, long length)
        {
            var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(Encoding.ASCII.GetBytes(body)) };
            response.Content.Headers.ContentLength = length;
            response.Headers.AcceptRanges.Add("bytes");
            response.Headers.ETag = new EntityTagHeaderValue("\"original\"");
            return response;
        }
    }
}
