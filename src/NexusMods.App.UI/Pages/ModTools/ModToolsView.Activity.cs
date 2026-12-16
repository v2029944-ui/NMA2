using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using NexusMods.App.UI.Workbench;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Pages.ModTools;

public sealed class UpdateActivity
{
    internal UpdateHistory? Receipt { get; }
    internal PendingBatch? Pending { get; }
    public string Date { get; }
    public string Files { get; }
    public string Profiles { get; }
    public bool HasProfiles => Profiles.Length != 0;
    public string Status { get; }
    public string Action => Pending == null ? UiText.RUndo : UiText.RResume;
    public bool CanAct { get; }
    public bool CanDiscard => Pending != null;
    public IBrush Color => Brush.Parse(CanAct ? Pending == null ? "#83DEBB" : "#C9AEFF" : "#A6A9BC");

    private static string Local(DateTimeOffset time) => time.ToLocalTime().ToString("dd.MM.yyyy   HH:mm");
    private static string Names(IEnumerable<InstallSite> sites) =>
        string.Join("   ·   ", sites.DistinctBy(s => s.Profile).Select(s => s.Name));

    internal UpdateActivity(UpdateHistory receipt, bool canUndo)
    {
        Receipt = receipt;
        CanAct = canUndo;
        Date = Local(receipt.Time);
        Files = string.Join("\n", receipt.Changes.Select(c => $"{c.Name}    {c.FromVersion}  →  {c.ToVersion}"));
        Profiles = Names(receipt.Changes.SelectMany(c => c.Sites));
        Status = receipt.Undone is { } undone ? string.Format(UiText.RUndone, Local(undone)) :
            receipt.Profiles == 0 ? UiText.VFileStored :
            receipt.RetainUntil is { } expiry && expiry <= DateTimeOffset.UtcNow && !canUndo ? UiText.RExpired :
            !canUndo ? UiText.RNoUndo :
            receipt.RetainUntil is { } until && until > DateTimeOffset.UtcNow ?
                string.Format(UiText.RUntil, Local(until)) : UiText.RCanUndo;
    }

    internal UpdateActivity(PendingBatch pending, int ready)
    {
        Pending = pending;
        CanAct = true;
        Date = Local(pending.Started);
        Files = string.Join("\n", pending.Items.Select(i => $"{i.Name}    {i.From}  →  {i.To}"));
        Profiles = Names(pending.Items.SelectMany(i => i.Sites));
        var count = pending.Items.Where(i => i.Remote.HasValue).DistinctBy(i => i.Remote).Count();
        Status = string.Format(UiText.RReady, ready, count);
    }
}

public partial class ModToolsView
{
    private enum VersionTool { None, Details, History, Transfers }
    private VersionTool _tool;

    private void BackToVersions(object? sender, RoutedEventArgs e)
    {
        _tool = VersionTool.None;
        NoticePanel.IsVisible = false;
        UpdateControls();
        if (SelectedVersion is { } row)
        {
            VersionList.ScrollIntoView(row);
            VersionList.ContainerFromItem(row)?.Focus();
        }
    }

    private void OpenHistory(object? sender, RoutedEventArgs e) => OpenTool(VersionTool.History);
    private void OpenTransfers(object? sender, RoutedEventArgs e) => OpenTool(VersionTool.Transfers);

    private void OpenTool(VersionTool tool)
    {
        if (_busy != Operation.None || DialogOpen || _catalog == null) return;
        NoticePanel.IsVisible = false;
        _tool = tool;
        RefreshTools();
        UpdateControls();
        BackToVersionsButton.Focus();
    }

