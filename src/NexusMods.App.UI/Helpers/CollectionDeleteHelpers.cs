using System.Reactive.Linq;
using Avalonia.Threading;
using DynamicData;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Dialog;
using NexusMods.App.UI.Dialog.Enums;
using NexusMods.App.UI.Pages.CollectionDownload;
using NexusMods.App.UI.Pages.LoadoutPage;
using NexusMods.App.UI.Resources;
using NexusMods.App.UI.Windows;
using NexusMods.App.UI.WorkspaceSystem;
using NexusMods.Collections;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Localization;
using NexusMods.UI.Sdk;
using NexusMods.UI.Sdk.Dialog;
using NexusMods.UI.Sdk.Dialog.Enums;
using R3;

namespace NexusMods.App.UI.Helpers;

public static class CollectionDeleteHelpers
{
    /// <summary>
    /// Observes whether the collection group can be deleted.
    /// </summary>
    /// <remarks>
    /// Editable collections can only be deleted if there is more than one editable collection.
    /// Nexus collections (read-only) can always be deleted.
    /// </remarks>
    /// <param name="collectionId">The collection group identifier.</param>
    /// <param name="connection">The connection containing the collection.</param>
    /// <param name="activator">Activation of the menu item or page which owns the command.</param>
    /// <returns>An observable that indicates whether the collection can be deleted.</returns>
    public static IObservable<bool> ObserveCanDeleteCollection(
        CollectionGroupId collectionId,
        IConnection connection,
        ReactiveUI.ViewModelActivator activator)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(activator);
        var group = CollectionGroup.Load(connection.Db, collectionId);
        // Read-only collections can always be removed
        if (group.IsReadOnly)
            return System.Reactive.Linq.Observable.Return(true);

        var loadoutId = group.AsLoadoutItemGroup().AsLoadoutItem().LoadoutId;

        var permission = CollectionGroup
            .ObserveAll(connection)
            .FilterImmutable(g => g.AsLoadoutItemGroup().AsLoadoutItem().LoadoutId == loadoutId && !g.IsReadOnly)
            .QueryWhenChanged(query => query.Count)
            .ToObservable()
            .Select(count => count > 1)
            .ObserveOnUIThreadDispatcher()
            .AsSystemObservable();

        // Both command types subscribe at construction. Release the database observer when
        // the owner detaches, then request a fresh count when it becomes active again.
        return activator.Activated.Select(_ => permission)
            .Merge(activator.Deactivated.Select(_ => System.Reactive.Linq.Observable.Return(false)))
            .Switch()
            .StartWith(false)
            .DistinctUntilChanged();
    }

    /// <summary>
    /// Deletes the collection group asynchronously.
    /// </summary>
    /// <remarks>
    /// This takes care of replacing any open pages related to the collection before deletion,
    /// as well as showing a toast notification after deletion.
    /// </remarks>
    /// <param name="collectionId">The collection group identifier.</param>
    /// <returns>True if the collection was removed.</returns>
    public static async Task<bool> DeleteCollectionAsync(
        CollectionGroupId collectionId,
        ILoadoutManager loadoutManager,
        IWorkspaceController workspaceController,
        IConnection connection,
        IWindowNotificationService notificationService)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(loadoutManager);
        ArgumentNullException.ThrowIfNull(workspaceController);
        ArgumentNullException.ThrowIfNull(notificationService);
        var group = CollectionGroup.Load(connection.Db, collectionId);
        try
        {
            if (!group.IsValid()) throw new CollectionRemovalException();
            await loadoutManager.RemoveCollection(collectionId).ConfigureAwait(false);
        }
        catch (CollectionRemovalException)
        {
            await Dispatcher.UIThread.InvokeAsync(() =>
                notificationService.ShowToast(UiText.CollectionDeleteBlocked, ToastNotificationVariant.Failure));
            return false;
        }

        // Use the original snapshot for navigation only after the removal has committed.
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (group.TryGetAsNexusCollectionLoadoutGroup(out var nexusCollectionGroup))
            {
                var pageData = new PageData
                {
                    FactoryId = CollectionDownloadPageFactory.StaticId,
                    Context = new CollectionDownloadPageContext
                    {
                        TargetLoadout = group.AsLoadoutItemGroup().AsLoadoutItem().LoadoutId,
                        CollectionRevisionMetadataId = nexusCollectionGroup.RevisionId,
                    },
                };
                workspaceController.ReplacePages<CollectionLoadoutPageContext>(
                    context => context.GroupId == collectionId, pageData);
            }
            else
            {
                workspaceController.ReplacePages<LoadoutPageContext>(
                    context => context.GroupScope == collectionId);
            }

            notificationService.ShowToast(Language.ToastNotification_Collection_removed);
        });
        return true;
    }

    /// <summary>
    /// Shows a delete confirmation dialog for the collection.
    /// </summary>
    /// <param name="collectionName">The name of the collection to be deleted.</param>
    /// <param name="windowManager">The window manager to show the dialog.</param>
    /// <returns>True if the user confirms deletion; otherwise, false.</returns>
    public static async Task<bool> ShowDeleteConfirmationDialogAsync(
        string collectionName,
        IWindowManager windowManager)
    {
        var dialog = DialogFactory.CreateStandardDialog(
            title: Language.Loadout_DeleteCollection_Confirmation_Title,
            new StandardDialogParameters()
            {
                Text = string.Format(Language.Loadout_DeleteCollection_Confirmation_Message, collectionName),
            },
            buttonDefinitions:
            [
                DialogStandardButtons.Cancel,
                new DialogButtonDefinition(Language.Loadout_DeleteCollection_Confirmation_Delete,
                    ButtonDefinitionId.Accept,
                    ButtonAction.Accept,
                    ButtonStyling.Destructive
                )
            ]
        );

        var result = await windowManager.ShowDialog(dialog, DialogWindowType.Modal);
        return result.ButtonId == ButtonDefinitionId.Accept;
    }
}
