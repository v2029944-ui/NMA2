namespace NexusMods.Games.REEngine;

/// <summary>
/// An original entry identified by its zero-based ordinal within one archive.
/// Size is in uncompressed bytes. Directories and failed reads may have no SHA-256.
/// </summary>
public sealed record RePackageEntry(int Ordinal, string Name, ReEntryKind Kind, long Size, string? Sha256)
{
    public ReEntryTraits Flags { get; init; }

    public long? PackedSize { get; init; }

    /// <summary>Bounded, original metadata bytes owned by the provider for the lifetime of this snapshot.</summary>
    public ReadOnlyMemory<byte>? DescriptionBytes { get; init; }

    /// <summary>Read only this verified entry on demand. The provider must reject a stale source.</summary>
    public Func<CancellationToken, ValueTask<ReadOnlyMemory<byte>>>? ReadCoverAsync { get; init; }
}
