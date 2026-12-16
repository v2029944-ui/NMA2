using NexusMods.MnemonicDB.Abstractions;

namespace NexusMods.Sdk.Library;

/// <summary>Read a closed original Nexus Mods App database. Connecting never deploys a loadout.</summary>
public interface INmaImportService
{
    string DefaultFolder { get; }
    Task<NmaPreview> PreviewAsync(NmaSource source, IProgress<NmaProgress>? progress, CancellationToken token);
    Task<NmaResult> ConnectAsync(NmaPreview preview, NmaSelection selection, IProgress<NmaProgress>? progress, CancellationToken token);
}

public sealed record NmaSource(string Folder, string[] Archives);
public enum NmaStage { Database, Archives, Profiles, Verify, Commit }
public readonly record struct NmaProgress(NmaStage Stage, int Completed = 0, int Total = 0);
public enum NmaFailure { InvalidSource, InUse, SameLocation, Incompatible, Changed, InvalidSelection, Damaged, Busy }
public sealed class NmaImportException(NmaFailure reason, Exception? inner = null) : Exception(reason.ToString(), inner)
{
    public NmaFailure Reason { get; } = reason;
}

public enum NmaStatus { Ready, Existing, Repair, Missing, GameRequired, Incompatible }
public sealed record NmaMod(EntityId Id, string Name, string FileName, string Version, string Game,
    ulong Bytes, int Files, NmaStatus Status, string[] SamplePaths)
{
    public bool Selectable => Status is NmaStatus.Ready or NmaStatus.Repair;
    /// <summary>Local Nexus thumbnail and optional embedded artwork. Neither retains a database handle.</summary>
    public Func<CancellationToken, Task<byte[]>>? ReadThumbnail { get; init; }
    public Func<CancellationToken, Task<byte[]>>? ReadArchiveCover { get; init; }
    public string DisplayFileName { get; init; } = FileName;
}

public sealed record NmaProfile(EntityId Id, string Name, string Destination, string Game, NmaStatus Status,
    EntityId[] Mods, IReadOnlySet<EntityId> DisabledMods, int Rules, bool HasCollections)
{
    public int Disabled => DisabledMods.Count;
    public bool Selectable => Status == NmaStatus.Ready;
}

public sealed record NmaSelection(EntityId[] Mods, EntityId[] Profiles);
public sealed record NmaReview(NmaMod[] Mods, NmaProfile[] Profiles, int Reused, int Required);
public sealed record NmaResult(int Added, int Repaired, int Reused, string[] Profiles, int LinkedFiles);

public sealed record NmaPreview(NmaSource Source, string Snapshot, NmaMod[] Mods, NmaProfile[] Profiles,
    int Archives, int Unreadable)
{
    /// <summary>One source of truth for the review screen and the transaction. A profile
    /// always includes all of its dependencies, including already present library entries.</summary>
    public NmaReview Review(NmaSelection selection)
    {
        var selected = selection.Mods.ToHashSet();
        var chosenProfiles = selection.Profiles.ToHashSet();
        var profiles = Profiles.Where(p => chosenProfiles.Contains(p.Id) && p.Selectable).ToArray();
        var all = selected.Concat(profiles.SelectMany(p => p.Mods)).ToHashSet();
        var mods = Mods.Where(m => all.Contains(m.Id)).ToArray();
        if (profiles.Length != chosenProfiles.Count || mods.Length != all.Count ||
            mods.Any(m => !m.Selectable && (m.Status != NmaStatus.Existing || selected.Contains(m.Id))))
            throw new NmaImportException(NmaFailure.InvalidSelection);
        return new NmaReview(mods, profiles, mods.Count(m => m.Status == NmaStatus.Existing), all.Count - selected.Count);
    }
}
