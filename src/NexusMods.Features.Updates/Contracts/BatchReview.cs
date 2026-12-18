using NexusMods.Abstractions.Loadouts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;
using NexusMods.Networking.ModUpdates;

namespace NexusMods.App.UI.Workbench;

internal sealed record BatchReview(ModChoice[] Choices, IReadOnlyList<string> Notes, IReadOnlyList<ModRelation> Rules);
