using Avalonia.Controls;
using Avalonia.Threading;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class BlockedOrderDialogTests(AvaloniaApp app)
{
    [Fact]
    public async Task AnUnreadableExternalFileKeepsCancellationAvailableButPreventsApproval()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var dialog = new PluginOrderDialog();
            try
            {
                var blocked = new PluginPosition("External.esp", 1, 1, false, null, "") { BlocksDeployment = true };
                dialog.ShowEntries([blocked]);
                var apply = dialog.FindControl<Button>("Apply");
                var cancel = dialog.FindControl<Button>("Cancel");
                Assert.NotNull(apply);
                Assert.NotNull(cancel);
                Assert.False(apply.IsEnabled);
                Assert.True(cancel.IsEnabled);
                dialog.ShowEntries([blocked with { BlocksDeployment = false, ExternalHeaderRead = true }]);
                Assert.True(apply.IsEnabled);
            }
            finally
            {
                dialog.Close();
            }
        });
    }
}
