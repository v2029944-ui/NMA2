using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.Sdk.Localization;
using NexusMods.App.UI.Windows;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed partial class VersionPanel
{
    private VersionRow? DetailRow => DetailHeader.DataContext as VersionRow;
    private VersionNotes[] _notes = [];

    private void VersionDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Control source || source is Button || source.FindAncestorOfType<Button>() != null ||
            source.FindAncestorOfType<ListBoxItem>()?.DataContext is not VersionRow row) return;
        VersionList.SelectedItem = row;
        OpenModDetails(sender, e);
        e.Handled = true;
    }

    private void OpenModDetails(object? sender, RoutedEventArgs e)
    {
        if (Page.Busy != Operation.None || Page.DialogOpen) return;
        var row = (sender as Button)?.DataContext as VersionRow ?? SelectedVersion;
        if (row == null || row.Profile != Page.Selected?.Id) return;
        VersionList.SelectedItem = row;
        DetailHeader.DataContext = row;
        ModPanel.Offset = default;
        OpenTool(VersionTool.Details);
    }

    private void ShowModDetails(VersionRow row)
    {
        DetailHeader.DataContext = row;
        var file = row.Choice.File;
        var version = row.Target.Length == 0 ? row.Version : $"{row.Version}   →   {row.Target}";
        DetailVersion.Text = $"{version}    ·    {row.Size}";
        ChooseFileButton.IsVisible = row.CanChooseFile;
        OpenModPageButton.IsVisible = file.PageId.HasValue || row.Installed && ModDetails.PageNumber(row.File).HasValue;
        PinButton.IsVisible = !row.IsReadOnly;
        PinLabel.Text = row.Pinned ? UiText.RUnpin : UiText.RPin;
        PinButton.Classes.Set("active", row.Pinned);
        ReleaseNotesCard.IsVisible = file.PageId.HasValue;
        NotesText.IsVisible = MoreNotes.IsVisible = false;
        NotesIntro.IsVisible = GetNotes.IsVisible = true;
        NotesIntro.Text = UiText.RNotesHelp;
        NotesText.Text = null;
        _notes = [];
        PageCard.IsVisible = row.IsReadOnly ? file.ManualFileNumber.HasValue : !file.PageId.HasValue || file.Linked != null;
        PageForm.IsVisible = !row.IsReadOnly && row.Profile.HasValue;
        BindHint.Text = !row.Profile.HasValue && !row.IsReadOnly ? UiText.RBindGame : file.ManualFileNumber is { } number ?
            UiMessage.Format(UiText.RBound, number) : UiText.RBindHelp;
        UnlinkPageButton.IsVisible = !row.IsReadOnly && file.ManualMetadata.HasValue;
        PageInput.Text = "";
        HideLookup();
        ShowLinks(row);
    }

    private void TogglePin(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (DetailRow is not { IsReadOnly: false } row) return;
        await ChangeDetail(row, () => Catalog.PinAsync(row.Choice.File, !row.Pinned),
            row.Pinned ? UiText.RUnpinnedInfo : UiMessage.Format(UiText.RPinnedInfo, row.Version)).ConfigureAwait(true);
    });

    private Task ChangeDetail(VersionRow row, Func<Task> change, string result) =>
        Page.RunAsync(Operation.Versions, UiText.VBusy, async token =>
        {
            if (row != DetailRow || !CanEditVersion(row)) { Page.Notify(UiText.VChanged, true); return; }
            try
            {
                await change().ConfigureAwait(true);
                await ReloadVersionsAsync(token, row.Choice.File.Id.Value).ConfigureAwait(true);
                Page.Notify(result);
            }
            catch (Exception ex) when (SupportDialog.CanReport(ex)) { Page.Failure(ex, UiText.VChanged); }
        });

    private void LoadReleaseNotes(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (DetailRow is not { } row) return;
        await Page.RunAsync(Operation.ReadVersions, UiText.VLoading, async token =>
        {
            try
            {
                var notes = await Catalog.NotesAsync(row.Choice.File, token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                if (DetailRow != row || row.Profile != Page.Selected?.Id || _tool != VersionTool.Details) return;
                _notes = notes.OrderByDescending(n => string.Equals(n.Version, row.Target, StringComparison.Ordinal)).ToArray();
                GetNotes.IsVisible = false;
                NotesIntro.IsVisible = _notes.Length == 0;
                NotesIntro.Text = UiText.RNotesNo;
                DisplayNotes(2);
            }
            catch (UnauthorizedAccessException) when (!token.IsCancellationRequested) { Page.Notify(UiText.RConnect, true); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (!token.IsCancellationRequested && SupportDialog.CanReport(ex)) { Page.Failure(ex, UiText.RNotesFail); }
        }).ConfigureAwait(true);
    });

    private void ExpandNotes(object? sender, RoutedEventArgs e) => DisplayNotes(_notes.Length);

    private void DisplayNotes(int count)
    {
        NotesText.Text = string.Join("\n\n", _notes.Take(count).Select(n => $"{n.Version}\n{n.Text}"));
        NotesText.IsVisible = _notes.Length > 0;
        MoreNotes.IsVisible = _notes.Length > count;
    }

    private void ClearPageLookup(object? sender, TextChangedEventArgs e)
    {
        if (Ready) HideLookup();
    }

    private void HideLookup()
    {
        PageFiles.ItemsSource = null;
        PageResults.IsVisible = false;
        LinkPageButton.IsEnabled = false;
    }

    private void PageFileChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (Ready) LinkPageButton.IsEnabled = DetailRow is { IsReadOnly: false } && PageFiles.SelectedItem is PageFile;
    }

    private void FindPage(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        var row = DetailRow;
        if (row?.Profile is not { } profile || row.IsReadOnly) return;
        var input = PageInput.Text ?? "";
        HideLookup();
        await Page.RunAsync(Operation.ReadVersions, UiText.VLoading, async token =>
        {
            try
            {
                var page = await Catalog.LookupAsync(profile, input, token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                if (DetailRow != row || _tool != VersionTool.Details ||
                    !string.Equals(PageInput.Text, input, StringComparison.Ordinal) || profile != Page.Selected?.Id) return;
                if (page.Files.Count == 0) { Page.Notify(UiText.RPageMissing, true); return; }
                PageSummary.Text = $"{page.Name}   ·   {page.Domain}   ·   #{page.Number}";
                PageFiles.ItemsSource = page.Files;
                PageFiles.SelectedIndex = -1;
                PageResults.IsVisible = true;
            }
            catch (UnauthorizedAccessException) when (!token.IsCancellationRequested) { Page.Notify(UiText.RConnect, true); }
            catch (ArgumentException) when (!token.IsCancellationRequested) { Page.Notify(UiText.RInvalidPage, true); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (!token.IsCancellationRequested && SupportDialog.CanReport(ex)) { Page.Failure(ex, UiText.RPageMissing); }
        }).ConfigureAwait(true);
    });

    private void LinkFile(object? sender, RoutedEventArgs e)
    {
        if (DetailRow is not { Profile: { } profile } row || !CanEditVersion(row) ||
            !PageResults.IsVisible || PageFiles.SelectedItem is not PageFile file) return;
        var message = $"{UiText.RBindInfo}\n\n{row.File}   ·   {row.Size}\n{PageSummary.Text}\n{file}";
        if (file.Bytes.HasValue && file.Bytes.Value != row.Choice.File.Bytes) message += "\n\n" + UiText.RSizeWarning;
        AskVersions(UiText.RBindTitle, message, UiText.RLink, false, _ =>
            ChangeDetail(row, () => Catalog.BindPageAsync(row.Choice.File, profile, file), UiText.RLinkDone));
    }

    private void UnlinkFile(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (DetailRow is not { IsReadOnly: false, Profile: { } profile } row) return;
        await ChangeDetail(row, () => Catalog.BindPageAsync(row.Choice.File, profile, null), UiText.RUnbound).ConfigureAwait(true);
    });
}
