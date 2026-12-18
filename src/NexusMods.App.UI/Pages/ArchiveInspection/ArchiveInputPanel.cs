using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.Sdk.Localization;
using NexusMods.App.UI.Windows;

namespace NexusMods.App.UI.Pages.ModTools;

public abstract class ArchiveInputPanel : ToolPanel
{
    internal IUpdateCatalog Catalog { get; private set; } = null!;

    internal override void OnAttached() => Catalog = Page.Services.GetRequiredService<IUpdateCatalog>();

    internal void Pick(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (Page.Busy != Operation.None || Page.DialogOpen || Page.Host == null) return;
        try
        {
            var selection = await Page.Host.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiText.PickArchives,
                AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType(UiText.ArchiveFilter) { Patterns = ["*.zip", "*.7z"], MimeTypes = ["application/zip", "application/x-7z-compressed"] }],
            }).ConfigureAwait(true);
            if (selection.Count != 0) await AddArchivesAsync(selection.Select(f => f.TryGetLocalPath())).ConfigureAwait(true);
        }
        catch (Exception ex) when (SupportDialog.CanReport(ex)) { Page.Failure(ex, UiText.ReadFailed); }
    });

    public async Task AddArchivesAsync(IEnumerable<string?> paths)
    {
        if (Page.Busy != Operation.None || Page.DialogOpen) return;
        var items = paths.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToArray();
        if (items.Any(p => p == null || !Path.IsPathFullyQualified(p) || !ArchiveReview.Supports(p)))
        {
            Page.Notify(UiText.SupportedArchives, true);
            return;
        }
        await ReceiveAsync(items.OfType<string>().ToArray()).ConfigureAwait(true);
    }

    internal abstract Task ReceiveAsync(string[] paths);

    internal async Task AddToVersionsAsync(string[] paths, ReviewReport? report = null, VersionRow? from = null)
    {
        if (paths.Length == 0 || Page.Busy != Operation.None || Page.DialogOpen) return;
        if (paths.Length > ArchiveReview.MaxCount) { Page.Notify(UiText.TooMany, true); return; }
        ModRelease[] additions = [];
        await Page.RunAsync(Operation.Versions, UiText.Verifying, async token =>
        {
            var progress = new Progress<int>(i =>
            {
                if (Page.Busy != Operation.Versions || Page.CurrentToken != token) return;
                Page.BusyText.Text = i >= paths.Length ? UiText.ComparingFiles :
                    UiMessage.Format(UiText.CheckingFile, i + 1, paths.Length, Path.GetFileName(paths[i]));
            });
            try
            {
                var profile = from?.Profile ?? Page.PinnedProfile ?? (this is VersionPanel ? Page.Selected?.Id : null);
                additions = await Task.Run(() => Catalog.AddArchivesAsync(paths, token, progress, report, from?.Choice.Download, profile), token).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && SupportDialog.CanReport(ex))
            {
                Page.Failure(ex, ex is VersionMismatchException ? UiText.VWrongDownload : report == null ? UiText.VBadArchive : UiText.Changed);
                if (this is VersionPanel versions) await versions.ReloadVersionsAsync(token).ConfigureAwait(true);
                return;
            }
            if (this is not VersionPanel panel) return;
            await panel.ShowAdditionsAsync(from, additions, token).ConfigureAwait(true);
            Page.Notify(UiMessage.Format(UiText.VAddedCount, additions.Length));
        }).ConfigureAwait(true);

        if (this is ArchivePanel && additions.Length != 0 && Page.Host is NexusMods.App.UI.Windows.MainWindow window)
        {
            window.OpenAddedVersions(Page.PinnedProfile, additions[0].Id.Value, additions.Length);
            return;
        }
        if (this is VersionPanel target && from != null && additions.Length == 1)
            target.OfferReplacement(from, additions[0]);
    }
}
