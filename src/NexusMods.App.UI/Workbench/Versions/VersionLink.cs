using Avalonia.Controls;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Windows;
using NexusMods.MnemonicDB.Abstractions;

namespace NexusMods.App.UI.Workbench;

/// <summary>Open the same release in the version view from either grid.</summary>
public sealed class VersionLink : Button
{
    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnClick()
    {
        base.OnClick();
        if (TopLevel.GetTopLevel(this) is MainWindow owner && DataContext is CompositeItemModel<EntityId> item)
        {
            var offer = item.GetOptional<VersionHintComponent>(VersionHintComponent.Key);
            var hint = offer.HasValue ? offer.Value.Value.Value : null;
            owner.OpenVersionsFor(hint?.File ?? item.Key, hint);
        }
    }
}
