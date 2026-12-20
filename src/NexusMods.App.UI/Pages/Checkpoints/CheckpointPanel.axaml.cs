using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using NexusMods.Sdk.Loadouts;
using Microsoft.Extensions.Logging;
using NexusMods.Features.Updates;
using NexusMods.Sdk.Localization;
using NexusMods.App.UI.Windows;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed partial class CheckpointPanel : ToolPanel
{
    private CancellationTokenSource? _comparisonCancellation;
    private ProfileComparison? _comparison;
    private int _reading;
    private long _revision;

    internal void RefreshComparison() => UiOperation.Run(this, async () =>
    {
        var revision = ++_revision;
        if (_comparisonCancellation is { } previous) await previous.CancelAsync().ConfigureAwait(true);
        if (_revision != revision) return;
        _comparison = null;
        if (!Ready || !IsVisible) return;
        var profiles = Page.Profiles;
        PointOnlyChanges.IsEnabled = false;
        PointGroups.ItemsSource = null;
        PointGroupEmpty.IsVisible = false;
        PointSummary.Text = UiText.PointOtherGame;
        if (Page.Selected is not { } profile || Point is not { } point) return;

        using var source = new CancellationTokenSource();
        _comparisonCancellation = source;
        var token = source.Token;
        _reading++;
        PointSummary.Text = UiText.PointRead;
        try
        {
            // A single picker refresh can trigger several selection events. Only resolve the last one.
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            var result = await Task.Run(() => profiles.Compare(point.Id, profile.Id, token), token).ConfigureAwait(true);
            if (token.IsCancellationRequested) return;
            _comparison = result;
            PointOnlyChanges.IsEnabled = result.Comparable;
            PointSummary.Text = result.Comparable
                ? UiMessage.Format(UiText.PointChanges, result.SavedCount, result.Changes)
                : UiText.PointOtherGame;
            ShowComparison();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) when (SupportDialog.CanReport(e))
        {
            if (token.IsCancellationRequested) return;
            LogCompareFailure(Page.Log, e);
            PointSummary.Text = UiText.PointReadFailed;
        }
        finally
        {
            if (ReferenceEquals(source, _comparisonCancellation)) _comparisonCancellation = null;
            _reading--;
            if (Page.Parent == null) Page.Session.Release(Page);
        }
    });

    private void FilterComparison(object? sender, RoutedEventArgs args) => ShowComparison();

    private void ShowComparison()
    {
        if (_comparison is not { Comparable: true } result) return;
        var rows = PointOnlyChanges.IsChecked == true ? result.Rows.Where(x => x.Changed).ToArray() : result.Rows;
        PointGroups.ItemsSource = rows;
        PointGroupEmpty.IsVisible = rows.Count == 0;
        PointGroupEmpty.Text = result.Rows.Count == 0 ? UiText.PointNoGroups : UiText.PointNoChanges;
    }

    public CheckpointPanel() => InitializeComponent();

    private ProfileOption? Point => PointList.SelectedItem as ProfileOption;
    internal override bool CanRelease => _reading == 0;
    internal override void Leave()
    {
        _revision++;
        _comparisonCancellation?.Cancel();
    }

    internal override void UpdateState(bool idle)
    {
        CreatePointBar.IsVisible = Page.Selected != null;
        ProfileFiles.IsVisible = Page.Selected != null;
        ProfileFiles.IsEnabled = idle && Page.Selected != null;
        PointActions.IsVisible = Point != null;
        if (Point is { } point)
        {
            AutomationProperties.SetName(DeletePointButton, UiMessage.Format(UiText.PointDelete, point.Name));
            AutomationProperties.SetName(RestorePointButton, UiMessage.Format(UiText.PointRestoreInfo, point.Name));
        }
        if (Page.Selected is { } profile)
            AutomationProperties.SetName(CreatePointButton, $"{UiText.CreatePoint} · {profile.Label}");
        PointsEmpty.Text = Page.Selected == null ? UiText.PointAddGame : UiText.PointEmpty;
        CreatePointButton.IsEnabled = PointName.IsEnabled = idle && Page.Selected != null;
        PointList.IsEnabled = idle;
        ExportPointButton.IsEnabled = DeletePointButton.IsEnabled = RestorePointButton.IsEnabled = idle && Point != null;
    }

    internal void RefreshPoints(ProfileOption[] profiles, LoadoutId? preferred)
    {
        var points = profiles.Where(p => p.IsCheckpoint && (Page.PinnedProfile == null || string.Equals(p.Game, Page.Selected?.Game, StringComparison.Ordinal))).ToArray();
        var current = preferred ?? Point?.Id;
        var previousIndex = PointList.SelectedIndex;
        PointList.ItemsSource = points;
        PointList.SelectedItem = points.FirstOrDefault(p => p.Id == current) ??
            (points.Length == 0 ? null : points[Math.Clamp(previousIndex, 0, points.Length - 1)]);
        PointsEmpty.IsVisible = points.Length == 0;
        PointLayout.IsVisible = !PointsEmpty.IsVisible;
        RefreshComparison();
    }

    internal void FocusCurrentPoint()
    {
        if (Point == null)
        {
            PointName.Focus(NavigationMethod.Tab);
            return;
        }
        PointList.ScrollIntoView(Point);
        PointList.UpdateLayout();
        if (PointList.ContainerFromItem(Point)?.Focus(NavigationMethod.Tab) != true)
            PointList.Focus(NavigationMethod.Tab);
    }

    private void PointChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (!Ready) return;
        Page.UpdateControls();
        RefreshComparison();
    }

    private void CreatePoint(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (Page.Selected is not { } profile || Page.Busy != Operation.None) return;
        var name = PointName.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name)) name = $"{profile.Name} · {DateTime.Now:dd.MM.yyyy HH:mm}";
        await Page.RunAsync(Operation.Save, UiText.CheckingChanges, async token =>
        {
            var id = await Task.Run(() => Page.Profiles.SaveAsync(profile.Id, name, token), token).ConfigureAwait(true);
            PointName.Text = string.Empty;
            Page.RefreshProfiles(profile.Id, id);
            Page.Notify(UiText.PointSaved);
        }).ConfigureAwait(true);
    });

    private void AskRestore(object? sender, RoutedEventArgs e)
    {
        if (Point is not { } point) return;
        Page.Ask(UiText.PointRestore, UiMessage.Format(UiText.PointRestoreInfo, point.Name), UiText.PointRestore,
            (name, _) => Page.RunAsync(Operation.Restore, UiText.CheckingChanges, async token =>
            {
                var id = await Task.Run(() => Page.Profiles.RestoreAsync(point.Id, name, token), token).ConfigureAwait(true);
                Page.RefreshProfiles(id);
                Page.Notify(UiText.PointRestored);
            }), UiMessage.Format(UiText.NewCopy, point.Name));
    }

    private void AskDelete(object? sender, RoutedEventArgs e)
    {
        if (Point is not { } point) return;
        Page.Ask(UiMessage.Format(UiText.PointDelete, point.Name), UiText.PointDeleteInfo, UiText.Delete,
            (_, _) => Page.RunAsync(Operation.Delete, UiText.CheckingChanges, async _ =>
            {
                if (_comparisonCancellation is { } current) await current.CancelAsync().ConfigureAwait(true);
                await Page.Profiles.DeleteCheckpointAsync(point.Id).ConfigureAwait(true);
                Page.Notify(UiText.PointDeleted);
            }));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not compare checkpoint and current profile")]
    private static partial void LogCompareFailure(ILogger logger, Exception error);
}
