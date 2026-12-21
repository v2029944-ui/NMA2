using System.Reactive.Subjects;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using DynamicData;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;
using NSubstitute;
using Row = NexusMods.App.UI.Controls.CompositeItemModel<NexusMods.MnemonicDB.Abstractions.EntityId>;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class GridRecoveryTests(AvaloniaApp app)
{
    [Fact]
    public async Task ClosingSwitchingFailingAndReopeningKeepsOnlyTheCurrentReadVisible()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var profile = await services.GetRequiredService<ILoadoutManager>().CreateLoadout(NmaFixture.Game(services), "Grid");

        await WindowHost.OnUi(async () =>
        {
            using var closed = new Subject<IChangeSet<Row, EntityId>>();
            using var switched = new Subject<IChangeSet<Row, EntityId>>();
            using var broken = new Subject<IChangeSet<Row, EntityId>>();
            using var restored = new Subject<IChangeSet<Row, EntityId>>();
            var attempts = new Queue<IObservable<IChangeSet<Row, EntityId>>>([closed, switched, broken, restored]);
            var data = Substitute.For<ILibraryDataProvider>();
            data.ObserveLibraryItems(Arg.Any<LibraryFilter>())
                .Returns(call => attempts.Dequeue().TrackSnapshot(call.Arg<LibraryFilter>().Snapshot));
            var model = ActivatorUtilities.CreateInstance<LibraryViewModel>(services, new Input(services, data), profile.LoadoutId);
            System.Windows.Input.ICommand updateAll = model.UpdateAllCommand;
            var view = new LibraryView { DataContext = model };
            var window = new Window { Width = 1130, Height = 748 };
            var status = view.FindControl<GridReadStatus>("ReadingFiles")!;
            var progress = status.FindControl<ProgressBar>("Progress")!;
            var failure = status.FindControl<TextBlock>("Failure")!;
            var empty = view.FindControl<EmptyState>("EmptyState")!;

            async Task RenderAsync()
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
                Assert.NotNull(frame);
            }

            void AssertPending()
            {
                Assert.True(progress.IsEffectivelyVisible);
                Assert.False(failure.IsEffectivelyVisible);
                Assert.False(empty.IsActive);
                Assert.False(model.Adapter.HasSnapshot.Value);
                Assert.False(updateAll.CanExecute(null));
                Assert.Empty(model.Adapter.SelectedModels);
            }

            try
            {
                window.Content = view;
                window.Show();
                await RenderAsync();
                AssertPending();
                Assert.True(closed.HasObservers);
                window.Content = null;
                await RenderAsync();
                Assert.False(closed.HasObservers);
                window.Content = view;
                await RenderAsync();
                closed.OnNext(new ChangeSet<Row, EntityId>());
                await RenderAsync();
                Assert.True(switched.HasObservers);
                AssertPending();

                model.Adapter.ViewHierarchical.Value = false;
                await RenderAsync();
                Assert.False(switched.HasObservers);
                switched.OnNext(new ChangeSet<Row, EntityId>());
                await RenderAsync();
                Assert.True(broken.HasObservers);
                AssertPending();

                broken.OnError(new IOException("Synthetic read failure"));
                await RenderAsync();
                Assert.True(failure.IsEffectivelyVisible);
                Assert.Equal(UiText.ReadFailed, failure.Text);
                Assert.False(progress.IsEffectivelyVisible);
                Assert.False(empty.IsActive);
                Assert.False(model.Adapter.HasSnapshot.Value);
                Assert.False(updateAll.CanExecute(null));
                Assert.Empty(model.Adapter.SelectedModels);

                window.Content = null;
                await RenderAsync();
                window.Content = view;
                await RenderAsync();
                AssertPending();
                Assert.True(restored.HasObservers);
                restored.OnNext(new ChangeSet<Row, EntityId>());
                await RenderAsync();
                Assert.True(model.Adapter.HasSnapshot.Value);
                Assert.True(updateAll.CanExecute(null));
                Assert.True(empty.IsActive);
                Assert.False(failure.IsEffectivelyVisible);
                Assert.False(progress.IsEffectivelyVisible);
                Assert.Empty(attempts);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private sealed class Input(IServiceProvider provider, ILibraryDataProvider data) : IKeyedServiceProvider
    {
        public object? GetService(Type type) =>
            type == typeof(IEnumerable<ILibraryDataProvider>) ? new[] { data } : provider.GetService(type);

        public object? GetKeyedService(Type type, object? key) =>
            ((IKeyedServiceProvider)provider).GetKeyedService(type, key);

        public object GetRequiredKeyedService(Type type, object? key) =>
            ((IKeyedServiceProvider)provider).GetRequiredKeyedService(type, key);
    }
}
