using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

/// <summary>Inputs for a compatibility comparison, never an authorization or an enrollment mechanism.</summary>
public sealed record ReCompatibilityRecord(
    string Id,
    int Revision,
    DateOnly TestedOn,
    ReCapabilityKind Kind,
    ReBuildReference Build,
    ImmutableArray<ReFileFingerprint> Loaders,
    RePakMode? PakMode = null,
    bool Revoked = false);
