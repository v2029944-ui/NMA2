using System.Reactive.Linq;
using System.Reactive.Subjects;
using Avalonia.Threading;
using DynamicData;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.UI.Tests.Framework;
using NSubstitute;
using Row = NexusMods.App.UI.Controls.CompositeItemModel<NexusMods.MnemonicDB.Abstractions.EntityId>;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GridReadTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task APartialSetCannotEnableSelectionOrPublishTheFinalCount()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            using var fast = new SourceCache<Row, EntityId>(row => row.Key);
            using var slow = new SourceCache<Row, EntityId>(row => row.Key);
            var providers = new Providers(services, [For(fast), For(slow)]);
            using var table = new LibraryTreeDataGridAdapter(providers, new LibraryFilter(default, NmaFixture.Game(services).Game));
            using var active = table.Activate();
            fast.AddOrUpdate(new Row(EntityId.From(1)));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(1, table.SourceCount.Value);
            Assert.False(table.HasSnapshot.Value);
            Assert.False(table.ShowEmptyState.Value);
            Assert.True(table.IsSourceEmpty.Value);
            table.SelectAll();
            Assert.Empty(table.SelectedModels);

            slow.AddOrUpdate(new Row(EntityId.From(2)));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(2, table.SourceCount.Value);
            Assert.True(table.HasSnapshot.Value);
            Assert.False(table.ShowEmptyState.Value);
            Assert.False(table.IsSourceEmpty.Value);
            table.SelectAll();
            Assert.Equal(new[] { EntityId.From(1), EntityId.From(2) }, table.SelectedModels.Select(row => row.Key).OrderBy(id => id.Value));
        });
    }

    [Fact]
    public void SwitchingAwayFromAnUnansweredQueryReleasesItsReadExactlyOnce()
    {
        var boundary = new ChangeSet<Row, EntityId>();
        using var requests = new Subject<IObservable<IChangeSet<Row, EntityId>>>();
        using var abandoned = new Subject<IChangeSet<Row, EntityId>>();
        var received = new List<IChangeSet<Row, EntityId>>();
        using var subscription = GridSources.Observe<Row, EntityId>(snapshot => requests
                .TrackSnapshot(snapshot)
                .Select(request => request.TrackSnapshot(snapshot))
                .Switch(), boundary)
            .Subscribe(received.Add);

        requests.OnNext(abandoned);
        Assert.Empty(received);
        requests.OnNext(Observable.Empty<IChangeSet<Row, EntityId>>());
        Assert.Same(boundary, Assert.Single(received));
        Assert.False(abandoned.HasObservers);
        abandoned.OnNext(new ChangeSet<Row, EntityId>());
        Assert.Single(received);
    }

    [Fact]
    public void FailedReadPropagatesTheOriginalErrorWithoutPublishingEmpty()
    {
        var error = new IOException("Synthetic read failure");
        var boundary = new ChangeSet<Row, EntityId>();
        var received = new List<IChangeSet<Row, EntityId>>();
        Exception? failure = null;
        using var subscription = GridSources.Observe<Row, EntityId>(snapshot =>
                Observable.Throw<IChangeSet<Row, EntityId>>(error).TrackSnapshot(snapshot), boundary)
            .Subscribe(received.Add, ex => failure = ex);

        Assert.Same(error, failure);
        Assert.Empty(received);
    }

    private static ILibraryDataProvider For(SourceCache<Row, EntityId> source)
    {
        var provider = Substitute.For<ILibraryDataProvider>();
        provider.ObserveLibraryItems(Arg.Any<LibraryFilter>())
            .Returns(call => source.Connect().TrackSnapshot(call.Arg<LibraryFilter>().Snapshot));
        return provider;
    }

    private sealed class Providers(IServiceProvider services, ILibraryDataProvider[] inputs) : IServiceProvider
    {
        public object? GetService(Type type) =>
            type == typeof(IEnumerable<ILibraryDataProvider>) ? inputs : services.GetService(type);
    }
}