    private void RefreshTools()
    {
        if (_tool == VersionTool.None) return;
        ToolsHistoryButton.Classes.Set("active", _tool == VersionTool.History);
        ToolsQueueButton.Classes.Set("active", _tool == VersionTool.Transfers);
        ModPanel.IsVisible = _tool == VersionTool.Details;
        DetailActions.IsVisible = ModPanel.IsVisible;
        ActivityPanel.IsVisible = !ModPanel.IsVisible;
        if (ActivityPanel.IsVisible) ShowActivity();
        else if (DetailHeader.DataContext is VersionRow previous &&
                 _versions.FirstOrDefault(x => x.Choice.File.Id == previous.Choice.File.Id) is { } row)
            ShowModDetails(row);
        else _tool = VersionTool.None;
    }

    private void ShowActivity()
    {
        if (_catalog == null) return;
        var history = _tool == VersionTool.History;
        AutomationProperties.SetName(ActivityPanel, history ? UiText.RHistory : UiText.RQueue);
        ActivityHint.Text = history ? UiText.RHistoryIntro : UiText.RQueueIntro;
        var items = history
            ? _catalog.History().Select(h => new UpdateActivity(h, _catalog.CanUndo(h))).ToArray()
            : _catalog.Pending().Select(p => new UpdateActivity(p, _catalog.ReadyCount(p))).ToArray();
        ActivityEmpty.Text = history ? UiText.RHistoryEmpty : UiText.RQueueEmpty;
        ActivityEmpty.IsVisible = items.Length == 0;
        ActivityList.IsVisible = items.Length > 0;
        ActivityList.ItemsSource = items;
    }

    private async void ActivityClicked(object? sender, RoutedEventArgs e)
    {
        if (_catalog == null || sender is not Button { DataContext: UpdateActivity { CanAct: true } row }) return;
        if (row.Pending is { } pending)
        {
            await ResumeTransfer(pending);
            return;
        }
        if (row.Receipt is not { } receipt) return;
        var summary = string.Join("\n\n", receipt.Changes.Where(c => c.Sites.Length > 0).Select(c =>
            $"{c.Name}   ·   {c.ToVersion}  →  {c.FromVersion}\n{string.Join(", ", c.Sites.Select(s => s.Name).Distinct())}"));
        AskVersions(UiText.RUndoTitle, $"{UiText.RUndoInfo}\n\n{summary}", UiText.RUndo, false, _ =>
            Run(Operation.Versions, UiText.VBusy, async token =>
            {
                try
                {
                    await Task.Run(() => _catalog.UndoAsync(receipt.Id, token), token);
                    Notify(UiText.RUndoDone);
                }
                catch (Exception ex) { Failure(ex, UiText.RUndoFailed); }
                RefreshProfiles(Selected?.Id);
                await ReloadVersionsAsync(token);
            }));
    }

    private async Task ResumeTransfer(PendingBatch batch)
    {
        if (_catalog == null) return;
        ModChoice[]? verified = null;
        await Run(Operation.ReadVersions, UiText.VLoading, async token =>
        {
            try
            {
                var plan = await Task.Run(() => _catalog.ResumePlanAsync(batch, token), token);
                RefreshProfiles(batch.SelectedProfile());
                if (Selected?.Id != batch.SelectedProfile()) throw new InvalidOperationException("Queue profile changed");
                await ReloadVersionsAsync(token);
                verified = plan;
            }
            catch (UnauthorizedAccessException) { Notify(UiText.RQueueAccount, true); }
            catch (InvalidOperationException) { Notify(UiText.RQueueChanged, true); }
        });
        if (verified != null && _tool == VersionTool.Transfers) AskBatch(verified, resume: batch);
    }

    private void DiscardTransfer(object? sender, RoutedEventArgs e)
    {
        if (_catalog == null || sender is not Button { DataContext: UpdateActivity { Pending: { } batch } row }) return;
        AskVersions(UiText.RDiscardTitle, $"{UiText.RDiscardInfo}\n\n{row.Files}", UiText.RDiscard, false, _ =>
            Run(Operation.Versions, UiText.VRemoving, async token =>
            {
                await _catalog.DiscardAsync(batch.Id);
                await ReloadVersionsAsync(token);
                Notify(UiText.RDiscarded);
            }));
    }
}
