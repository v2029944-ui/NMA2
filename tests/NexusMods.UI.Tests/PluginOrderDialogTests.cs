using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PluginOrderDialogTests(AvaloniaApp app)
{
    [Fact]
    public async Task ConfirmationAndCancellationReturnDifferentAnswersWithTheSameOrder()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var owner = new Window();
            owner.Show();
            try
            {
                foreach (var accepted in new[] { false, true })
                {
                    var dialog = new PluginOrderDialog { Width = 420, Height = 400 };
                    try
                    {
                        dialog.ShowEntries([new PluginPosition("A.esp", 3, 1, false, 1, "Base.esm")]);
                        var result = dialog.ShowDialog<bool>(owner);
                        using var frame = dialog.CaptureRenderedFrame();
                        Assert.NotNull(frame);
                        var entries = dialog.FindControl<ListBox>("Entries");
                        Assert.NotNull(entries);
                        Assert.Equal(1, entries.ItemCount);
                        Assert.Contains("Base.esm", Assert.IsType<string>(entries.Items[0]));
                        var action = dialog.FindControl<Button>(accepted ? "Apply" : "Cancel");
                        Assert.NotNull(action);
                        action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(accepted, await result.WaitAsync(TimeSpan.FromSeconds(5)));
                    }
                    finally
                    {
                        if (dialog.IsVisible) dialog.Close();
                    }
                }
            }
            finally
            {
                owner.Close();
            }
        });
    }
}
