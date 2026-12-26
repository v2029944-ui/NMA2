using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Extensions;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.HttpDownloader;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Features.Updates;

public sealed record ModRelease(
    LibraryItemId Id, string FileName, long Bytes, DateTimeOffset Added, ModDetails Info,
    IReadOnlyList<ModUse> Uses, bool Collection, EntityId? PageId, EntityId? MetadataId, ModDetails? Linked = null, GameId? Scope = null)
{
    public ulong Key => Id.Value.Value;
    internal bool IsReadOnly { get; init; }
    public bool Pinned { get; init; }
    public ulong? ManualMetadata { get; init; }
    public uint? ManualFileNumber { get; init; }

    public GameId? TargetGame { get; init; }
    public bool ImportedForGame { get; init; }
    public bool Available { get; init; } = true;
    // A withdrawn archive can remain installed or be used to undo a previous update.
    // It must never be proposed as a new target or justify deleting a working copy.
    public bool Withdrawn { get; init; }

    public bool IsUpgradeOf(ModRelease old)
    {
        ArgumentNullException.ThrowIfNull(old);
        if (IsReadOnly || old.IsReadOnly || !Available || Withdrawn || !old.Available) return false;
        if (TargetGame.HasValue && old.TargetGame.HasValue && TargetGame != old.TargetGame) return false;
        // A game-specific import does not make an unassigned, unused archive obsolete.
        // A game inferred only from installed profiles can disappear after an update.
        if (ImportedForGame && !old.TargetGame.HasValue && old.Uses.Count == 0 &&
            (!PageId.HasValue || PageId != old.PageId)) return false;
        if (TargetGame.HasValue && old.Editable.Any(use => use.Game != TargetGame.Value)) return false;
        return Info.NewerThan(old.Info) ||
            (PageId.HasValue && PageId == old.PageId && (Linked ?? Info).NewerThan(old.Linked ?? old.Info));
    }
    public bool Unused => Uses.Count == 0 && !Collection;
    public bool IsInstalled(LoadoutId? profile) => Uses.Any(x => x.Profile == profile);
    public bool IsLocked(LoadoutId? profile) => IsInstalled(profile) && !Editable.Any(x => x.Profile == profile);
    public IEnumerable<ModUse> Editable => IsReadOnly ? [] : Uses.Where(x => !x.Locked && (!Scope.HasValue || Scope.Value == x.Game));
    public bool CanReleaseAfterUpdate => !IsReadOnly && !Collection && Editable.Count() == Uses.Count;

    public string Usage => string.Join(Environment.NewLine, Uses.Select(x =>
        $"{(x.Kind == LoadoutKind.Checkpoint ? UiText.VSnapshot : UiText.VProfile)} · {x.Name}")
        .Concat(Collection ? [UiText.VCollection] : []).Distinct(StringComparer.Ordinal));
}
