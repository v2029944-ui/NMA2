using System.Reflection;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NexusMods.App.UI.Pages.ModTools;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class PreviewConfirmationTests(AvaloniaApp app)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RebindingTheSameArchiveBetweenReviewAndConfirmationRejectsTheOldRequest(bool update)
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var window = host.Window;
            window.OpenTool(ModTool.Versions);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var tool = Assert.IsType<ModToolsView>(window.ActiveTool);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (tool.Busy != Operation.None) await Task.Delay(20, timeout.Token);
            var panel = Assert.IsType<VersionPanel>(tool.Versions);
            var table = panel.FindControl<ListBox>("VersionList")!;
            var profile = tool.Selected?.Id;
            var art = ModArtwork.For(tool.Services);
            var use = new ModUse(profile ?? LoadoutId.From(EntityId.From(99)), default, "Profile",
                LoadoutKind.Default, false, default, EntityId.From(91));
            var file = new ModRelease(LibraryItemId.From(EntityId.From(91)), "Example.zip", 200,
                DateTimeOffset.UnixEpoch, new ModDetails("Example", "demo", "1.0"), update ? [use] : [], false, null, null);
            var next = file with
            {
                Id = LibraryItemId.From(EntityId.From(92)),
                Info = new ModDetails("Example", "demo", "2.0"),
                Uses = [],
            };
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var source = typeof(VersionPanel).GetField("_versions", flags);
            Assert.NotNull(source);
            VersionRow Bind(ModRelease release)
            {
                var row = new VersionRow(new ModChoice(release, next, null), profile, art, false, new CancellationToken(true));
                VersionRow[] rows = [row];
                source.SetValue(panel, rows);
                table.ItemsSource = rows;
                table.SelectedItem = row;
                window.UpdateLayout();
                return row;
            }

            var original = Bind(file);
            Assert.True(tool.HandleShortcut(new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Source = table,
                Key = update ? Key.Enter : Key.Delete,
                KeyModifiers = update ? KeyModifiers.Control : KeyModifiers.None,
            }));
            Assert.True(tool.DialogOpen);
            var replacement = Bind(file with { IsReadOnly = true });
            Assert.True(replacement.IsReadOnly);
            Assert.Equal(original.Choice.File.Id, replacement.Choice.File.Id);

            var catalog = Substitute.For<IUpdateCatalog>();
            var property = typeof(ArchiveInputPanel).GetProperty("Catalog", flags);
            Assert.NotNull(property);
            property.SetValue(panel, catalog);
            tool.FindControl<Button>("ConfirmButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.False(tool.DialogOpen);
            Assert.Equal(Operation.None, tool.Busy);
            Assert.True(tool.FindControl<Border>("NoticePanel")!.IsVisible);
            Assert.Equal(UiText.VChanged, tool.FindControl<TextBlock>("Notice")!.Text);
            Assert.Same(replacement, table.SelectedItem);
            Assert.Empty(catalog.ReceivedCalls());
        });
    }
}
