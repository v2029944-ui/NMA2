using Avalonia.Interactivity;
using Microsoft.Extensions.Logging;
using NexusMods.App.UI.Workbench;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.ModTools;

public partial class ModToolsView
{
    private CancellationTokenSource? _comparisonCancellation;
    private ProfileComparison? _comparison;
    private int _reading;

    private async void RefreshComparison()
    {
        _comparisonCancellation?.Cancel();
        _comparison = null;
        if (!_loaded || _tab != ModTool.Points || !IsVisible || _profiles is not { } profiles) return;
        PointOnlyChanges.IsEnabled = false;
        PointGroups.ItemsSource = null;
        PointGroupEmpty.IsVisible = false;
        PointSummary.Text = UiText.PointOtherGame;
        if (Selected is not { } profile || Point is not { } point) return;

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
            var result = await Task.Run(() => profiles.Compare(point.Id, profile.Id, token), token);
            if (token.IsCancellationRequested) return;
            _comparison = result;
            PointOnlyChanges.IsEnabled = result.Comparable;
            PointSummary.Text = result.Comparable
                ? string.Format(UiText.PointChanges, result.SavedCount, result.Changes)
                : UiText.PointOtherGame;
            ShowComparison();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e)
        {
            if (token.IsCancellationRequested) return;
            _log?.LogWarning(e, "Could not compare checkpoint and current profile");
            PointSummary.Text = UiText.PointReadFailed;
        }
        finally
        {
            if (ReferenceEquals(source, _comparisonCancellation)) _comparisonCancellation = null;
            _reading--;
            if (Parent == null) _session.Release(this);
        }
    }

    private void FilterComparison(object? sender, RoutedEventArgs args) => ShowComparison();

    private void ShowComparison()
    {
        if (_comparison is not { Comparable: true } result) return;
        var rows = PointOnlyChanges.IsChecked == true ? result.Rows.Where(x => x.Changed).ToArray() : result.Rows;
        PointGroups.ItemsSource = rows;
        PointGroupEmpty.IsVisible = rows.Length == 0;
        PointGroupEmpty.Text = result.Rows.Length == 0 ? UiText.PointNoGroups : UiText.PointNoChanges;
    }
}
