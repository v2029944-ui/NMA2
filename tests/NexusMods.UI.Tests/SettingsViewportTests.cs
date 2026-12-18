using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Controls.MarkdownRenderer;
using NexusMods.App.UI.Controls.Settings.SettingEntries;
using NexusMods.App.UI.Pages.Settings;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class SettingsViewportTests(AvaloniaApp app, IServiceProvider services)
{
    [Theory]
    [InlineData(638, 560)]
    [InlineData(964, 748)]
    public async Task AllEntriesAreReachableAndUnsavedValuesSurviveScrolling(int width, int height)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var page = ActivatorUtilities.CreateInstance<SettingsPageViewModel>(services);
            var view = new SettingsView { DataContext = page };
            var window = new Window { Width = width, Height = height, Content = view };
            async Task Settle()
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
                window.UpdateLayout();
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
            }

            try
            {
                window.Show();
                await Settle();
                var scroll = view.GetVisualDescendants().OfType<ScrollViewer>().MaxBy(x => x.Extent.Height)!;
                Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
                var seen = new HashSet<ISettingEntryViewModel>();
                var entry = page.SettingEntries.First(x => x.Config.Options.RequiresRestart &&
                                                         x.InteractionControlViewModel is ISettingToggleViewModel);
                var value = ((ISettingToggleViewModel)entry.InteractionControlViewModel).BooleanContainer;
                var initial = value.CurrentValue;
                Assert.False(value.HasChanged);
                value.CurrentValue = !initial;
                await Settle();
                Assert.True(page.HasAnyValueChanged.Value);
                var plain = false;
                var rich = false;
                for (var i = 0; i < 30; i++)
                {
                    foreach (var card in view.GetVisualDescendants().OfType<SettingEntryView>())
                    {
                        var pos = card.TranslatePoint(default, scroll);
                        if (pos == null || pos.Value.Y >= scroll.Viewport.Height || pos.Value.Y + card.Bounds.Height <= 0) continue;
                        var model = Assert.IsAssignableFrom<ISettingEntryViewModel>(card.ViewModel);
                        seen.Add(model);
                        var title = card.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "EntryName");
                        Assert.Equal(model.Config.Options.DisplayName, title.Text);
                        var control = card.GetVisualDescendants().OfType<Control>().Single(x => x.Name == "InteractionControl");
                        Assert.True(control.Bounds.Width > 0);
                        var editor = control.TranslatePoint(default, card)!.Value;
                        Assert.True(editor.X + control.Bounds.Width <= card.Bounds.Width + 1);
                        var label = title.TranslatePoint(default, card)!.Value;
                        Assert.True(label.X + title.Bounds.Width <= editor.X + 1);
                        var description = card.GetVisualDescendants().OfType<TextBlock>().Single(x => x.Name == "Description");
                        if (SettingEntryView.NeedsMarkdown(model.Description))
                        {
                            Assert.False(description.IsVisible);
                            Assert.Contains(card.GetVisualDescendants().OfType<MarkdownRendererView>(),
                                x => x.IsEffectivelyVisible && x.ViewModel?.Contents == model.Description);
                            rich = true;
                        }
                        else
                        {
                            Assert.True(description.IsVisible);
                            Assert.Equal(model.Description, description.Text);
                            if (model.LinkRenderer == null)
                                Assert.Empty(card.GetVisualDescendants().OfType<MarkdownRendererView>());
                            plain = true;
                        }
                    }
                    if (scroll.Offset.Y + scroll.Viewport.Height >= scroll.Extent.Height - 1) break;
                    scroll.Offset = new Vector(0, scroll.Offset.Y + 0.6 * scroll.Viewport.Height);
                    await Settle();
                }

                Assert.True(plain);
                Assert.True(rich);
                Assert.True(seen.SetEquals(page.SettingEntries));
                scroll.Offset = default;
                await Settle();
                var toggle = view.GetVisualDescendants().OfType<SettingEntryView>()
                    .Single(x => ReferenceEquals(entry, x.ViewModel)).GetVisualDescendants().OfType<ToggleSwitch>().Single();
                Assert.True(value.HasChanged);
                Assert.Equal(!initial, value.CurrentValue);
                Assert.Equal(!initial, toggle.IsChecked);
                page.CancelCommand.Execute(default);
                await Settle();
                Assert.False(page.HasAnyValueChanged.Value);
                Assert.False(value.HasChanged);
                Assert.Equal(initial, toggle.IsChecked);
            }
            finally
            {
                window.Hide();
                window.Content = null;
            }
        });
    }
}
