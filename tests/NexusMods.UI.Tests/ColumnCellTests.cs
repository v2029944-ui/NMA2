using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Threading;
using Avalonia.VisualTree;
using NexusMods.App.UI.Controls;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ColumnCellTests(AvaloniaApp app)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ClearingContentRemovesTheFallback(bool multiple) => Check(multiple, (window, cell) =>
    {
        using var empty = new CompositeItemModel<int>(1);
        cell.Content = empty;
        window.UpdateLayout();
        var label = Assert.Single(cell.GetVisualDescendants().OfType<TextBlock>());
        Assert.True(label.IsEffectivelyVisible);
        Assert.Equal("-", label.Text);

        cell.Content = null;
        window.UpdateLayout();
        Assert.Empty(cell.GetVisualDescendants().OfType<TextBlock>());
        Assert.Null(label.GetVisualParent());
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task RecycledCellRebindsAndReleasesItsPreviousRow(bool multiple) => Check(multiple, (window, cell) =>
    {
        var key = SharedColumns.Name.NameComponentKey;
        using var first = new CompositeItemModel<int>(1);
        using var second = new CompositeItemModel<int>(2);
        var mod = new NameComponent("Первый");
        var next = new NameComponent("Второй");
        first.Add<NameComponent>(key, mod);
        second.Add<NameComponent>(key, next);
        cell.Content = first;
        window.UpdateLayout();
        var label = Assert.Single(cell.GetVisualDescendants().OfType<TextBlock>());
        Assert.Same(mod, label.DataContext);
        Assert.Equal("Первый", label.Text);

        cell.Content = second;
        window.UpdateLayout();
        Assert.Same(label, Assert.Single(cell.GetVisualDescendants().OfType<TextBlock>()));
        Assert.Same(next, label.DataContext);
        Assert.Equal("Второй", label.Text);

        cell.Content = null;
        window.UpdateLayout();
        Assert.Null(label.DataContext);
        Assert.Empty(cell.GetVisualDescendants().OfType<TextBlock>());

        cell.Content = first;
        window.UpdateLayout();
        Assert.Same(label, Assert.Single(cell.GetVisualDescendants().OfType<TextBlock>()));
        Assert.Same(mod, label.DataContext);
        Assert.Equal("Первый", label.Text);
    });

    [Fact]
    public Task ChangingTemplateDisconnectsThePreviousVisual() => Check(true, (window, cell) =>
    {
        var multi = Assert.IsType<MultiComponentControl<int>>(cell);
        var template = Assert.Single(multi.AvailableTemplates);
        var alternate = ComponentKey.From("AlternateName");
        multi.AvailableTemplates.Add(new ComponentTemplate<NameComponent>
        {
            ComponentKey = alternate,
            DataTemplate = template.DataTemplate,
        });

        using var first = new CompositeItemModel<int>(1);
        using var second = new CompositeItemModel<int>(2);
        first.Add<NameComponent>(template.ComponentKey, new NameComponent("Первый"));
        second.Add<NameComponent>(alternate, new NameComponent("Другое поле"));
        cell.Content = first;
        window.UpdateLayout();
        var previous = Assert.Single(cell.GetVisualDescendants().OfType<TextBlock>());
        Assert.Equal("Первый", previous.Text);

        cell.Content = second;
        window.UpdateLayout();
        var current = Assert.Single(cell.GetVisualDescendants().OfType<TextBlock>());
        Assert.Equal("Другое поле", current.Text);
        Assert.NotSame(previous, current);
        Assert.Null(previous.GetVisualParent());
        Assert.Null(previous.DataContext);
    });

    private async Task Check(bool multiple, Action<Window, AReactiveContentControl<CompositeItemModel<int>>> check)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            Assert.True(Application.Current!.TryGetResource("SharedNameTextTemplate", null, out var resource));
            var template = new ComponentTemplate<NameComponent>
            {
                ComponentKey = SharedColumns.Name.NameComponentKey,
                DataTemplate = Assert.IsType<DataTemplate>(resource),
            };
            var fallback = new TextBlock { Text = "-" };
            AReactiveContentControl<CompositeItemModel<int>> cell = multiple
                ? new MultiComponentControl<int> { AvailableTemplates = { template }, Fallback = fallback }
                : new ComponentControl<int> { ComponentTemplate = template, Fallback = fallback };
            var window = new Window { Content = cell, Width = 300, Height = 80 };
            try
            {
                window.Show();
                window.UpdateLayout();
                check(window, cell);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
