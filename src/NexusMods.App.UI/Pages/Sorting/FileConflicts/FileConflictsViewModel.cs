using NexusMods.Sdk.Localization;
using System.ComponentModel;
using System.Globalization;
using System.Diagnostics;
using System.Text;
using Avalonia.Controls;
using Avalonia.Controls.Models.TreeDataGrid;
using DynamicData;
using NexusMods.Sdk;
using DynamicData.Kernel;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Controls.MarkdownRenderer;
using NexusMods.App.UI.Dialog;
using NexusMods.App.UI.Dialog.Enums;
using NexusMods.App.UI.Windows;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Sdk;
using R3;
using ReactiveUI;

namespace NexusMods.App.UI.Pages.Sorting;

public class FileConflictsViewModel : AViewModel<IFileConflictsViewModel>, IFileConflictsViewModel
{
    public FileConflictsTreeDataGridAdapter TreeDataGridAdapter { get; }

    private readonly BindableReactiveProperty<ListSortDirection> _sortDirectionCurrent;
    private readonly ConflictPriorityEditor _editor;
    private readonly BindableReactiveProperty<bool> _canUndo = new(false);
    private readonly BindableReactiveProperty<string> _status = new(UiText.HigherWins, StringComparer.Ordinal);
    private bool _editing;

    public IReadOnlyBindableReactiveProperty<bool> CanUndoPriorityChange => _canUndo;
    public IReadOnlyBindableReactiveProperty<string> PriorityStatus => _status;
    public IReadOnlyBindableReactiveProperty<ListSortDirection> SortDirectionCurrent => _sortDirectionCurrent;
    public IReadOnlyBindableReactiveProperty<bool> IsAscending { get; }

    public R3.ReactiveCommand SwitchSortDirectionCommand { get; }

