using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;

namespace NexusMods.App.UI.Workbench;

public sealed record UpdateResult(ModRelease First, int Targets, int Profiles, int Installations,
    int Removed, bool CleanupFailed, int Reserved = 0);
