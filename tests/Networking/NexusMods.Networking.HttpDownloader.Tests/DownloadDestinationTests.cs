using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Jobs;
using NSubstitute;

namespace NexusMods.Networking.HttpDownloader.Tests;

public sealed class DownloadDestinationTests
{
    private sealed class Server(HttpStatusCode status) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var head = request.Method == HttpMethod.Head;
            var response = new HttpResponseMessage(head ? HttpStatusCode.OK : status)
            {
                Content = new ByteArrayContent(head ? [] : "abc"u8.ToArray()),
            };
            response.Content.Headers.ContentLength = 6;
            return Task.FromResult(response);
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, false)]
    [InlineData(HttpStatusCode.Forbidden, true)]
    [InlineData(HttpStatusCode.OK, false)]
    [InlineData(HttpStatusCode.OK, true)]
    public async Task FailedGetCannotDestroyAnExistingFile(HttpStatusCode status, bool resume)
    {
        using var handler = new Server(status);
        using var client = new HttpClient(handler);
        using var temp = new TemporaryFileManager(FileSystem.Shared);
        await using var folder = temp.CreateFolder();
        var file = folder.Path.Combine("archive.zip");
        await file.WriteAllTextAsync("prior archive");
        var job = new HttpDownloadJob
        {
            Client = client, Destination = file, Logger = NullLogger.Instance, ResumeFromDisk = resume,
            Uri = new Uri("https://example.invalid/file"), DownloadPageUri = new Uri("https://example.invalid/"),
        };
        var error = await Record.ExceptionAsync(() => job.StartAsyncImpl(Substitute.For<IJobContext<HttpDownloadJob>>()).AsTask());
        if (status == HttpStatusCode.Forbidden)
            Assert.Equal(status, Assert.IsType<HttpRequestException>(error).StatusCode);
        else
            Assert.IsType<HttpIOException>(error);
        Assert.Equal(2, handler.Requests);
        Assert.Equal("prior archive", await file.ReadAllTextAsync());
        Assert.Equal(file, Assert.Single(folder.Path.EnumerateFiles()));
    }
}
