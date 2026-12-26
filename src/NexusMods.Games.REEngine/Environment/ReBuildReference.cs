using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

/// <summary>Optional store constraints supplement the executable and independent content evidence.</summary>
public sealed record ReBuildReference(
    string GameKey,
    string RulesVersion,
    uint SteamAppId,
    ReFileFingerprint Executable,
    ImmutableArray<ReFileFingerprint> RequiredFiles,
    uint? BuildId = null,
    ImmutableArray<ulong> DepotManifests = default);
