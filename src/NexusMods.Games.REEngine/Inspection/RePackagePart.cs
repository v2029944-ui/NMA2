namespace NexusMods.Games.REEngine;

/// <summary>Mutable only during one inspection. The emitted plan does not retain arbitrary content readers.</summary>
internal sealed class RePackagePart(RePackageEntry source)
{
    internal RePackageEntry Source { get; } = source;
    internal RePackageEntry Entry { get; } = source.DescriptionBytes is null && source.ReadCoverAsync is null
        ? source
        : source with { DescriptionBytes = null, ReadCoverAsync = null };

    internal bool IsDirectory => Source.Kind == ReEntryKind.Directory;
    internal string? Name { get; } = RePackageNames.Relative(source.Name, source.Kind == ReEntryKind.Directory);
    internal byte[]? Description { get; set; }
    internal string? Relative { get; set; }
    internal string? Destination { get; set; }
    internal RePackageRole Role { get; set; } = source.Kind == ReEntryKind.Directory ? RePackageRole.Directory : RePackageRole.Unknown;
}
