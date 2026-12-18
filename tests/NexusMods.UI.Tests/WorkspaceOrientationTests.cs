using System.Collections.Specialized;
using Avalonia;
using Avalonia.Threading;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class WorkspaceOrientationTests(AvaloniaApp app)
{
    [Fact]
    public async Task ReopeningAWorkspaceDoesNotMultiplyOrientationChanges()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var controller = host.Window.ViewModel!.WorkspaceController;
            var workspace = Assert.IsType<WorkspaceViewModel>(controller.CreateWorkspace(new HomeContext(), default));
            Assert.Single(workspace.Panels);
            var landscape = new Size(960, 540);
            var portrait = new Size(540, 960);
            var events = 0;
            var updates = (INotifyCollectionChanged)workspace.AddPanelButtonViewModels;
            NotifyCollectionChangedEventHandler listener = (_, _) => events++;
            updates.CollectionChanged += listener;
            try
            {
                int first;
                using (workspace.Activator.Activate())
                {
                    workspace.Arrange(landscape);
                    Assert.True(workspace.IsHorizontal);
                    events = 0;
                    workspace.Arrange(portrait);
                    Assert.False(workspace.IsHorizontal);
                    first = events;
                    Assert.True(first > 0);
                }

                for (var i = 0; i < 5; i++)
                {
                    using var reactivated = workspace.Activator.Activate();
                    workspace.Arrange(landscape);
                    events = 0;
                    workspace.Arrange(portrait);
                    Assert.Equal(first, events);
                    workspace.Arrange(new Size(600, 980));
                    Assert.Equal(first, events);
                }
                events = 0;
                workspace.Arrange(landscape);
                Assert.Equal(0, events);
            }
            finally
            {
                updates.CollectionChanged -= listener;
            }
        });
    }
}
