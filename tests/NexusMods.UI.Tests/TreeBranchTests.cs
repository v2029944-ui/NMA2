using System.Reactive.Linq;
using Avalonia.Threading;
using DynamicData;
using NexusMods.UI.Tests.Framework;
using Row = NexusMods.App.UI.Controls.CompositeItemModel<int>;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class TreeBranchTests(AvaloniaApp app)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReopeningAnExpandedRowReusesTheSameLiveChildren(bool requestBeforeActivation)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var subscriptions = 0;
            var released = 0;
            using var cache = new SourceCache<Row, int>(row => row.Key);
            var first = new Row(1);
            cache.AddOrUpdate(first);
            using var parent = new Row(0)
            {
                HasChildrenObservable = Observable.Return(true),
                ChildrenObservable = Observable.Defer(() =>
                {
                    subscriptions++;
                    return cache.Connect().Finally(() => released++);
                }),
            };
            var pending = requestBeforeActivation ? parent.InitAndGetChildren() : null;
            Assert.Equal(0, subscriptions);

            using (parent.Activate())
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.True(parent.HasChildren.Value);
                Assert.Equal(requestBeforeActivation ? 1 : 0, subscriptions);
                var children = parent.Children;
                if (pending != null) Assert.Same(pending, children);
                Assert.Same(first, Assert.Single(children));
                parent.IsExpanded = true;
                parent.IsExpanded = false;
                Assert.Same(children, parent.InitAndGetChildren());
            }

            var next = new Row(2);
            cache.AddOrUpdate(next);
            cache.Remove(first);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.True(first.IsDisposed);
            using (parent.Activate())
            {
                parent.IsExpanded = true;
                Assert.Same(next, Assert.Single(parent.Children));
                Assert.Equal(1, subscriptions);
                Assert.Equal(0, released);
            }

            parent.Dispose();
            Assert.Equal(1, released);
            Assert.True(next.IsDisposed);
            Assert.Empty(parent.Children);
        });
    }
}
