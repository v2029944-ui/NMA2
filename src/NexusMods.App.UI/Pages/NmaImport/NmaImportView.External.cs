using Avalonia.Controls;
using Avalonia.Platform.Storage;
using NexusMods.Features.Updates;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.ModTools;

public partial class NmaImportView
{
    internal enum ExternalSource { Organizer, Vortex, Reference }
    private string? _organizer;
    private ExternalProfilePreview.Row[] _external = [];

    private void HookExternal()
    {
        BrowseMo2.Click += (_, _) => PickExternal(ExternalSource.Organizer);
        BrowseVortex.Click += (_, _) => PickExternal(ExternalSource.Vortex);
        CompareArchive.Click += (_, _) => PickExternal(ExternalSource.Reference);
        ExternalRows.SelectionChanged += (_, _) =>
        {
            CompareArchive.IsEnabled = SelectedArchive() != null;
            if (Current == Step.External) MessagePanel.IsVisible = false;
        };
    }

    private void ClearExternal()
    {
        _organizer = null;
        _external = [];
        ExternalRows.ItemsSource = null;
        CompareArchive.IsVisible = false;
    }

    private void PickExternal(ExternalSource source)
    {
        if (TopLevel.GetTopLevel(this) is { } window)
            UiOperation.Run(this, () => OpenExternalAsync(source, () => PickExternalAsync(window.StorageProvider, source)));
    }

    internal async Task OpenExternalAsync(ExternalSource source, Func<Task<string?>> choose)
    {
        var compare = source == ExternalSource.Reference;
        if (Busy || Current != (compare ? Step.External : Step.Source)) return;
        var row = SelectedArchive();
        var root = _organizer;
        if (compare && (row == null || root == null)) return;
        using var operation = new CancellationTokenSource();
        _operation = operation;
        _session.BeginImport(operation);
        MessagePanel.IsVisible = false;
        SetActions();
        try
        {
            var path = await choose().ConfigureAwait(true);
            if (path == null || operation.IsCancellationRequested) return;
            ProgressBar.IsIndeterminate = ProgressBar.IsVisible = true;
            var token = operation.Token;
            if (compare)
            {
                var equal = await Task.Run(() => ExternalProfilePreview.CompareAsync(root!, row!, path, token), token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                if (SelectedArchive() == row)
                    ShowMessage(equal ? UiText.GameReviewEqual : UiText.GameReviewDifferent, error: !equal);
                return;
            }

            await ShowExternalRowsAsync(path, source == ExternalSource.Vortex, token).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { ShowMessage(UiText.NmaImportCancelled, error: false); }
        catch (Exception error) when (Windows.SupportDialog.CanReport(error))
        {
            var unsupported = error is InvalidDataException or System.Text.Json.JsonException or System.Text.DecoderFallbackException;
            ShowMessage(compare ? UiText.GameReviewCompareFailed : unsupported ? UiText.ExternalUnsupported : UiText.ReadFailed, error: true);
        }
        finally
        {
            _operation = null;
            _session.EndImport(operation);
            ProgressBar.IsIndeterminate = ProgressBar.IsVisible = false;
            Back.IsEnabled = true;
            SetActions();
            if (compare) ExternalRows.Focus();
            else if (Current == Step.External) Back.Focus();
        }
    }

    private async Task ShowExternalRowsAsync(string path, bool vortex, CancellationToken token)
    {
        var (rows, labels) = await Task.Run(() =>
        {
            var data = ExternalProfilePreview.Inspect(path, vortex, token);
            return (data, data.Select(DescribeExternal).ToArray());
        }, token).ConfigureAwait(true);
        token.ThrowIfCancellationRequested();
        _organizer = vortex ? null : path;
        _external = rows;
        CompareArchive.IsVisible = rows.Any(row => row.Candidate != null);
        CompareArchive.IsEnabled = false;
        ExternalInfo.Text = (vortex ? UiText.ExternalVX : UiText.ExternalMO) + $" · {rows.Length}" +
            (CompareArchive.IsVisible ? "\n" + UiText.GameReviewComparePrompt : "");
        ExternalRows.ItemsSource = labels;
        ShowStep(Step.External);
    }

    private ExternalProfilePreview.Row? SelectedArchive()
    {
        var index = ExternalRows.SelectedIndex;
        return index >= 0 && index < _external.Length && _external[index].Candidate != null ? _external[index] : null;
    }

    private static async Task<string?> PickExternalAsync(IStorageProvider storage, ExternalSource source)
    {
        if (source == ExternalSource.Organizer)
        {
            var dirs = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = "Mod Organizer 2 · " + UiText.ExternalView,
                AllowMultiple = false,
            }).ConfigureAwait(true);
            return dirs.Count == 1 ? dirs[0].TryGetLocalPath() : null;
        }

        var archive = source == ExternalSource.Reference;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = archive ? UiText.GameReviewCompare : "Vortex · vortex.deployment.json",
            FileTypeFilter = archive
                ? [new FilePickerFileType("ZIP / 7z") { Patterns = ["*.zip", "*.7z"] }]
                : [new FilePickerFileType("Vortex") { Patterns = ["vortex.deployment*.json"] }],
            AllowMultiple = false,
        }).ConfigureAwait(true);
        if (files.Count != 1) return null;
        return files[0].TryGetLocalPath() ?? throw new InvalidDataException();
    }

    private static string DescribeExternal(ExternalProfilePreview.Row row)
    {
        var status = row.Status switch
        {
            ExternalProfilePreview.Evidence.Identifiers => UiText.ExternalIds,
            ExternalProfilePreview.Evidence.Missing => UiText.ExternalAbsent,
            ExternalProfilePreview.Evidence.Incomplete => UiText.GameReviewIncomplete,
            ExternalProfilePreview.Evidence.Unsupported => UiText.ExternalUnsupported,
            ExternalProfilePreview.Evidence.Ambiguous => UiText.ExternalMany,
            ExternalProfilePreview.Evidence.Separator => UiText.ExternalDivider,
            ExternalProfilePreview.Evidence.Deployed => UiText.ExternalDeployed,
            ExternalProfilePreview.Evidence.Merged => UiText.ExternalGenerated,
            _ => UiText.ExternalDecide,
        };
        var position = row.Position > 0 ? $" · #{row.Position}" : "";
        var enabled = row.Enabled switch { true => " · " + UiText.ExternalOn, false => " · " + UiText.ExternalOff, _ => "" };
        return $"{row.Profile}{position} · {row.Name}{enabled}\n{status}" +
            (row.Detail.Length > 0 ? " · " + row.Detail : "");
    }
}
