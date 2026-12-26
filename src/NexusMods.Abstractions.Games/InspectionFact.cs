namespace NexusMods.Abstractions.Games;

public sealed record InspectionFact(string Name, string Value)
{
    public override string ToString() => nameof(InspectionFact);
}
