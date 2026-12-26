using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.Sdk.Localization;
using NexusMods.App.UI.Windows;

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

    internal UpdateActivity(UpdateHistory receipt, bool canUndo, bool readOnly)
    {
        Receipt = receipt;
        CanAct = canUndo && !readOnly;
        Date = Local(receipt.Time);
        Files = string.Join("\n", receipt.Changes.Select(c => $"{c.Name}    {c.FromVersion}  →  {c.ToVersion}"));
        Profiles = Names(receipt.Changes.SelectMany(c => c.Sites));
        Status = receipt.Undone is { } undone ? UiMessage.Format(UiText.RUndone, Local(undone)) :
            readOnly ? UiText.GameChangesUnavailable :
            receipt.Profiles == 0 ? UiText.VFileStored :
            receipt.RetainUntil is { } expiry && expiry <= DateTimeOffset.UtcNow && !canUndo ? UiText.RExpired :
            !canUndo ? UiText.RNoUndo :
            receipt.RetainUntil is { } until && until > DateTimeOffset.UtcNow ?
                UiMessage.Format(UiText.RUntil, Local(until)) : UiText.RCanUndo;
    }

    internal UpdateActivity(PendingBatch pending, int ready, bool readOnly)
    {
        Pending = pending;
        CanAct = !readOnly;
        Date = Local(pending.Started);
        Files = string.Join("\n", pending.Items.Select(i => $"{i.Name}    {i.From}  →  {i.To}"));
        Profiles = Names(pending.Items.SelectMany(i => i.Sites));
        var count = pending.Items.Where(i => i.Remote.HasValue).DistinctBy(i => i.Remote).Count();
        Status = readOnly ? UiText.GameChangesUnavailable : UiMessage.Format(UiText.RReady, ready, count);
    }
}

public sealed partial class VersionPanel
{
    private enum VersionTool { None, Details, History, Transfers }
    private VersionTool _tool;

    private void BackToVersions(object? sender, RoutedEventArgs e)
    {
        _tool = VersionTool.None;
        Page.NoticePanel.IsVisible = false;
        Page.UpdateControls();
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
        if (Page.Busy != Operation.None || Page.DialogOpen) return;
        Page.NoticePanel.IsVisible = false;
        _tool = tool;
        RefreshTools();
        Page.UpdateControls();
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

    private static bool IncludesReadOnly(UpdateHistory receipt, Func<ulong, bool> editable) =>
        receipt.Changes.Any(c => c.Sites.Count != 0 && (!editable(c.From) || !editable(c.To)));

    private static bool IncludesReadOnly(PendingBatch pending, Func<ulong, bool> editable) =>
        pending.Items.Any(i => !editable(i.Source) || i.Local is { } local && !editable(local));

    private void ShowActivity()
    {
        var history = _tool == VersionTool.History;
        AutomationProperties.SetName(ActivityPanel, history ? UiText.RHistory : UiText.RQueue);
        ActivityHint.Text = history ? UiText.RHistoryIntro : UiText.RQueueIntro;
        var editable = ArchiveAccess();
        var items = history
            ? Catalog.History().Select(h =>
            {
                var blocked = IncludesReadOnly(h, editable);
                return new UpdateActivity(h, !blocked && Catalog.CanUndo(h), blocked);
            }).ToArray()
            : Catalog.Pending().Select(p =>
            {
                var blocked = IncludesReadOnly(p, editable);
                return new UpdateActivity(p, blocked ? 0 : Catalog.ReadyCount(p), blocked);
            }).ToArray();
        ActivityEmpty.Text = history ? UiText.RHistoryEmpty : UiText.RQueueEmpty;
        ActivityEmpty.IsVisible = items.Length == 0;
        ActivityList.IsVisible = items.Length > 0;
        ActivityList.ItemsSource = items;
    }

    private void ActivityClicked(object? sender, RoutedEventArgs e) => UiOperation.Run(this, async () =>
    {
        if (sender is not Button { DataContext: UpdateActivity { CanAct: true } row }) return;
        if (row.Pending is { } pending)
        {
            await ResumeTransfer(pending).ConfigureAwait(true);
            return;
        }
        if (row.Receipt is not { } receipt || IncludesReadOnly(receipt, ArchiveAccess())) return;
        var summary = string.Join("\n\n", receipt.Changes.Where(c => c.Sites.Count > 0).Select(c =>
            $"{c.Name}   ·   {c.ToVersion}  →  {c.FromVersion}\n{string.Join(", ", c.Sites.Select(s => s.Name).Distinct())}"));
        AskVersions(UiText.RUndoTitle, $"{UiText.RUndoInfo}\n\n{summary}", UiText.RUndo, false, _ =>
            Page.RunAsync(Operation.Versions, UiText.VBusy, async token =>
            {
                try
                {
                    if (IncludesReadOnly(receipt, ArchiveAccess())) { Page.Notify(UiText.GameChangesUnavailable, true); return; }
                    await Task.Run(() => Catalog.UndoAsync(receipt.Id, token), token).ConfigureAwait(true);
                    Page.Notify(UiText.RUndoDone);
                }
                catch (Exception ex) when (SupportDialog.CanReport(ex)) { Page.Failure(ex, UiText.RUndoFailed); }
                Page.RefreshProfiles(Page.Selected?.Id);
                await ReloadVersionsAsync(token).ConfigureAwait(true);
            }));
    });

    private async Task ResumeTransfer(PendingBatch batch)
    {
        if (IncludesReadOnly(batch, ArchiveAccess())) { Page.Notify(UiText.GameChangesUnavailable, true); return; }
        ModChoice[]? verified = null;
        long? applied = null;
        var profile = Page.Selected?.Id;
        await Page.RunAsync(Operation.ReadVersions, UiText.VLoading, async token =>
        {
            try
            {
                var plan = await Task.Run(() => Catalog.ResumePlanAsync(batch, token), token).ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                if (_tool != VersionTool.Transfers || profile != Page.Selected?.Id) return;
                Page.RefreshProfiles(batch.SelectedProfile());
                if (Page.Selected?.Id != batch.SelectedProfile()) throw new InvalidOperationException("Queue profile changed");
                applied = await ReloadVersionsAsync(token).ConfigureAwait(true);
                if (applied.HasValue) verified = plan;
            }
            catch (UnauthorizedAccessException) when (!token.IsCancellationRequested) { Page.Notify(UiText.RQueueAccount, true); }
            catch (InvalidOperationException) when (!token.IsCancellationRequested) { Page.Notify(UiText.RQueueChanged, true); }
        }).ConfigureAwait(true);
        if (verified != null && applied == _readGeneration && _tool == VersionTool.Transfers &&
            Page.Selected?.Id == batch.SelectedProfile()) AskBatch(verified, resume: batch);
    }

    private void DiscardTransfer(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: UpdateActivity { Pending: { } batch } row }) return;
        AskVersions(UiText.RDiscardTitle, $"{UiText.RDiscardInfo}\n\n{row.Files}", UiText.RDiscard, false, _ =>
            Page.RunAsync(Operation.Versions, UiText.VRemoving, async token =>
            {
                await Catalog.DiscardAsync(batch.Id).ConfigureAwait(true);
                await ReloadVersionsAsync(token).ConfigureAwait(true);
                Page.Notify(UiText.RDiscarded);
            }));
    }
}
