using System.Collections.Immutable;

namespace NexusMods.Abstractions.Games;

public sealed record InspectionState(long Generation, bool Reading, GameInspection? Result, string? Message,
    ImmutableArray<InspectionChange> History);
