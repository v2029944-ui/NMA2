using NexusMods.App.UI.Controls;
using R3;

namespace NexusMods.UI.Tests;

public class RowLifetimeTests
{
    [Fact]
    public void UninstallTextAndCommandShareAndReleaseTheirSubscription()
    {
        using var updates = new Subject<bool>();
        var received = 0;
        using var action = new SharedComponents.UninstallItemAction(updates.Do(_ => received++));
        updates.OnNext(true);
        Assert.True(action.IsEnabled.Value);
        var text = action.DisplayText.Value;
        updates.OnNext(false);
        Assert.False(action.IsEnabled.Value);
        Assert.NotEqual(text, action.DisplayText.Value);
        var beforeDispose = received;
        action.Dispose();
        updates.OnNext(true);
        Assert.Equal(beforeDispose, received);
        Assert.Equal(2, received);
    }
}
