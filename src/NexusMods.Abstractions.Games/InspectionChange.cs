namespace NexusMods.Abstractions.Games;

public sealed record InspectionChange(DateTimeOffset Time, string Name, string Previous, string Current)
{
    public override string ToString() => nameof(InspectionChange);
}
