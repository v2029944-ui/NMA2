using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.LeftMenu.Items;

internal sealed partial class GameIndexDialog : Window
{
    private readonly ALoadoutSynchronizer _sync = null!;
    private readonly LoadoutId _profile;
    private CancellationTokenSource? _operation;
    private GameIndexPreview? _preview;
    private bool _closing;

    public GameIndexDialog() => InitializeComponent();

    internal GameIndexDialog(ALoadoutSynchronizer sync, LoadoutId profile) : this()
    {
        _sync = sync;
        _profile = profile;
        Opened += (_, _) =>
        {
            Dismiss.Focus();
            UiOperation.Run(this, () => CheckAsync(false));
        };
        Dismiss.Click += (_, _) => Close();
        Rescan.Click += (_, _) => UiOperation.Run(this, () => CheckAsync(false));
        Confirm.Click += (_, _) => UiOperation.Run(this, () => CheckAsync(true));
        Verified.IsCheckedChanged += (_, _) => UpdateButtons();
        Closing += (_, args) =>
        {
            if (_operation == null) return;
            args.Cancel = true;
            _closing = true;
            _operation.Cancel();
        };
    }

    internal static Task OpenAsync(ALoadoutSynchronizer sync, LoadoutId profile) =>
        Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
                return Task.CompletedTask;
            return new GameIndexDialog(sync, profile).ShowDialog(owner);
        });

    private void UpdateButtons()
    {
        Rescan.IsEnabled = _operation == null;
        Progress.IsVisible = _operation != null;
        Dismiss.Content = _operation == null ? UiText.Close : UiText.Cancel;
        Verified.IsVisible = _preview?.Status == GameIndexStatus.Ready;
        Confirm.IsEnabled = Verified.IsVisible && Verified.IsChecked == true && _operation == null;
    }

    private async Task CheckAsync(bool confirm)
    {
        if (_operation != null || (confirm && !Confirm.IsEnabled)) return;
        using var operation = new CancellationTokenSource();
        _operation = operation;
        var reviewed = _preview;
        _preview = null;
        Verified.IsChecked = false;
        Versions.Text = Counts.Text = "";
        Entries.ItemsSource = null;
        Message.Text = UiText.GameReviewIndexScan;
        UpdateButtons();
        try
        {
            var token = operation.Token;
            if (confirm)
            {
                await Task.Run(() => _sync.ConfirmGameIndexAsync(reviewed!, token), token).ConfigureAwait(true);
                Message.Text = UiText.GameReviewIndexSuccess;
                return;
            }
            var result = await Task.Run(() => ReadAsync(token), token).ConfigureAwait(true);
            token.ThrowIfCancellationRequested();
            ShowPreview(result.Preview, result.Rows);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception ex) when (Windows.SupportDialog.CanReport(ex))
        {
            string[] messages = [UiText.GameReviewIndexStale, UiText.GameReviewIndexMoved,
                UiText.GameReviewIndexAmbiguous, UiText.GameReviewIndexBlocked];
            Message.Text = messages.Contains(ex.Message, StringComparer.Ordinal) ? ex.Message : UiText.ReadFailed;
        }
        finally
        {
            _operation = null;
            UpdateButtons();
            if (_closing) Close();
        }
    }

    private async Task<(GameIndexPreview Preview, string[] Rows)> ReadAsync(CancellationToken token)
    {
        var preview = await _sync.PreviewGameIndexAsync(_profile, token).ConfigureAwait(false);
        return (preview, preview.Files.Select(Describe).ToArray());
    }

    private void ShowPreview(GameIndexPreview preview, string[] rows)
    {
        _preview = preview;
        Versions.Text = $"{preview.Store.Value} · {UiText.GameReviewIndexVersion}\n" +
            $"{VersionLabel(preview.RecordedVersion, preview.RecordedIds)} → {VersionLabel(preview.DetectedVersion, preview.DetectedIds)}";
        Counts.Text = string.Join(" · ", preview.Files.GroupBy(file => file.Origin)
            .Select(group => $"{Origin(group.Key)} {group.Count()}"));
        Entries.ItemsSource = rows;
        Message.Text = preview.Status switch
        {
            GameIndexStatus.Ready => UiText.GameReviewIndexReady,
            GameIndexStatus.ActiveProfile => UiText.GameReviewIndexActive,
            GameIndexStatus.ManifestUnavailable => UiText.GameReviewIndexNoStore,
            _ => UiText.GameReviewIndexBlocked,
        };
    }

    private static string VersionLabel(VanityVersion version, IReadOnlyList<LocatorId> ids)
    {
        var label = version == VanityVersion.DefaultValue ? "?" : version.Value;
        return ids.Count == 0 ? label : $"{label} ({string.Join(", ", ids.Select(id => id.Value))})";
    }

    private static string Origin(GameIndexOrigin origin) => origin switch
    {
        GameIndexOrigin.Manifest => UiText.GameReviewIndexManifest,
        GameIndexOrigin.Local => UiText.GameReviewIndexLocal,
        _ => UiText.GameReviewIndexUnknown,
    };

    private static string Describe(GameIndexEntry file)
    {
        var change = file.Change switch
        {
            GameIndexChange.Added => UiText.VAdded,
            GameIndexChange.Changed => UiText.GameReviewIndexChanged,
            _ when file.Actual == null => UiText.GameReviewIndexRemoved,
            _ => UiText.GameReviewIndexUnchanged,
        };
        var owner = file.ProfileOwned ? " · " + UiText.GameReviewIndexOwned : "";
        return $"{file.Path.Path} · {change} · {Origin(file.Origin)}{owner}\n" +
            $"XXH3  {file.Indexed?.Hash.ToString() ?? "—"} → {file.Actual?.Hash.ToString() ?? "—"}";
    }
}
