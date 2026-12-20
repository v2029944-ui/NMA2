using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>One local observation. A scan never certifies a file for future deployments.</summary>
public sealed class GameIndexPreview
{
    internal sealed record Source(LoadoutId Profile, IDb Basis, IDb Hashes, string Folder, string StoreId, GameStore Store,
        VanityVersion RecordedVersion, VanityVersion DetectedVersion, bool Active);

    internal Source Snapshot { get; }
    public GameStore Store => Snapshot.Store;
    public VanityVersion RecordedVersion => Snapshot.RecordedVersion;
    public VanityVersion DetectedVersion => Snapshot.DetectedVersion;
    public IReadOnlyList<LocatorId> RecordedIds { get; }
    public IReadOnlyList<LocatorId> DetectedIds { get; }
    public IReadOnlyList<GameIndexEntry> Files { get; }
    public GameIndexStatus Status { get; }

    internal GameIndexPreview(Source source, LocatorId[] recordedIds, LocatorId[] detectedIds, GameIndexEntry[] files)
    {
        Snapshot = source;
        RecordedIds = Array.AsReadOnly(recordedIds);
        DetectedIds = Array.AsReadOnly(detectedIds);
        Files = Array.AsReadOnly(files);
        Status = source.Active ? GameIndexStatus.ActiveProfile :
            !files.Any(file => file.Expected.HasValue) ? GameIndexStatus.ManifestUnavailable :
            files.Any(file => file.Origin != GameIndexOrigin.Manifest) ? GameIndexStatus.UnverifiedFiles :
            GameIndexStatus.Ready;
    }

    internal void Verify(GameIndexPreview current)
    {
        if (!ReferenceEquals(Snapshot.Basis, current.Snapshot.Basis) ||
            !ReferenceEquals(Snapshot.Hashes, current.Snapshot.Hashes) || Snapshot != current.Snapshot ||
            !RecordedIds.SequenceEqual(current.RecordedIds) || !DetectedIds.SequenceEqual(current.DetectedIds) ||
            !Files.SequenceEqual(current.Files))
            throw new IOException(UiText.GameReviewIndexStale);
        if (current.Status != GameIndexStatus.Ready)
            throw new InvalidOperationException(UiText.GameReviewIndexBlocked);
    }
}
