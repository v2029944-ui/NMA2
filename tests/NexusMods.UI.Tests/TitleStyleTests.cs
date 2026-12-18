using Avalonia.Controls;
using Avalonia.Threading;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class TitleStyleTests(AvaloniaApp app)
{
    [Fact]
    public async Task OnlyDirectLabelsTrackTheLeftPaneTitleClass()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var title = new TextBlock { Text = "Title" };
            var cell = new TextBlock { Text = "Row" };
            var titleParent = new Border { Child = title };
            var workspace = new Border { Child = new Border { Child = cell } };
            var window = new Window
            {
                Content = new StackPanel { Children = { titleParent, workspace } },
            };
            try
            {
                window.Show();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                var normal = cell.Theme;
                Assert.Same(normal, title.Theme);

                titleParent.Classes.Add("LeftPaneTitle");
                workspace.Classes.Add("LeftPaneTitle");
                window.UpdateLayout();

                Assert.NotNull(title.Theme);
                Assert.NotSame(normal, title.Theme);
                Assert.Same(normal, cell.Theme);

                titleParent.Classes.Remove("LeftPaneTitle");
                window.UpdateLayout();
                Assert.Same(normal, title.Theme);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
