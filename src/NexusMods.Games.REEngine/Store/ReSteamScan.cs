using System.Collections.Immutable;

namespace NexusMods.Games.REEngine;

/// <summary>Read-only store observations. No user properties or paths from malformed records escape the reader.</summary>
public sealed record ReSteamScan(ImmutableArray<ReSteamCandidate> Candidates, ImmutableArray<ReEvidenceStatus> Problems);
