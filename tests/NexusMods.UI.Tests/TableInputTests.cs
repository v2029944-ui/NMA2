using Avalonia.Threading;
using DynamicData;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.UI.Tests.Framework;
using Row = NexusMods.App.UI.Controls.CompositeItemModel<NexusMods.MnemonicDB.Abstractions.EntityId>;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class TableInputTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task InputIsProcessedBetweenBatchesAndTransactionsKeepTheirOrder()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            using var source = new SourceCache<Row, EntityId>(row => row.Key);
            using var adapter = new Table(services, source);
            using var activation = adapter.Activate();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var first = new Row(EntityId.From(1));
            var second = new Row(EntityId.From(2));
            var replacement = new Row(EntityId.From(3));
            source.AddOrUpdate(first);
            source.AddOrUpdate(second);
            source.Edit(cache =>
            {
                cache.Remove(first);
                cache.AddOrUpdate(replacement);
            });
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(1, adapter.CountAtInput);
            Assert.Equal(2, adapter.SourceCount.Value);
            Assert.True(first.IsDisposed);
            Assert.True(second.IsActivated);
            Assert.True(replacement.IsActivated);
            Assert.Equal(new[] { first.Key, second.Key, replacement.Key }, adapter.Activated);
        });
    }

    private sealed class Table(IServiceProvider services, SourceCache<Row, EntityId> source)
        : LibraryTreeDataGridAdapter(services, new LibraryFilter(default, NmaFixture.Game(services).Game))
    {
        public List<EntityId> Activated { get; } = [];
        public int CountAtInput { get; private set; } = -1;

        protected override IObservable<IChangeSet<Row, EntityId>> GetRootsObservable(bool viewHierarchical) =>
            source.Connect();

        protected override void BeforeModelActivationHook(Row model)
        {
            Activated.Add(model.Key);
            if (Activated.Count == 1)
                Dispatcher.UIThread.Post(() => CountAtInput = SourceCount.Value, DispatcherPriority.Input);
        }
    }
}
