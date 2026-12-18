using System.Text.Json;
using Avalonia.Interactivity;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Helpers;
using NexusMods.App.UI.Workbench;
using NexusMods.Paths;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed partial class CheckpointPanel
{
    private const string ProfileExtension = "nma2profile";

    private void ExportProfile(object? sender, RoutedEventArgs e) => UiOperation.Run(this, () => PickProfileAsync(save: true));
    private void ImportProfile(object? sender, RoutedEventArgs e) => UiOperation.Run(this, () => PickProfileAsync(save: false));

    private Task PickProfileAsync(bool save)
    {
        if (Page.Selected is not { } profile || Page.Host is not { } host || !Page.CanLeave) return Task.CompletedTask;
        return Page.RunAsync(Operation.Export, save ? UiText.ExportLayout : UiText.ImportLayout, async token =>
        {
            try
            {
                var path = await TransferPicker.PickAsync(host.StorageProvider, ProfileExtension,
                    save ? UiText.ExportLayout : UiText.ImportLayout, save).ConfigureAwait(true);
                if (path is null || Page.Host != host || Page.Selected?.Id != profile.Id) return;
                var file = Page.Services.GetRequiredService<IFileSystem>().FromUnsanitizedFullPath(path);
                await ProcessProfileAsync(profile, file, save, token).ConfigureAwait(true);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
            {
                Page.Notify(save ? UiText.LayoutSaveError : UiText.LayoutMismatch, error: true);
            }
        });
    }

    internal async Task ProcessProfileAsync(ProfileOption profile, AbsolutePath file, bool save, CancellationToken token)
    {
        var layouts = Page.Services.GetRequiredService<IPortableProfiles>();
        if (save)
        {
            await Task.Run(() => layouts.ExportAsync(profile.Id, file, token), token).ConfigureAwait(true);
            Page.Notify(UiText.LayoutSaveDone);
            return;
        }

        var preview = await Task.Run(() => layouts.Preview(profile.Id, file, token), token).ConfigureAwait(true);
        if (Page.Host == null || Page.Selected?.Id != profile.Id || token.IsCancellationRequested) return;
        var summary = UiMessage.Format(UiText.LayoutSummary, preview.Name, profile.Game, preview.Mods, preview.DisabledItems,
            preview.Priorities, preview.SortEntries, profile.Name, preview.Changes);
        Page.Ask(UiText.ImportLayout, summary, UiText.LayoutNew, (name, _) =>
            Page.RunAsync(Operation.Restore, UiText.CheckingChanges, async createToken =>
            {
                try
                {
                    var id = await Task.Run(() => layouts.ImportAsync(profile.Id, file, preview, name, createToken),
                        createToken).ConfigureAwait(true);
                    Page.RefreshProfiles(id);
                    Page.Notify(UiMessage.Format(UiText.LayoutCreateDone, name));
                }
                catch (ArgumentException)
                {
                    Page.Notify(UiText.LayoutNameTaken, error: true);
                }
                catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException)
                {
                    Page.Notify(UiText.LayoutMismatch, error: true);
                }
            }), UiMessage.Format(UiText.NewCopy, preview.Name));
    }
}
