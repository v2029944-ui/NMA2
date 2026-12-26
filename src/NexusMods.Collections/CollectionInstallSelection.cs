using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Collections.Json;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Abstractions.Games;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Sdk.Library;

namespace NexusMods.Collections;

/// <summary>Bind installation to the exact descriptor and choices that the profile accepted.</summary>
internal sealed class CollectionInstallSelection(InstallCollectionJob job, CancellationToken token) : ITxFunction
{
    public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);
    public void Apply(ITransaction tx, IDb basis) => Validate(basis);

    internal void Validate(IDb db)
    {
        token.ThrowIfCancellationRequested();
        ValidateDescriptor(db, job.RevisionMetadata, job.SourceCollection, job.NexusModsLibrary);

        // A formerly optional mod becoming required changes the meaning of the selection
        // even if it was not selected. The requested rows may also be from an older snapshot.
        foreach (var expected in job.RevisionMetadata.Downloads.Concat(job.Items))
        {
            token.ThrowIfCancellationRequested();
            ValidateDownload(db, job.RevisionMetadata.Id, expected);
        }

        // Validate the whole selection before creating a parent or starting any child job.
        db.RequireAvailableArchive(LibraryItemId.From(job.SourceCollection.Id), readDescriptor: true);
        foreach (var item in job.Items)
        {
            token.ThrowIfCancellationRequested();
            if (CollectionDownloader.GetStatus(item.Rebase(db), db).IsInLibrary(out var source))
                db.RequireAvailableArchive(source.LibraryItemId);
        }
    }

    private static bool SameFile(LibraryFile.ReadOnly current, LibraryFile.ReadOnly approved) =>
        current.IsValid() && current.Id == approved.Id && current.Hash == approved.Hash && current.Size == approved.Size;

    private static void ValidateDescriptor(IDb db, CollectionRevisionMetadata.ReadOnly expected,
        NexusModsCollectionLibraryFile.ReadOnly descriptor, NexusModsLibrary library)
    {
        var revision = expected.Rebase(db);
        var source = descriptor.Rebase(db);
        if (!revision.IsValid() || !revision.Collection.IsValid() || !source.IsValid() ||
            revision.CollectionId != expected.CollectionId ||
            revision.Collection.Slug != expected.Collection.Slug ||
            revision.Collection.GameId != expected.Collection.GameId ||
            revision.RevisionId != expected.RevisionId ||
            revision.RevisionNumber != expected.RevisionNumber ||
            source.CollectionSlug != revision.Collection.Slug || source.CollectionRevisionNumber != revision.RevisionNumber ||
            !SameFile(source.AsLibraryFile(), descriptor.AsLibraryFile()) ||
            revision.Downloads.Count != expected.Downloads.Count)
            throw new InvalidDataException("The approved collection revision changed.");

        var manifest = library.GetCollectionJsonFile(source);
        var approved = library.GetCollectionJsonFile(descriptor);
        if (!manifest.IsValid() || !SameFile(manifest.AsLibraryFile(), approved.AsLibraryFile()))
            throw new InvalidDataException("The approved collection manifest changed.");
    }

    private static void ValidateDownload(IDb db, EntityId revisionId, CollectionDownload.ReadOnly expected)
    {
        var current = expected.Rebase(db);
        if (!current.IsValid() || current.CollectionRevision.Id != revisionId ||
            current.ArrayIndex != expected.ArrayIndex || current.IsOptional != expected.IsOptional ||
            !string.Equals(current.Name, expected.Name, StringComparison.Ordinal) ||
            !string.Equals(Instructions(current), Instructions(expected), StringComparison.Ordinal) ||
            !SameSource(expected, current))
            throw new InvalidDataException("The approved collection item changed.");
    }

    // The game's domain was resolved against the approved manifest before staging.
    // Recheck those exact UIDs and their archive binding without API calls inside a transaction.
    internal static void ValidatePatchSource(IDb db, InstallCollectionDownloadJob child,
        LibraryFile.ReadOnly archive, NexusModsLibrary library)
    {
        var parent = NexusCollectionLoadoutGroup.Load(db, child.Group.Id);
        var revision = child.Item.CollectionRevision;
        var file = archive.Rebase(db);
        if (!parent.IsValid() || parent.Revision.Id != revision.Id || parent.CollectionId != revision.CollectionId ||
            parent.LibraryFile.Id != child.SourceCollection.Id || !SameFile(file, archive))
            throw new InvalidDataException("The source of the pending patch changed.");

        ValidateDescriptor(db, revision, child.SourceCollection, library);
        ValidateDownload(db, revision.Id, child.Item);
        if (child.Item.TryGetAsCollectionDownloadExternal(out var external) &&
            LibraryFile.Md5.TryGetValue(file, out var md5) && md5 == external.Md5) return;
        if (child.Item.TryGetAsCollectionDownloadNexusMods(out var nexus))
        {
            var local = NexusModsLibraryItem.Load(db, file.Id);
            if (local.IsValid() && local.FileMetadataId == nexus.FileMetadataId &&
                local.ModPageMetadataId == nexus.FileMetadata.ModPageId &&
                local.ModPageMetadataId == local.FileMetadata.ModPageId) return;
        }

        throw new InvalidDataException("The pending patch no longer refers to the approved download.");
    }

    // Indexing omits whitespace-only instructions. Preserve meaningful text verbatim.
    private static string NormalizeInstructions(string? text) => string.IsNullOrWhiteSpace(text) ? "" : text;

    private static string Instructions(CollectionDownload.ReadOnly item) =>
        CollectionDownload.Instructions.TryGetValue(item, out var text) ? NormalizeInstructions(text) : "";

    // Independent subtype markers can coexist in a damaged or partially updated database.
    // Reject even an incomplete second source before any dispatch on the first matching type.
    private static bool HasSingleSource(CollectionDownload.ReadOnly item)
    {
        var bundle = item.Contains(CollectionDownloadBundled.BundledPath);
        var external = item.Contains(CollectionDownloadExternal.Md5) || item.Contains(CollectionDownloadExternal.Size) ||
            item.Contains(CollectionDownloadExternal.Uri) || item.Contains(CollectionDownloadExternal.ManualOnly);
        var nexus = item.Contains(CollectionDownloadNexusMods.ModUid) || item.Contains(CollectionDownloadNexusMods.FileUid) ||
            item.Contains(CollectionDownloadNexusMods.FileMetadata);
        return (bundle ? 1 : 0) + (external ? 1 : 0) + (nexus ? 1 : 0) == 1;
    }

    private static bool SameSource(CollectionDownload.ReadOnly expected, CollectionDownload.ReadOnly current)
    {
        if (!HasSingleSource(expected) || !HasSingleSource(current)) return false;
        if (expected.TryGetAsCollectionDownloadBundled(out var oldBundle))
            return current.TryGetAsCollectionDownloadBundled(out var bundle) && oldBundle.BundledPath == bundle.BundledPath;
        if (expected.TryGetAsCollectionDownloadExternal(out var oldExternal))
            return current.TryGetAsCollectionDownloadExternal(out var external) &&
                external.Md5 == oldExternal.Md5 && external.Size == oldExternal.Size &&
                string.Equals(external.Uri.OriginalString, oldExternal.Uri.OriginalString, StringComparison.Ordinal);
        return expected.TryGetAsCollectionDownloadNexusMods(out var oldNexus) &&
            current.TryGetAsCollectionDownloadNexusMods(out var nexus) &&
            nexus.ModUid == oldNexus.ModUid && nexus.FileUid == oldNexus.FileUid &&
            nexus.FileMetadataId == oldNexus.FileMetadataId && MatchesMetadata(nexus);
    }

    private static bool MatchesMetadata(CollectionDownloadNexusMods.ReadOnly item)
    {
        var file = item.FileMetadata;
        return file.IsValid() && file.Uid == item.FileUid && file.ModPage.IsValid() && file.ModPage.Uid == item.ModUid;
    }

    internal static Mod RequireMod(CollectionDownload.ReadOnly item, CollectionRoot root, IGameDomainToGameIdMappingCache domains)
    {
        if ((uint)item.ArrayIndex >= (uint)root.Mods.Length)
            throw new InvalidDataException("The requested item index is outside the collection manifest.");

        var mod = root.Mods[item.ArrayIndex];
        if (mod?.Source == null || mod.Optional != item.IsOptional ||
            !string.Equals(mod.Name, item.Name, StringComparison.Ordinal) ||
            !string.Equals(NormalizeInstructions(mod.Instructions), Instructions(item), StringComparison.Ordinal) ||
            !HasSingleSource(item) || !MatchesSource(mod, item, domains))
            throw new InvalidDataException("The requested item no longer matches its declaration.");
        return mod;
    }

    private static bool MatchesSource(Mod mod, CollectionDownload.ReadOnly item, IGameDomainToGameIdMappingCache domains)
    {
        var source = mod.Source;
        return source.Type switch
        {
            ModSourceType.Bundle => item.TryGetAsCollectionDownloadBundled(out var bundled) && bundled.BundledPath == source.FileExpression,
            ModSourceType.Browse or ModSourceType.Direct => item.TryGetAsCollectionDownloadExternal(out var external) &&
                external.Md5 == source.Md5 && external.Size == source.FileSize && external.Uri == source.Url,
            // A mod can come from a different game than the collection. Resolve its own domain
            // outside the commit callback, where only local immutable identities are compared.
            ModSourceType.NexusMods => item.TryGetAsCollectionDownloadNexusMods(out var nexus) &&
                nexus.ModUid.ModId == source.ModId && nexus.FileUid.FileId == source.FileId &&
                nexus.ModUid.GameId == nexus.FileUid.GameId && nexus.FileUid.GameId.Value != 0 &&
                MatchesMetadata(nexus) && !string.IsNullOrWhiteSpace(mod.DomainName.Value) &&
                nexus.FileUid.GameId == domains.GetId(mod.DomainName),
            _ => false,
        };
    }
}
