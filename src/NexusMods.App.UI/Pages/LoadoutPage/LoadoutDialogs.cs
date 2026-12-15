using NexusMods.Sdk.Localization;
using NexusMods.App.UI.Dialog;
using NexusMods.App.UI.Dialog.Enums;
using NexusMods.UI.Sdk.Dialog;
using NexusMods.UI.Sdk.Dialog.Enums;
using NexusMods.UI.Sdk.Icons;

namespace NexusMods.App.UI.Pages.LoadoutPage;

public static class LoadoutDialogs
{
    public static IDialog CreateCollection()
    {
        return DialogFactory.CreateStandardDialog(
            UiText.EnterCollectionName,
            new StandardDialogParameters()
            {
                Text = UiText.CollectionNameHelp,
                InputLabel = UiText.NameOfCollection,
                InputWatermark = "e.g. My Armour Mods",
            },
            [
                DialogStandardButtons.Cancel,
                new DialogButtonDefinition(
                    UiText.Create,
                    ButtonDefinitionId.Accept,
                    ButtonAction.Accept,
                    ButtonStyling.Primary
                ),
            ],
            DialogWindowSize.Small
        );
    }

    public static IDialog RenameCollection(string collectionName)
    {
        return DialogFactory.CreateStandardDialog(
            string.Format(UiText.RenameNamedCollection, collectionName),
            new StandardDialogParameters()
            {
                Text = string.Format(UiText.NewNameHelp, collectionName),
                InputLabel = UiText.NewName,
                InputWatermark = "e.g. My Armour Mods",
                InputText = collectionName,
            },
            [
                DialogStandardButtons.Cancel,
                new DialogButtonDefinition(
                    UiText.Rename,
                    ButtonDefinitionId.Accept,
                    ButtonAction.Accept,
                    ButtonStyling.Primary
                ),
            ],
            DialogWindowSize.Small
        );
    }

    

    public static IDialog ShareCollectionSuccess(string collectionName)
    {
        return DialogFactory.CreateStandardDialog(
            UiText.AddedDraft,
            new StandardDialogParameters()
            {
                Text = UiText.PublishHelp,
                Icon = IconValues.PictogramCelebrate,
            },
            [
                new DialogButtonDefinition(UiText.Close, ButtonDefinitionId.Close, ButtonAction.Reject),
                new DialogButtonDefinition(UiText.ViewPage, ButtonDefinitionId.Accept, ButtonAction.Accept,
                    ButtonStyling.Default, IconValues.OpenInNew
                ),
            ]
        );
    }

    public static IDialog UpdateCollection(string collectionName)
    {
        return DialogFactory.CreateStandardDialog(
            UiText.ShareCollection,
            new StandardDialogParameters()
            {
                Text = string.Format(UiText.DraftHelp, collectionName),
                Icon = IconValues.PictogramUpload,
            },
            [
                new DialogButtonDefinition(
                    UiText.Cancel,
                    ButtonDefinitionId.Cancel,
                    ButtonAction.Reject
                ),
                new DialogButtonDefinition(
                    UiText.SendCollection,
                    ButtonDefinitionId.Accept,
                    ButtonAction.Accept,
                    ButtonStyling.Primary
                ),
            ]
        );
    }

    public static IDialog UpdateCollectionSuccess(string collectionName)
    {
        return DialogFactory.CreateStandardDialog(
            UiText.UpdatedCollection,
            new StandardDialogParameters()
            {
                Text = string.Format(UiText.RevisionSent, collectionName),
                Icon = IconValues.PictogramCelebrate,
            },
            [
                new DialogButtonDefinition(UiText.Close, ButtonDefinitionId.Close, ButtonAction.Reject),
                new DialogButtonDefinition(UiText.ViewPage, ButtonDefinitionId.Accept, ButtonAction.Accept,
                    ButtonStyling.Default, IconValues.OpenInNew
                ),
            ]
        );
    }
}