    public FileConflictsViewModel(IServiceProvider serviceProvider, IWindowManager windowManager, LoadoutId loadoutId)
    {
        var connection = serviceProvider.GetRequiredService<IConnection>();

        var loadout = Loadout.Load(connection.Db, loadoutId);
        Debug.Assert(loadout.IsValid());

        var synchronizer = loadout.InstallationInstance.GetGame().Synchronizer;
        _editor = new ConflictPriorityEditor(connection, serviceProvider.GetRequiredService<ILoadoutManager>(), loadoutId);

        _sortDirectionCurrent = new BindableReactiveProperty<ListSortDirection>(ListSortDirection.Ascending);
        IsAscending = _sortDirectionCurrent.Select(direction => direction == ListSortDirection.Ascending).ToBindableReactiveProperty();

        SwitchSortDirectionCommand = new R3.ReactiveCommand(_ =>
        {
            var newDirection = SortDirectionCurrent.Value == ListSortDirection.Ascending
                ? ListSortDirection.Descending
                : ListSortDirection.Ascending;
            _sortDirectionCurrent.Value = newDirection;
        });

        TreeDataGridAdapter = new FileConflictsTreeDataGridAdapter(serviceProvider, connection, synchronizer, SortDirectionCurrent.AsObservable(), loadoutId);

        this.WhenActivated(disposables =>
        {
            TreeDataGridAdapter.Activate().AddTo(disposables);

            TreeDataGridAdapter.MessageSubject.SubscribeAwait(async (msg, cancellationToken) =>
            {
                await msg.Match<Task>(
                    viewConflictsMessage => HandleViewConflictsMessage(viewConflictsMessage, windowManager, serviceProvider),
                    moveUp => MoveAsync(moveUp.Item.Key, moveUp.Item.Get<FileConflictsComponents.NeighbourIds>(FileConflictsColumns.IndexColumn.NeighbourIdsComponentKey), _sortDirectionCurrent.Value, moveUp: true),
                    moveDown => MoveAsync(moveDown.Item.Key, moveDown.Item.Get<FileConflictsComponents.NeighbourIds>(FileConflictsColumns.IndexColumn.NeighbourIdsComponentKey), _sortDirectionCurrent.Value, moveUp: false)
                ).ConfigureAwait(true);
            }).AddTo(disposables);

            // Update drop position indicator
            TreeDataGridAdapter.RowDragOverSubject.Subscribe(dragDropPayload =>
            {
                var (sourceModels, targetModel, eventArgs) = dragDropPayload;

                if (eventArgs.Position != TreeDataGridRowDropPosition.Inside) return;

                // Update the drop position for the inside case to be before or after
                eventArgs.Position = PointerIsInVerticalTopHalf(eventArgs) ? TreeDataGridRowDropPosition.Before : TreeDataGridRowDropPosition.After;
            }).AddTo(disposables);

            // Handle row drops
            TreeDataGridAdapter.RowDropSubject.SubscribeAwait(async (eventPayload, _) =>
            {
                var (itemModels, targetModel, nextTarget, prevTarget, eventArgs) = eventPayload;

                var itemIds = itemModels.Select(x => (LoadoutItemGroupPriorityId)x.Key).ToArray();
                if (itemIds.Length == 0) return;

                var losingItemModel = (eventArgs.Position, SortDirectionCurrent.Value) switch
                {
                    (TreeDataGridRowDropPosition.Before, ListSortDirection.Ascending) => prevTarget,
                    (TreeDataGridRowDropPosition.Before, ListSortDirection.Descending) => targetModel,
                    (TreeDataGridRowDropPosition.After, ListSortDirection.Ascending) => targetModel,
                    (TreeDataGridRowDropPosition.After, ListSortDirection.Descending) => nextTarget,
                    (TreeDataGridRowDropPosition.Inside, ListSortDirection.Ascending) => PointerIsInVerticalTopHalf(eventArgs) ? prevTarget : targetModel,
                    (TreeDataGridRowDropPosition.Inside, ListSortDirection.Descending) => PointerIsInVerticalTopHalf(eventArgs) ? targetModel : nextTarget,
                };

                var loserId = losingItemModel.Convert(x => (LoadoutItemGroupPriorityId)x.Key);
                await MoveAsync(itemIds, loserId.HasValue ? loserId.Value : null).ConfigureAwait(true);
            },
            awaitOperation: AwaitOperation.Drop).AddTo(disposables);
        });
    }

    public Task UndoPriorityChangeAsync() => EditPriorityAsync(_editor.UndoAsync, UiText.ReviewUiPriorityRestored);

    private Task MoveAsync(LoadoutItemGroupPriorityId[] items, LoadoutItemGroupPriorityId? after) =>
        EditPriorityAsync(() => _editor.MoveAsync(items, after), UiText.ReviewUiPriorityApplied);

    private async Task EditPriorityAsync(Func<Task<bool>> edit, string success)
    {
        if (_editing) return;
        _editing = true;
        _canUndo.Value = false;
        try
        {
            _status.Value = await edit().ConfigureAwait(true) ? success : UiText.VChanged;
        }
        catch (Exception error) when (SupportDialog.CanReport(error))
        {
            _status.Value = SupportDialog.FailureText(error, UiText.Conflicts, UiText.VChanged);
        }
        finally
        {
            _canUndo.Value = _editor.CanUndo;
            _editing = false;
        }
    }

    private Task MoveAsync(EntityId toMove, FileConflictsComponents.NeighbourIds neighbourIds, ListSortDirection sortDirection, bool moveUp)
    {
        var (winnerId, loserId) = (sortDirection, moveUp) switch
        {
            (ListSortDirection.Ascending, moveUp: false) => (toMove, neighbourIds.Next.Value),
            (ListSortDirection.Ascending, moveUp: true) => (neighbourIds.Prev.Value, toMove),
            (ListSortDirection.Descending, moveUp: false) => (neighbourIds.Prev.Value, toMove),
            (ListSortDirection.Descending, moveUp: true) => (toMove, neighbourIds.Next.Value),
        };

        return MoveAsync([LoadoutItemGroupPriorityId.From(winnerId)], LoadoutItemGroupPriorityId.From(loserId));
    }

