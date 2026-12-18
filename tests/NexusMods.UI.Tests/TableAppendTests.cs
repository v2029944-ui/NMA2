using Avalonia.Threading;
using DynamicData;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Controls.Filters;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.UI.Tests.Framework;
using R3;
using Row = NexusMods.App.UI.Controls.CompositeItemModel<NexusMods.MnemonicDB.Abstractions.EntityId>;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class TableAppendTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task AppendingOneBatchPublishesOneCountAndPreservesTheCurrentFilter()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            using var source = new SourceCache<Row, EntityId>(row => row.Key);
            using var adapter = new Table(services, source);
            using var activation = adapter.Activate();
            adapter.Filter.Value = new Filter.TextFilter("visible");
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var counts = new List<int>();
            using var observer = adapter.SourceCount.Subscribe(counts.Add);
            var rows = Enumerable.Range(1, 512).Select(i =>
            {
                var row = new Row(EntityId.From((ulong)i));
                row.Add(SharedColumns.Name.NameComponentKey, new NameComponent(i % 2 == 0 ? "visible" : "other"));
                return row;
            }).ToArray();

            source.AddOrUpdate(rows);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(new[] { 0, rows.Length }, counts);
            Assert.Equal(256, adapter.Source.Value.Rows.Count);
            Assert.Equal(rows, adapter.Ordered);
            adapter.Filter.Value = Filter.NoFilter.Instance;
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(512, adapter.Source.Value.Rows.Count);
            source.Remove(rows[0]);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(511, adapter.Source.Value.Rows.Count);
            Assert.Equal(rows.Skip(1), adapter.Ordered);
            Assert.True(rows[0].IsDisposed);
            Assert.Equal(new[] { 0, 512, 511 }, counts);
        });
    }

    private sealed class Table(IServiceProvider services, SourceCache<Row, EntityId> source)
        : LibraryTreeDataGridAdapter(services, new LibraryFilter(default, NmaFixture.Game(services).Game))
    {
        public Row[] Ordered => Roots.ToArray();

        protected override IObservable<IChangeSet<Row, EntityId>> GetRootsObservable(bool viewHierarchical) =>
            source.Connect();
    }
}
