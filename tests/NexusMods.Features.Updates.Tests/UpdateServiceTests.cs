using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Workbench;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NSubstitute;

namespace NexusMods.Features.Updates.Tests;

public class UpdateServiceTests
{
    [Fact]
    public void NonUiConsumersShareTheSameUpdateSession()
    {
        var catalog = Substitute.For<IUpdateCatalog>();
        using var services = new ServiceCollection().AddSingleton(catalog).AddModUpdates().BuildServiceProvider();
        Assert.Same(catalog, services.GetRequiredService<IUpdatePlanner>());
        Assert.Same(catalog, services.GetRequiredService<IUpdateQueue>());
        Assert.Same(catalog, services.GetRequiredService<IUpdateHistory>());
        Assert.IsType<ArchiveReviewer>(services.GetRequiredService<IArchiveReview>());
        Assert.DoesNotContain(typeof(IUpdatePlanner).Assembly.GetReferencedAssemblies(),
            a => a.Name?.StartsWith("Avalonia", StringComparison.Ordinal) == true || a.Name == "NexusMods.App.UI");
    }

    [Fact]
    public void OnlyAvailableStableReleasesOfTheSameVariantMayReplaceAnUnpinnedArchive()
    {
        static ModRelease Release(ulong id, string version, string family = "bridge") =>
            new(LibraryItemId.From(EntityId.From(id)), "example.zip", 10, DateTimeOffset.UnixEpoch,
                new ModDetails("Example", family, version), [], false, null, null);
        var old = Release(1, "1.0");
        var next = Release(2, "2.0");
        var pinned = Release(6, "1.1") with { Pinned = true };
        var rows = VersionCatalog.Compare([old, next, Release(3, "3.0-beta"),
            Release(4, "4.0", "optional"), Release(5, "5.0") with { Available = false }, pinned],
            new Dictionary<EntityId, NexusMods.Abstractions.NexusModsLibrary.NexusModsFileMetadata.ReadOnly>(), null);
        var clean = Assert.Single(rows, row => row.CanClean);
        Assert.Same(old, clean.File);
        Assert.Same(next, clean.Next);
        Assert.DoesNotContain(rows, row => row.HasUpdate);
    }

    [Fact]
    public async Task RescanChecksContentOrderAndExtensionAndNeverTrustsAModifiedReport()
    {
        using var root = new TemporaryFolder();
        var a = root.File("a.zip", "example-a");
        var b = root.File("b.zip", "example-b");
        var c = root.File("c.7z", "example-c");
        var scans = 0;
        var reviewer = new ArchiveReviewer((paths, _, _) =>
        {
            scans++;
            return Task.FromResult(new ReviewReport(ArchiveReview.Protocol, paths.Select(path =>
                new ArchiveSummary(1, 12, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), [])).ToArray(),
                new ReviewTotals(0, 0, 0, 0), []));
        });
        var first = await reviewer.ScanAsync([a, b], default);
        first.Packages[0] = first.Packages[1];
        var second = await reviewer.ScanAsync([a, b], default);
        Assert.Equal(1, scans);
        Assert.NotEqual(second.Packages[0].Fingerprint, second.Packages[1].Fingerprint);
        await reviewer.ScanAsync([b, a], default);
        Assert.Equal(2, scans);
        File.WriteAllText(a, "example-c");
        await reviewer.ScanAsync([b, a], default);
        Assert.Equal(3, scans);
        await reviewer.ScanAsync([b, c], default);
        Assert.Equal(4, scans);
        await Assert.ThrowsAsync<InvalidDataException>(() => reviewer.LockVerifiedAsync([a, b], second, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reviewer.ScanAsync([b, c], new CancellationToken(true)));
        Assert.Equal(4, scans);
    }

    private sealed class TemporaryFolder : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("nma2-scan-");
        public string File(string name, string content)
        {
            var path = Path.Combine(_directory.FullName, name);
            System.IO.File.WriteAllText(path, content);
            return path;
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
