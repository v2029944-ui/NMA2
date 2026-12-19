using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Threading.Channels;
using Avalonia.Media.Imaging;
using DynamicData;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Diagnostics;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.App.UI.Windows;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ProviderLifecycleTests(AvaloniaApp app)
{
    [Fact]
    public async Task LibraryAndModsFollowOnlyTheSelectedProfile()
    {
        await using var window = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var conn = services.GetRequiredService<IConnection>();
        var installation = NmaFixture.Game(services);
        var profile = (await manager.CreateLoadout(installation, "North")).LoadoutId;
        var other = (await manager.CreateLoadout(installation, "South")).LoadoutId;
        var path = VersionCatalogTests.Archive(fixture.Root, "Été [№ 1] — Ёж", "1.0", "hedgehog");
        var row = Assert.Single(await VersionCatalog.For(services).AddArchivesAsync([path], default));
        var provider = new LocalFileDataProvider(services);
        var installed = Channel.CreateUnbounded<bool>();
        var mods = Channel.CreateUnbounded<int>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var libraryChanges = provider.ObserveLibraryItems(new LibraryFilter(profile, installation.Game))
            .DisposeMany()
            .QueryWhenChanged(query => query.Items.Single(item => item.Key == row.Id.Value)
                .Get<LibraryComponents.InstallAction>(LibraryColumns.Actions.InstallComponentKey).IsInstalled.Value)
            .DistinctUntilChanged().Subscribe(value => installed.Writer.TryWrite(value), e => installed.Writer.TryComplete(e));
        using var modChanges = provider.ObserveLoadoutItems(new LoadoutFilter { LoadoutId = profile, CollectionGroupId = default })
            .DisposeMany().QueryWhenChanged(q => q.Count).StartWith(0).DistinctUntilChanged()
            .Subscribe(count => mods.Writer.TryWrite(count), e => mods.Writer.TryComplete(e));
        Assert.False(await installed.Reader.ReadAsync(timeout.Token));
        Assert.Equal(0, await mods.Reader.ReadAsync(timeout.Token));
        await manager.InstallItem(LibraryItem.Load(conn.Db, row.Id), other);
        await manager.InstallItem(LibraryItem.Load(conn.Db, row.Id), profile);
        Assert.True(await installed.Reader.ReadAsync(timeout.Token));
        Assert.Equal(1, await mods.Reader.ReadAsync(timeout.Token));
        var selected = LibraryLinkedLoadoutItem.FindByLibraryItem(conn.Db, row.Id)
            .Single(x => x.AsLoadoutItem().LoadoutId == profile);
        await manager.RemoveItems([selected.AsLoadoutItemGroup().LoadoutItemGroupId]);
        Assert.False(await installed.Reader.ReadAsync(timeout.Token));
        Assert.Equal(0, await mods.Reader.ReadAsync(timeout.Token));
        Assert.Equal(other, Assert.Single(LibraryLinkedLoadoutItem.FindByLibraryItem(conn.Db, row.Id)).AsLoadoutItem().LoadoutId);
    }

    [Fact]
    public async Task PicturesOnlyReadForVisibleRowsAndReleaseTheLoaderOnDisposal()
    {
        await using var window = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(() =>
        {
            var readers = 0;
            var values = Observable.Create<Bitmap>(_ =>
            {
                readers++;
                return () => readers--;
            });
            using var picture = ImageComponent.WhenVisible(ImagePipelines.ModPageThumbnailFallback, values);
            using var activation = picture.Activate();
            Assert.Equal(0, readers);
            picture.SetRowVisible(true);
            picture.SetRowVisible(true);
            Assert.Equal(1, readers);
            picture.SetRowVisible(false);
            Assert.Equal(0, readers);
            picture.SetRowVisible(true);
            Assert.Equal(1, readers);
            picture.Dispose();
            Assert.Equal(0, readers);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task BothStagesOfProfileDeletionAreReportedAsMissing()
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var manager = services.GetRequiredService<ILoadoutManager>();
        var connection = services.GetRequiredService<IConnection>();
        services.GetRequiredService<WindowQuerySession>();
        var diagnostics = services.GetRequiredService<IDiagnosticManager>();
        var id = (await manager.CreateLoadout(NmaFixture.Game(services), "Temporary")).LoadoutId;
        async Task<DiagnosticCheck> Result() => await diagnostics.ObserveCheck(id)
            .FirstAsync(check => check.Status is not (DiagnosticStatus.Waiting or DiagnosticStatus.Running))
            .ToTask().WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(DiagnosticStatus.Succeeded, (await Result()).Status);
        using (var tx = connection.BeginTransaction())
        {
            tx.Add(id, Loadout.LoadoutKind, LoadoutKind.Deleted);
            await tx.Commit();
        }
        var deleting = await Result();
        Assert.Equal(DiagnosticStatus.Missing, deleting.Status);
        Assert.False(deleting.IsHealthy);
        await manager.DeleteLoadout(id, deactivateIfActive: false);
        var gone = await Result();
        Assert.Equal(DiagnosticStatus.Missing, gone.Status);
        Assert.False(gone.IsHealthy);
    }
}
