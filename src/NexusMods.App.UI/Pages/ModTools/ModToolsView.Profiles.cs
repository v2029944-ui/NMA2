using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using NexusMods.App.UI.Workbench;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.ModTools;

public partial class ModToolsView
{
    private Operation _confirmation;
    private ProfileOption? _subject;
    private Control? _previousFocus;

    private void AskImport(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } profile)
        {
            AddGame(sender, e);
            return;
        }
        if (_report is not { CanImport: true } report) return;
        var details = string.Format(UiText.ImportInfo, _files.Count, profile.Name) + "\n\n" +
                      string.Format(UiText.ImportNotes, report.Totals.Conflicts, report.Totals.Dependencies);
        Ask(Operation.Import, profile, UiText.BeforeImport, details, UiText.ImportCopy, string.Format(UiText.NewCopy, profile.Name));
    }

    private void AskRestore(object? sender, RoutedEventArgs e)
    {
        if (Point is { } point)
            Ask(Operation.Restore, point, UiText.PointRestore, string.Format(UiText.PointRestoreInfo, point.Name),
                UiText.PointRestore, string.Format(UiText.NewCopy, point.Name));
    }

    private void AskDelete(object? sender, RoutedEventArgs e)
    {
        if (Point is { } point)
            Ask(Operation.Delete, point, string.Format(UiText.PointDelete, point.Name), UiText.PointDeleteInfo, UiText.Delete, null);
    }

    private void Ask(Operation op, ProfileOption? subject, string title, string description, string action, string? name)
    {
        _versionConfirmation = null;
        RemovePreviousVersion.IsVisible = false;
        RetainPreviousVersion.IsVisible = false;
        RemovePreviousVersion.IsChecked = false;
        ConfirmationScroll.Offset = default;
        _previousFocus = Host?.FocusManager?.GetFocusedElement() as Control;
        _confirmation = op;
        _subject = subject;
        ConfirmTitle.Text = title;
        ConfirmInfo.Text = description;
        ConfirmButton.Content = action;
        ConfirmButton.Classes.Set("danger", action == UiText.Delete);
        ConfirmName.IsVisible = name != null;
        ConfirmName.Text = name;
        ConfirmPanel.IsVisible = true;
        if (name != null)
        {
            ConfirmName.Focus();
            ConfirmName.SelectAll();
        }
        else ConfirmCancel.Focus();
    }

    private void CloseConfirm(object? sender, RoutedEventArgs e) => CloseConfirmation();

    private void CloseConfirmation()
    {
        ConfirmPanel.IsVisible = false;
        _subject = null;
        _versionConfirmation = null;
        RemovePreviousVersion.IsVisible = false;
        RetainPreviousVersion.IsVisible = false;
        RemovePreviousVersion.IsChecked = false;
        _confirmation = Operation.None;
        _previousFocus?.Focus();
        _previousFocus = null;
    }

    private async void CreatePoint(object? sender, RoutedEventArgs e)
    {
        if (Selected is not { } profile || _profiles == null || _busy != Operation.None) return;
        var name = PointName.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name)) name = $"{profile.Name} · {DateTime.Now:dd.MM.yyyy HH:mm}";
        await Run(Operation.Save, UiText.CheckingChanges, async token =>
        {
            var id = await Task.Run(() => _profiles.SaveAsync(profile.Id, name, token), token);
            PointName.Text = string.Empty;
            RefreshProfiles(profile.Id, id);
            Notify(UiText.PointSaved);
        });
    }

    private async void Confirm(object? sender, RoutedEventArgs e)
    {
        if (_busy != Operation.None || !ConfirmPanel.IsVisible) return;
        if (_versionConfirmation is { } action)
        {
            var clean = RemovePreviousVersion.IsVisible && RemovePreviousVersion.IsChecked == true;
            CloseConfirmation();
            await action(clean);
            return;
        }
        if (_profiles == null || _subject is not { } subject) return;
        var operation = _confirmation;
        var name = ConfirmName.Text?.Trim() ?? "";
        if (operation != Operation.Delete && name.Length == 0)
        {
            ConfirmName.Watermark = UiText.NameRequired;
            ConfirmName.Focus();
            return;
        }
        CloseConfirmation();
        if (operation == Operation.Restore)
        {
            await Run(operation, UiText.CheckingChanges, async token =>
            {
                var id = await Task.Run(() => _profiles.RestoreAsync(subject.Id, name, token), token);
                RefreshProfiles(id);
                Notify(UiText.PointRestored);
            });
        }
        else if (operation == Operation.Delete)
        {
            await Run(operation, UiText.CheckingChanges, async _ =>
            {
                await _profiles.DeleteCheckpointAsync(subject.Id);
                Notify(UiText.PointDeleted);
            });
        }
        else if (operation == Operation.Import && _report is { CanImport: true } report)
        {
            var paths = _files.ToArray();
            await Run(operation, UiText.Verifying, async token =>
            {
                var progress = new Progress<int>(i =>
                {
                    if (_busy == Operation.Import && !token.IsCancellationRequested)
                        BusyText.Text = string.Format(UiText.InstallingFile, i + 1, paths.Length, Path.GetFileName(paths[i]));
                });
                var id = await _profiles.ImportAsync(subject.Id, name, paths, report, progress, token);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    RefreshProfiles(id);
                    Notify(UiText.ImportReady);
                });
            });
        }
    }
}
