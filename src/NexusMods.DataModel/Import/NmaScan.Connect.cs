using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.DatomIterators;
using NexusMods.MnemonicDB.Abstractions.ElementComparers;
using NexusMods.MnemonicDB.Abstractions.Internals;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.MnemonicDB.Abstractions.ValueSerializers;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.DataModel.Import;

internal sealed partial class NmaScan
{
    private sealed class Guard(IDb original) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            if (original.BasisTxId != basis.BasisTxId)
                throw new NmaImportException(NmaFailure.Changed);
        }
    }

    private async Task<Dictionary<Hash, NmaArchive>> VerifyAsync(NmaReview review)
    {
        var hashes = review.Mods.SelectMany(mod => _trees[mod.Id].Leaves)
            .Concat(review.Profiles.SelectMany(p => _profiles[p.Id].Files)).Distinct()
            .Where(hash => !_store.Exists(hash)).ToArray();
        var additions = new Dictionary<Hash, NmaArchive>();
        _progress?.Report(new NmaProgress(NmaStage.Verify, 0, hashes.Length));
        if (hashes.Any(hash => !_parts.ContainsKey(hash))) throw new NmaImportException(NmaFailure.Changed);
        foreach (var group in hashes.Select(hash => _parts[hash]).GroupBy(p => p.Archive))
        {
            _token.ThrowIfCancellationRequested();
            if (!group.Key.MatchesStamp())
                throw new NmaImportException(NmaFailure.Changed);
            try
            {
                var verified = new List<Hash>(group.Count());
                var digest = await NxFileStore.VerifyArchiveAsync(_fs.FromUnsanitizedFullPath(group.Key.FileName), group.Select(p => p.Entry),
                    hash =>
                    {
                        verified.Add(hash);
                        var count = additions.Count + verified.Count;
                        if (count % 16 == 0 || count == hashes.Length)
                            _progress?.Report(new NmaProgress(NmaStage.Verify, count, hashes.Length));
                    }, _token).ConfigureAwait(false);
                var archive = group.Key with { Sha256 = digest };
                foreach (var hash in verified) additions.Add(hash, archive);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                throw new NmaImportException(NmaFailure.Damaged, ex);
            }
        }
        return additions;
    }

    internal async Task<NmaResult> ConnectAsync(NmaReview review)
    {
        var additions = await VerifyAsync(review);
        _token.ThrowIfCancellationRequested();
        using var tx = _connection.BeginTransaction();
        tx.Add(new Guard(_target));
        var remap = new Dictionary<EntityId, EntityId>();
        var library = new HashSet<EntityId>();
        var items = new HashSet<EntityId>();

        void Include(EntityId old, HashSet<EntityId> domain)
        {
            if (remap.ContainsKey(old)) return;
            remap.Add(old, tx.TempId());
            domain.Add(old);
        }

        foreach (var mod in review.Mods)
        {
            _token.ThrowIfCancellationRequested();
            var tree = _trees[mod.Id];
            if (tree.Existing is { } existing)
            {
                remap.Add(mod.Id, existing);
                continue;
            }
            foreach (var id in tree.Entities) Include(id, library);
            var nexus = NexusModsLibraryItem.Load(_source, mod.Id);
            if (nexus.IsValid())
            {
                var page = nexus.ModPageMetadata;
                var file = nexus.FileMetadata;
                if (!page.IsValid() || !file.IsValid() || file.ModPage.Id != page.Id)
                    throw new NmaImportException(NmaFailure.Incompatible);
                // The normal library filter requires a public download page. Never
                // carry the source URL, which could contain a temporary signature.
                tx.Add(remap[mod.Id], DownloadedFile.DownloadPageUri,
                    NexusModsUrlBuilder.GetFileDownloadUri(page.GameDomain, page.Uid.ModId, file.Uid.FileId, useNxmLink: false));
                var localPage = NexusModsModPageMetadata.FindByUid(_target, page.Uid).FirstOrDefault();
                if (localPage.Id != default(EntityId)) remap.TryAdd(page.Id, localPage.Id);
                else Include(page.Id, library);
                var localFile = NexusModsFileMetadata.FindByUid(_target, file.Uid).FirstOrDefault();
                if (localFile.Id != default(EntityId)) remap.TryAdd(file.Id, localFile.Id);
                else Include(file.Id, library);
            }
            else
            {
                // Do not retain absolute source download paths or signed URLs.
                tx.Add(remap[mod.Id], LocalFile.OriginalPath, mod.FileName);
                if (tree.Game is { } game) tx.Add(remap[mod.Id], LocalFile.TargetGame, game);
            }
        }

        var shortNames = Loadout.All(_target).Where(p => p.IsVisible()).ToLookup(p => p.InstallationId, p => p.ShortName);
        var assigned = new Dictionary<GameInstallMetadataId, List<string>>();
        foreach (var profile in review.Profiles)
        {
            _token.ThrowIfCancellationRequested();
            var tree = _profiles[profile.Id];
            var template = tree.Template;
            if (!assigned.TryGetValue(template.InstallationId, out var taken))
                assigned[template.InstallationId] = taken = shortNames[template.InstallationId].ToList();
            var shortName = LoadoutNameProvider.GetNewShortName(taken.ToArray());
            taken.Add(shortName);
            var draft = new Loadout.New(tx)
            {
                Name = profile.Destination,
                ShortName = shortName,
                InstallationId = template.InstallationId,
                GameVersion = template.GameVersion,
                LocatorIds = template.LocatorIds.ToList(),
                Revision = 0,
                LoadoutKind = LoadoutKind.Default,
            };
            remap.Add(profile.Id, draft.Id);
            _ = new UpdateDocument.New(tx, draft.Id) { Key = Origin(profile.Id), Payload = "{}" };
            foreach (var id in tree.Items) Include(id, items);
            foreach (var (order, collection) in tree.Owners)
                tx.Add(remap[order], SortOrder.OwnerCollection, remap[collection]);
        }

        CopyRows(tx, library, remap, IsLibraryAttribute);
        CopyRows(tx, items, remap, IsProfileAttribute);
        NmaArchiveLinks.Stage(tx, _target, additions);
        foreach (var archive in additions.Values.Distinct())
            if (!archive.MatchesStamp()) throw new NmaImportException(NmaFailure.Changed);
        _token.ThrowIfCancellationRequested();
        _progress?.Report(new NmaProgress(NmaStage.Commit));
        await tx.Commit();
        _store.RefreshLinks();
        return new NmaResult(review.Mods.Count(m => m.Status == NmaStatus.Ready),
            review.Mods.Count(m => m.Status == NmaStatus.Repair), review.Reused,
            review.Profiles.Select(p => p.Destination).ToArray(), additions.Count);
    }

    private static bool IsLibraryAttribute(string id) => id.Split('/')[0] is
        "NexusMods.Library.LibraryFile" or "NexusMods.Library.LibraryItem" or
        "NexusMods.Library.LibraryArchive" or "NexusMods.Library.LibraryArchiveFileEntry" or
        "NexusMods.NexusModsLibrary.NexusModsLibraryItem" or "NexusMods.NexusModsLibrary.NexusModsFileMetadata" ||
        id.StartsWith("NexusMods.NexusModsLibrary.NexusModsModPageMetadata/", StringComparison.Ordinal) &&
        !id.EndsWith("/ThumbnailResource", StringComparison.Ordinal);

    private static bool IsProfileAttribute(string id) => id != "NexusMods.Loadouts.SortOrder/ParentEntity" && id.Split('/')[0] is
        "NexusMods.Loadouts.LoadoutItem" or "NexusMods.Loadouts.LoadoutItemGroup" or
        "NexusMods.Loadouts.LoadoutFile" or "NexusMods.Loadouts.LoadoutItemWithTargetPath" or
        "NexusMods.Loadouts.LibraryLinkedLoadoutItem" or "NexusMods.Loadouts.CollectionGroup" or
        "NexusMods.Loadouts.LoadoutItemGroupPriority" or "NexusMods.Loadouts.SortOrder" or
        "NexusMods.Loadouts.SortableEntry" or "NexusMods.Loadouts.DeletedFile" or
        "NexusMods.Games.FOMOD.EmptyDirectory" or "NexusMods.Games.RedEngine.Cyberpunk2077.RedModInfoFile" or
        "NexusMods.Games.RedEngine.Cyberpunk2077.RedModSortableEntry" or "NexusMods.Games.RedEngine.Cyberpunk2077.RedModSortOrder" or
        "NexusMods.RedEngine.Cyberpunk2077.RedModLoadoutGroup" or "NexusMods.MountAndBlade2Bannerlord.ModLoadoutItem" or
        "NexusMods.MountAndBlade2Bannerlord.ModuleInfoLoadoutFile" or "NexusMods.StardewValley.SMAPILoadoutItem" or
        "NexusMods.StardewValley.SMAPIManifestLoadoutFile" or "NexusMods.StardewValley.SMAPIModDatabaseLoadoutFile" or
        "NexusMods.StardewValley.SMAPIModLoadoutItem";

    private void CopyRows(ITransaction tx, HashSet<EntityId> ids, Dictionary<EntityId, EntityId> remap, Func<string, bool> allow)
    {
        if (ids.Count == 0) return;
        // Numeric attribute IDs are scoped to a database, even with identical schemas.
        var from = _source.AttributeCache;
        var to = _target.AttributeCache;
        var attributes = new Dictionary<AttributeId, AttributeId>();
        var supported = to.AllAttributeIds.ToHashSet();
        foreach (var key in from.AllAttributeIds.Where(a => allow(a.ToString())))
        {
            if (!supported.Contains(key)) throw new NmaImportException(NmaFailure.Incompatible);
            var old = from.GetAttributeId(key);
            var dest = to.GetAttributeId(key);
            if (from.GetValueTag(old) != to.GetValueTag(dest) || from.IsCardinalityMany(old) != to.IsCardinalityMany(dest))
                throw new NmaImportException(NmaFailure.Incompatible);
            attributes.Add(old, dest);
        }

        EntityId Translate(EntityId source) => remap.TryGetValue(source, out var id) ? id :
            throw new NmaImportException(NmaFailure.Incompatible);
        var translate = Translate;
        Memory<byte> scratch = new byte[128];
        foreach (var oldId in ids)
        {
            _token.ThrowIfCancellationRequested();
            foreach (var d in _source.Get(oldId))
            {
                if (!attributes.TryGetValue(d.A, out var attribute)) continue;
                if (scratch.Length < d.ValueSpan.Length) scratch = new byte[d.ValueSpan.Length];
                var bytes = scratch[..d.ValueSpan.Length];
                d.ValueSpan.CopyTo(bytes.Span);
                d.Prefix.ValueTag.Remap(bytes.Span, translate);
                var prefix = new KeyPrefix(remap[oldId], attribute, TxId.Tmp, isRetract: false, d.Prefix.ValueTag);
                tx.Add(new Datom(prefix, bytes));
            }
        }
    }
}