    private static async Task HandleViewConflictsMessage(
        FileConflictsTreeDataGridAdapter.ViewConflictsMessage msg,
        IWindowManager windowManager,
        IServiceProvider serviceProvider)
    {
        var db = serviceProvider.GetRequiredService<IConnection>().Db;
        var priority = LoadoutItemGroupPriority.Load(db, msg.PriorityId);

        if (!priority.IsValid()) return;
        var markdownRendererViewModel = serviceProvider.GetRequiredService<IMarkdownRendererViewModel>();
        markdownRendererViewModel.Contents = DescribeConflicts(db, msg);

        _ = await windowManager.ShowDialog(DialogFactory.CreateStandardDialog(title: UiMessage.Format(UiText.ConflictsOf, priority.Target.AsLoadoutItem().Name), new StandardDialogParameters
        {
            Markdown = markdownRendererViewModel,
        }, buttonDefinitions: [DialogStandardButtons.Close]), DialogWindowType.Modeless).ConfigureAwait(true);
    }

    internal static string DescribeConflicts(IDb db, FileConflictsTreeDataGridAdapter.ViewConflictsMessage msg)
    {
        if (!LoadoutItemGroupPriority.Load(db, msg.PriorityId).IsValid()) return UiText.VChanged;
        var groups = msg.Conflicts.GroupBy(pair => pair.Winner.Path);
        var sb = new StringBuilder();
        sb.AppendLine(UiText.HigherWins);
        foreach (var group in groups)
        {
            sb.AppendLine();
            sb.AppendLine(CultureInfo.CurrentCulture, $"## {Inline(group.Key.ToString())}");
            var winner = group.First().Winner;
            var losers = group.Select(pair => pair.Loser).DistinctBy(row => row.FileId)
                .OrderByDescending(row => row.IsOverride).ThenByDescending(row => row.Rank)
                .ThenByDescending(row => row.GroupId).ThenByDescending(row => row.FileId).ToArray();
            if (!winner.IsOverride && losers.Any(row => row.Rank == winner.Rank))
            {
                sb.AppendLine(UiText.ReviewUiPriorityTie);
                sb.AppendLine(UiText.ReviewUiOrderTie);
            }

            sb.AppendLine(UiMessage.Format(msg.PriorityId.Value == winner.PriorityId ? UiText.WinnerSelf : UiText.Winner, Describe(winner)));
            sb.AppendLine();
            sb.AppendLine(UiText.Overridden);
            sb.AppendLine();
            foreach (var loser in losers)
                sb.AppendLine(msg.PriorityId.Value == loser.PriorityId
                    ? UiMessage.Format(UiText.OverriddenSelf, Describe(loser))
                    : $"* {Describe(loser)}");
        }

        return sb.ToString();

        static string Describe(FileConflictParticipant row)
        {
            var reason = row.IsOverride ? UiText.ReviewUiProfileOverride :
                row.PriorityId.HasValue ? $"{UiText.Priority} {row.Rank}" : UiText.ReviewUiRankReadOnly;
            var access = row.IsOverride && !row.PriorityId.HasValue ? $" · {UiText.ReadOnly}" : "";
            return $"{Inline(row.Name)} · {reason}{access}";
        }

        // File paths and mod names are user content, not Markdown.
        static string Inline(string text) => $"`{text.Replace('`', '′').ReplaceLineEndings(" ")}`";
    }

    private static bool PointerIsInVerticalTopHalf(TreeDataGridRowDragEventArgs eventArgs)
    {
        var positionY = eventArgs.Inner.GetPosition(eventArgs.TargetRow).Y / eventArgs.TargetRow.Bounds.Height;
        return positionY < 0.5;
    }
}
