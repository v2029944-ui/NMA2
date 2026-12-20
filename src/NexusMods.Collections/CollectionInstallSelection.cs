using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Collections.Json;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Networking.NexusWebApi;

namespace NexusMods.Collections;

/// <summary>Bind installation to the exact descriptor and choices that the profile accepted.</summary>
internal sealed class CollectionInstallSelection(InstallCollectionJob job, CancellationToken token) : ITxFunction
{
    public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);
    public void Apply(ITransaction tx, IDb basis) => Validate(basis);

    internal void Validate(IDb db)
    {
        token.ThrowIfCancellationRequested();
        var revision = job.RevisionMetadata.Rebase(db);
        var source = job.SourceCollection.Rebase(db);
        if (!revision.IsValid() || !revision.Collection.IsValid() || !source.IsValid() ||
            revision.CollectionId != job.RevisionMetadata.CollectionId ||
            revision.Collection.Slug != job.RevisionMetadata.Collection.Slug ||
            revision.Collection.GameId != job.RevisionMetadata.Collection.GameId ||
            revision.RevisionId != job.RevisionMetadata.RevisionId ||
            revision.RevisionNumber != job.RevisionMetadata.RevisionNumber ||
            source.CollectionSlug != revision.Collection.Slug || source.CollectionRevisionNumber != revision.RevisionNumber ||
            source.AsLibraryFile().Hash != job.SourceCollection.AsLibraryFile().Hash ||
            revision.Downloads.Count != job.RevisionMetadata.Downloads.Count)
            throw new InvalidDataException("The approved collection revision changed.");

        var manifest = job.NexusModsLibrary.GetCollectionJsonFile(source);
        var approved = job.NexusModsLibrary.GetCollectionJsonFile(job.SourceCollection);
        if (!manifest.IsValid() || manifest.Id != approved.Id || manifest.AsLibraryFile().Hash != approved.AsLibraryFile().Hash)
            throw new InvalidDataException("The approved collection manifest changed.");

        // A formerly optional mod becoming required changes the meaning of the selection
        // even if it was not selected. The requested rows may also be from an older snapshot.
        foreach (var expected in job.RevisionMetadata.Downloads.Concat(job.Items))
        {
            token.ThrowIfCancellationRequested();
            var current = expected.Rebase(db);
            if (!current.IsValid() || current.CollectionRevision.Id != revision.Id ||
                current.ArrayIndex != expected.ArrayIndex || current.IsOptional != expected.IsOptional ||
                !string.Equals(current.Name, expected.Name, StringComparison.Ordinal) ||
                !string.Equals(Instructions(current), Instructions(expected), StringComparison.Ordinal) ||
                !SameSource(expected, current))
                throw new InvalidDataException("The approved collection item changed.");
        }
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
