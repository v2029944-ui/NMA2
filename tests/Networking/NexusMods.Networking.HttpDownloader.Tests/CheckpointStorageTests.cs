using System.Net.Http.Headers;
using System.Security.Cryptography;
using NexusMods.Paths;

namespace NexusMods.Networking.HttpDownloader.Tests;

public class CheckpointStorageTests
{
    [Fact]
    public async Task CheckpointBelongsToTheDestinationFileSystemAndOnlyValidatesTheSavedPrefix()
    {
        IFileSystem fs = new InMemoryFileSystem();
        var folder = fs.FromUnsanitizedFullPath(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        folder.CreateDirectory();
        var path = folder.Combine("chunk.part");
        var sidecar = folder.Combine("chunk.part.resume");
        var state = new HttpDownloadState
        {
            AcceptRanges = true,
            ContentLength = Size.FromLong(9),
            ETag = new EntityTagHeaderValue("\"v1\""),
        };
        using var partial = new MemoryStream("abc"u8.ToArray());
        await DownloadCheckpoint.Save(path, partial, state);

        Assert.True(sidecar.FileExists);
        Assert.Equal(SHA256.HashData("9/3/\"v1\"abc"u8), await sidecar.ReadAllBytesAsync());
        Assert.Equal(3L, await DownloadCheckpoint.Resume(path, partial, state, CancellationToken.None));
        partial.Position = 0;
        partial.WriteByte(0);
        Assert.Equal(0L, await DownloadCheckpoint.Resume(path, partial, state, CancellationToken.None));
        Assert.False(Directory.Exists(folder.GetFullPath()));
    }
}
