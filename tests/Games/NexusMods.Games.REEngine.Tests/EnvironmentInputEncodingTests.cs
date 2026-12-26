using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class EnvironmentInputEncodingTests
{
    [Fact]
    public async Task AnUnpairedSurrogateCannotSelectTheExistingReplacementCharacterPath()
    {
        var temp = Directory.CreateTempSubdirectory("re-utf16-");
        try
        {
            var prefix = temp.FullName + Path.DirectorySeparatorChar + "тест-";
            var replacement = prefix + "\ufffd.zip";
            var baseline = "synthetic file"u8.ToArray();
            await File.WriteAllBytesAsync(replacement, baseline);
            var ordinary = await ReLocalReader.ReadAsync(replacement, 100, CancellationToken.None);
            Assert.Equal(ReEvidenceStatus.Observed, ordinary.Status);
            Assert.Equal(baseline, ordinary.Bytes.ToArray());

            foreach (var malformed in new[] { "\ud800", "\udfff" })
            {
                var file = prefix + malformed + ".zip";
                var read = await ReLocalReader.ReadAsync(file, 100, CancellationToken.None);
                Assert.Equal(ReEvidenceStatus.UnsafePath, read.Status);
                Assert.True(read.Bytes.IsEmpty);
                Assert.Equal(ReEvidenceStatus.UnsafePath, ReLocalReader.InspectDirectory(prefix + malformed).Status);
                var archive = await RePackageReader.ReadAsync(file);
                Assert.Equal(RePackageReadStatus.UnsafePath, archive.Status);
                Assert.False(archive.Tree.Complete);
                Assert.Null(archive.Tree.Sha256);
                Assert.Null(archive.SourceBytes);
            }

            var valid = prefix + "\ud83d\ude80.zip";
            await File.WriteAllBytesAsync(valid, "second"u8.ToArray());
            var second = await ReLocalReader.ReadAsync(valid, 100, CancellationToken.None);
            Assert.Equal(ReEvidenceStatus.Observed, second.Status);
            Assert.Equal("second"u8.ToArray(), second.Bytes.ToArray());
            Assert.Equal(baseline, await File.ReadAllBytesAsync(replacement));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
