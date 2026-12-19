using System.Reactive.Linq;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Library;

namespace NexusMods.UI.Tests;

public sealed class VersionRenameTests
{
    [Fact]
    public async Task AnOpenListRevisesItsHintsOnRenameWithoutReopeningTheProfile()
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var connection = services.GetRequiredService<IConnection>();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(services), "Версии на экране");
        var file = VersionCatalogTests.Archive(fixture.Root, "Река", "1.0", "bridge");
        var archive = Assert.Single(await VersionCatalog.For(services).AddArchivesAsync([file], default));
        var hints = new VersionHints(services, profile.LoadoutId);
        var versions = Channel.CreateUnbounded<string>();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var subscription = hints.ObserveArtwork(archive.Id.Value)
            .Where(hint => hint != null)
            .Select(hint => hint!.Info.Version)
            .DistinctUntilChanged()
            .Subscribe(value => versions.Writer.TryWrite(value), error => versions.Writer.TryComplete(error));
        Assert.Equal("1.0", await versions.Reader.ReadAsync(deadline.Token));

        using var tx = connection.BeginTransaction();
        tx.Add(archive.Id.Value, LibraryFile.FileName, (RelativePath)"Река v1.1.zip");
        await tx.Commit();
        Assert.Equal("1.1", await versions.Reader.ReadAsync(deadline.Token));
    }
}
