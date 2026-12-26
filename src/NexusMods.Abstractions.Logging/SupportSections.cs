namespace NexusMods.Abstractions.Logging;

public sealed record SupportSections(bool Drivers = true, bool Profiles = true, bool Error = true,
    bool Build = true, bool Events = true)
{
    public bool ArchiveCheck { get; init; }
}
