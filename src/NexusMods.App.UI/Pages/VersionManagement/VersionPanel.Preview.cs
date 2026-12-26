using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using NexusMods.App.UI.Workbench;
using NexusMods.Sdk.Localization;
using NexusMods.App.UI.Windows;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed partial class VersionPanel
{
    private CancellationTokenSource? _viewer;
    private Control? _previewFocus;
    private VersionRow? _viewedRow;
    private List<ModPicture> _pictures = [];
    private int _pictureIndex;
    private byte[]? _pictureBytes;
    private Bitmap? _largePicture;

    private void OpenPreview(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (Page.Busy != Operation.None || Page.DialogOpen || _artwork == null || _previews == null) return;
        var row = (sender as Button)?.DataContext as VersionRow ?? SelectedVersion;
        if (row == null || row.Profile != Page.Selected?.Id) return;
        if (VersionsView.IsVisible) VersionList.SelectedItem = row;
        _viewedRow = row;
        _previewFocus = Page.Host?.FocusManager?.GetFocusedElement() as Control;
        _viewer = CancellationTokenSource.CreateLinkedTokenSource(_previews.Token);
        var token = _viewer.Token;
        PreviewName.Text = row.Name;
        PreviewFile.Text = $"{row.Version}   ·   {row.File}";
        AutomationProperties.SetName(PreviewFull, row.PreviewLabel);
        PreviewSource.Text = "";
        PreviewCount.IsVisible = PreviewPrev.IsVisible = PreviewNext.IsVisible = false;
        PreviewEmpty.IsVisible = ResetCoverButton.IsVisible = SetCoverButton.IsVisible = ChooseCoverButton.IsVisible = false;
        PreviewActions.IsVisible = false;
        PreviewReadOnlyReason.IsVisible = row.IsReadOnly;
        PreviewEmptyHint.IsVisible = ChooseEmptyCover.IsVisible = !row.IsReadOnly;
        BindPreviewButton.IsVisible = !row.IsReadOnly && row.Profile.HasValue && row.Choice.File.PageId == null;
        PreviewPanel.IsVisible = true;
        _previewProgress.Update(true);
        // The control receiving Space-up must not be a button when a row opens the gallery.
        AutomationProperties.SetName(PreviewCard, row.PreviewLabel);
        PreviewCard.Focus();
        try
        {
            var gallery = await Task.Run(() => _artwork.GalleryAsync(row.Choice.File, token), token).ConfigureAwait(true);
            if (token.IsCancellationRequested) return;
            _pictures = gallery;
            _pictureIndex = 0;
            ResetCoverButton.IsVisible = !row.IsReadOnly && _pictures.Any(p => p.Kind == PictureKind.Personal);
            await DisplayPictureAsync(0).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (SupportDialog.CanReport(error))
        {
            if (!token.IsCancellationRequested) EmptyPreview(failed: true);
        }
    });

    private void EmptyPreview(bool failed)
    {
        _previewProgress.Update(false);
        PreviewFull.IsVisible = PreviewPrev.IsVisible = PreviewNext.IsVisible = false;
        PreviewEmptyTitle.Text = failed ? UiText.ArtFailed : UiText.ArtEmpty;
        PreviewEmpty.IsVisible = true;
        PreviewActions.IsVisible = ResetCoverButton.IsVisible;
        PreviewCount.IsVisible = SetCoverButton.IsVisible = ChooseCoverButton.IsVisible = false;
        PreviewSource.Text = "";
    }

    private async Task DisplayPictureAsync(int direction)
    {
        if (_viewedRow == null || _viewer == null || _artwork == null) return;
        var token = _viewer.Token;
        var info = _viewedRow.Choice.File.Info;
        var readOnly = _viewedRow.IsReadOnly;
        if (_pictures.Count == 0) { EmptyPreview(failed: false); return; }
        _previewProgress.Update(true);
        SetCoverButton.IsEnabled = false;
        var index = _pictureIndex + direction;
        try
        {
            // Read one image at a time. A corrupt slide must not hide later ones.
            while (_pictures.Count != 0)
            {
                index = (index + _pictures.Count) % _pictures.Count;
                var picture = _pictures[index];
                var bytes = await Task.Run(() => _artwork.OpenAsync(info, picture, token), token).ConfigureAwait(true);
                if (token.IsCancellationRequested) return;
                if (bytes == null)
                {
                    _pictures.RemoveAt(index);
                    if (direction < 0) index--;
                    continue;
                }

                if (picture.Kind == PictureKind.Personal)
                    ModArtwork.SkipIdenticalEntries(_pictures, bytes);
                using var stream = new MemoryStream(bytes, writable: false);
                var bitmap = new Bitmap(stream);
                var previous = _largePicture;
                _pictureIndex = index;
                _pictureBytes = bytes;
                PreviewFull.Source = _largePicture = bitmap;
                PreviewFull.IsVisible = PreviewActions.IsVisible = true;
                previous?.Dispose();
                PreviewCount.Text = $"{index + 1}  /  {_pictures.Count}";
                PreviewCount.IsVisible = PreviewPrev.IsVisible = PreviewNext.IsVisible = _pictures.Count > 1;
                var origin = picture.Kind switch
                {
                    PictureKind.Nexus => "Nexus Mods",
                    PictureKind.Personal => UiText.ArtCustom,
                    _ => UiText.ArtArchive,
                };
                PreviewSource.Text = $"{origin}    ·    {bitmap.PixelSize.Width} × {bitmap.PixelSize.Height}";
                SetCoverButton.IsVisible = !readOnly && picture.Kind != PictureKind.Personal;
                ChooseCoverButton.IsVisible = !readOnly;
                return;
            }
            EmptyPreview(failed: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (SupportDialog.CanReport(error))
        {
            if (!token.IsCancellationRequested) EmptyPreview(failed: true);
        }
        finally
        {
            if (!token.IsCancellationRequested)
            {
                SetCoverButton.IsEnabled = true;
                _previewProgress.Update(false);
            }
        }
    }

    private void StepPicture(int direction)
    {
        if (_pictures.Count > 1 && !PreviewLoading.IsVisible) UiOperation.Run(this, () => DisplayPictureAsync(direction));
    }

    private void PreviousPicture(object? sender, RoutedEventArgs e) => StepPicture(-1);
    private void NextPicture(object? sender, RoutedEventArgs e) => StepPicture(1);
    private void ClosePreview(object? sender, RoutedEventArgs e) => HidePreview();

    internal void DismissPreview(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        HidePreview();
    }

    private void HidePreview(bool restoreFocus = true)
    {
        if (_viewer == null) return;
        _viewer.Cancel();
        _viewer.Dispose();
        _viewer = null;
        _viewedRow = null;
        _pictures.Clear();
        _pictureBytes = null;
        _previewProgress.Update(false);
        PreviewPanel.IsVisible = false;
        PreviewFull.Source = null;
        _largePicture?.Dispose();
        _largePicture = null;
        if (restoreFocus) _previewFocus?.Focus();
        _previewFocus = null;
    }

    internal bool VersionShortcut(KeyEventArgs e)
    {
        if (PreviewPanel.IsVisible)
        {
            if (e.Key == Key.Escape) HidePreview();
            else if (e.Key == Key.Left) StepPicture(-1);
            else if (e.Key == Key.Right) StepPicture(1);
            else return e.KeyModifiers.HasFlag(KeyModifiers.Control);
            return true;
        }
        if (!VersionsView.IsVisible ||
            SelectedVersion == null || Page.ConfirmPanel.IsVisible || Page.Busy != Operation.None ||
            e.Source is not Control source || source is Button || source.FindAncestorOfType<Button>() != null ||
            (source != VersionList && source.FindAncestorOfType<ListBox>() != VersionList)) return false;
        if (e is { Key: Key.Space, KeyModifiers: KeyModifiers.None }) OpenPreview(null, e);
        else if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.None }) OpenModDetails(null, e);
        else if (e is { Key: Key.Enter, KeyModifiers: KeyModifiers.Control } && SelectedVersion.HasUpdate)
            AskUpdate(SelectedVersion, SelectedVersion.Choice);
        else if (e is { Key: Key.Delete, KeyModifiers: KeyModifiers.None } && SelectedVersion.CanRemove)
            ConfirmCleanup(SelectedVersion);
        else return false;
        return true;
    }

    private void UsePicture(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (_viewedRow is not { } row || _pictureBytes is not { } bytes || PreviewLoading.IsVisible || !CanEditVersion(row)) return;
        HidePreview();
        await ChangeCoverAsync(row, async (art, token) =>
        {
            using var stream = new MemoryStream(bytes, writable: false);
            await art.SaveAsync(row.Choice.File.Info, stream, token).ConfigureAwait(true);
        }).ConfigureAwait(true);
    });

    private void ChooseCover(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (_viewedRow is not { } row || Page.Host == null || Page.Busy != Operation.None || !CanEditVersion(row)) return;
        try
        {
            var selection = await Page.Host.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = UiMessage.Format(UiText.ArtFromFile, row.Name),
                AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(UiText.VImages) { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp"] }],
            }).ConfigureAwait(true);
            if (selection.Count != 1 || _viewedRow != row || !CanEditVersion(row)) return;
            HidePreview();
            await ChangeCoverAsync(row, async (art, token) =>
            {
                var source = await selection[0].OpenReadAsync().ConfigureAwait(false);
                await using (source.ConfigureAwait(false))
                    await art.SaveAsync(row.Choice.File.Info, source, token).ConfigureAwait(false);
            }).ConfigureAwait(true);
        }
        catch (Exception ex) when (SupportDialog.CanReport(ex)) { HidePreview(); Page.Failure(ex, UiText.VCoverFail); }
    });

    private void JumpToPreviewBinding(object? sender, RoutedEventArgs e)
    {
        if (_viewedRow is not { } row || row.Profile == null || row.Choice.File.PageId != null || !CanEditVersion(row)) return;
        HidePreview();
        if (DetailRow != row || _tool != VersionTool.Details) OpenModDetails(sender, e);
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (DetailRow != row || !PageInput.IsEffectivelyVisible || Page.DialogOpen) return;
            PageCard.BringIntoView();
            PageInput.Focus();
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private void ResetCover(object? sender, RoutedEventArgs e)
    {
        if (_viewedRow is not { } row || !CanEditVersion(row)) return;
        HidePreview();
        AskVersions(UiText.ArtResetTitle, $"{row.Name}\n\n{UiText.ArtResetInfo}", UiText.ArtReset, false,
            _ => ChangeCoverAsync(row, (art, _) =>
            {
                art.Reset(row.Choice.File.Info);
                return Task.CompletedTask;
            }, reset: true));
    }

    private Task ChangeCoverAsync(VersionRow row, Func<ModArtwork, CancellationToken, Task> change, bool reset = false) =>
        Page.RunAsync(Operation.Versions, UiText.VLoading, async token =>
        {
            if (_artwork == null || !CanEditVersion(row)) return;
            try { await Task.Run(() => change(_artwork, token), token).ConfigureAwait(true); }
            catch (Exception ex) when (ex is not OperationCanceledException && SupportDialog.CanReport(ex))
            {
                Page.Failure(ex, ex is InvalidDataException ? UiText.VCoverFail : UiText.ArtSaveFailed);
                return;
            }
            await ReloadVersionsAsync(token, row.Choice.File.Id.Value).ConfigureAwait(true);
            Page.Notify(reset ? UiText.ArtResetOk : UiText.VCoverOk);
        });
}
