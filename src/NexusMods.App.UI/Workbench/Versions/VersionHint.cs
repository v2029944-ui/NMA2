using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Workbench;

public sealed record VersionHint(EntityId File, string Current, string Target, bool Update)
{
    public string Label => Update ? UiText.VUpdate : UiText.VRemove;
}
