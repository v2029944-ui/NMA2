using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.App.UI.Workbench;

public sealed record BatchOptions(LoadoutId? Profile, bool Retain, bool RepeatChoices,
    IReadOnlyList<ModRelation> Rules, Guid? Resume = null);
