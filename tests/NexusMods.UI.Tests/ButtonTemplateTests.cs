using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.App.UI.Controls;
using NexusMods.UI.Sdk.Icons;
using NexusMods.UI.Tests.Framework;
using Icons = NexusMods.App.UI.Controls.StandardButton.ShowIconOptions;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ButtonTemplateTests(AvaloniaApp app)
{
    [Fact]
    public Task LabelTracksIconOnlyAndExplicitVisibility() => Check(button =>
    {
        var label = Part<TextBlock>(button, "PART_Label");
        Assert.True(label.IsVisible);
        button.ShowIcon = Icons.IconOnly;
        Assert.False(label.IsVisible);
        button.Text = "Выбрать";
        button.ShowIcon = Icons.Right;
        Assert.True(label.IsVisible);
        Assert.Equal("Выбрать", label.Text);
        button.ShowLabel = false;
        Assert.False(label.IsVisible);
        button.Text = " ";
        button.ShowLabel = true;
        Assert.False(label.IsVisible);
        button.Text = "Обновить";
        Assert.True(label.IsVisible);
    });

    [Fact]
    public Task HiddenIconsDoNotBuildControlsOrKeepStaleValues() => Check(button =>
    {
        var left = Part<UnifiedIcon>(button, "PART_LeftIcon");
        var right = Part<UnifiedIcon>(button, "PART_RightIcon");
        var badge = Part<Border>(button, "PART_PremiumBadge");
        var premium = Assert.IsType<UnifiedIcon>(badge.Child);
        Assert.Null(left.Content);
        Assert.Null(right.Content);
        Assert.False(badge.IsVisible);
        Assert.Null(premium.Content);
        button.LeftIcon = IconValues.Check;
        button.RightIcon = IconValues.Code;
        Assert.Null(left.Content);
        Assert.Null(right.Content);
        button.ShowIcon = Icons.Both;
        Assert.Same(IconValues.Check, left.Value);
        Assert.Same(IconValues.Code, right.Value);
        Assert.NotNull(left.Content);
        Assert.NotNull(right.Content);
        button.ShowIcon = Icons.IconOnly;
        Assert.True(left.IsVisible);
        Assert.False(right.IsVisible);
        Assert.Null(right.Content);
        button.RightIcon = IconValues.MoreVertical;
        Assert.Null(right.Content);
        button.ShowIcon = Icons.Right;
        Assert.Null(left.Content);
        Assert.Same(IconValues.MoreVertical, right.Value);
        button.RequiresPremium = true;
        Assert.True(badge.IsVisible);
        Assert.Same(IconValues.Premium, premium.Value);
        button.RequiresPremium = false;
        Assert.False(badge.IsVisible);
        Assert.Null(premium.Content);
    });

    [Fact]
    public Task CustomContentAndBuiltInContentCanAlternate() => Check(button =>
    {
        var normal = Part<Border>(button, "PART_Border");
        var custom = Part<ContentPresenter>(button, "PART_ContentPresenter");
        var left = Part<UnifiedIcon>(button, "PART_LeftIcon");
        button.ShowIcon = Icons.Left;
        Assert.True(normal.IsVisible);
        Assert.False(custom.IsVisible);
        var child = new TextBlock { Text = "Архив" };
        button.Content = child;
        Assert.False(normal.IsVisible);
        Assert.True(custom.IsVisible);
        Assert.Same(child, custom.Content);
        Assert.Null(left.Content);
        button.LeftIcon = IconValues.Check;
        button.Content = null;
        Assert.False(custom.IsVisible);
        Assert.True(normal.IsVisible);
        Assert.Same(IconValues.Check, left.Value);
    });

    private static T Part<T>(StandardButton button, string name) where T : Control =>
        Assert.Single(button.GetVisualDescendants().OfType<T>(), element => element.Name == name);

    private async Task Check(Action<StandardButton> action)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var button = new StandardButton { Text = "Добавить", ShowIcon = Icons.None };
            var window = new Window { Content = button, Width = 260, Height = 90 };
            try
            {
                window.Show();
                window.UpdateLayout();
                action(button);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
