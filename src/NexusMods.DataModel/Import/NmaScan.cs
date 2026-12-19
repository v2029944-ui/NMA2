using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Archives.Nx.Headers.Managed;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Resources;

namespace NexusMods.DataModel.Import;

/// <summary>All source models are confined to one scan. Only value records escape to the UI.</summary>
internal sealed partial class NmaScan
{
    private sealed record Part(NmaArchive Archive, FileEntry Entry);
    private sealed record ModTree(EntityId[] Entities, Hash[] Leaves, EntityId? Existing, GameId? Game);
    private static readonly Hash EmptyFile = Array.Empty<byte>().xxHash3();
    private readonly Dictionary<Hash, Part> _parts = [];
    private readonly Dictionary<EntityId, ModTree> _trees = [];
    private readonly Dictionary<EntityId, Func<CancellationToken, Task<byte[]>>> _thumbnails = [];
    private int _thumbnailBudget = 16 * 1024 * 1024;
    private readonly IDb _source;
    private readonly IDb _target;
    private readonly IConnection _connection;
    private readonly NxFileStore _store;
    private readonly IFileSystem _fs;
    private readonly IServiceProvider _services;
    private readonly NmaSource _location;
    private readonly string _identity;
    private readonly IGameData[] _games;
    private readonly CancellationToken _token;
    private readonly IProgress<NmaProgress>? _progress;
    public NmaPreview Preview { get; }

    public NmaScan(IServiceProvider services, NmaSourceDatabase database, IConnection connection,
        NxFileStore store, IProgress<NmaProgress>? progress, CancellationToken token)
    {
        _source = database.Db;
        _identity = database.Identity;
        _target = connection.Db;
        _connection = connection;
        _store = store;
        _fs = services.GetRequiredService<IFileSystem>();
        _services = services;
        _location = database.Location;
        _games = services.GetServices<IGameData>().ToArray();
        _token = token;
        _progress = progress;

        var fingerprint = new StringBuilder().Append(_identity).Append('|').Append(_source.BasisTxId);
        var (count, unreadable) = IndexArchives(database.Location.Archives, fingerprint);
        token.ThrowIfCancellationRequested();
        _progress?.Report(new NmaProgress(NmaStage.Profiles));
        var roots = LibraryFile.All(_source).Where(f => f.AsLibraryItem().IsValid() &&
            !LibraryArchiveFileEntry.Load(_source, f.Id).IsValid());
        var mods = new Dictionary<EntityId, NmaMod>();
        foreach (var root in roots)
        {
            token.ThrowIfCancellationRequested();
            if (IsCollectionDescriptor(root)) continue;
            var mod = InspectMod(root);
            mods.Add(mod.Id, mod);
            fingerprint.Append('|').Append(mod.Id).Append(mod.Status).Append(_trees[mod.Id].Existing);
        }

        var profiles = InspectProfiles(services.GetRequiredService<IGameRegistry>(), mods, database.SupportsProfileRules);
        foreach (var p in profiles)
            fingerprint.Append('|').Append(p.Id).Append(p.Status).Append(p.Destination).Append(_profiles[p.Id].Template.Id);

        var snapshot = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint.ToString())));
        Preview = new NmaPreview(database.Location, snapshot,
            mods.Values.OrderBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(m => m.Version).ToArray(),
            profiles, count, unreadable);
    }

    private (int Count, int Unreadable) IndexArchives(string[] folders, StringBuilder fingerprint)
    {
        var files = folders.SelectMany(folder => _fs.FromUnsanitizedFullPath(folder).EnumerateFiles("*.nx", false))
            .Select(path => Path.GetFullPath(path.GetFullPath())).Order(StringComparer.Ordinal).ToArray();
        var unreadable = 0;
        _progress?.Report(new NmaProgress(NmaStage.Archives, 0, files.Length));
        for (var i = 0; i < files.Length; i++)
        {
            _token.ThrowIfCancellationRequested();
            try
            {
                var archive = NmaArchive.Inspect(files[i]);
                fingerprint.Append('|').Append(archive.FileName).Append('|').Append(archive.Length).Append('|').Append(archive.Modified);
                foreach (var entry in archive.Read(_fs))
                    _parts.TryAdd(Hash.From(entry.Hash), new Part(archive, entry));
            }
            catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
            {
                unreadable++;
                fingerprint.Append("|unreadable");
            }
            if (i % 32 == 0 || i + 1 == files.Length)
                _progress?.Report(new NmaProgress(NmaStage.Archives, i + 1, files.Length));
        }
        return (files.Length - unreadable, unreadable);
    }

    [GeneratedRegex(@"(?:^|[ _.-])v?(\d+(?:[._]\d+){1,4})(?=$|[ _.-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionInName();

    private static bool TemporaryName(string name) =>
        name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) &&
        Guid.TryParse(Path.GetFileNameWithoutExtension(name), out _);

    private bool IsCollectionDescriptor(LibraryFile.ReadOnly root)
    {
        // NMA also downloads regular mods under GUID.tmp names. Preserve real
        // downloads, local archives and anything referenced as a profile mod.
        var collection = root.TryGetAsNexusModsCollectionLibraryFile(out _);
        if (!collection && !TemporaryName(root.FileName.ToString())) return false;
        if (NexusModsLibraryItem.Load(_source, root.Id).IsValid() ||
            LibraryLinkedLoadoutItem.FindByLibraryItem(_source, root.Id).Any()) return false;
        if (collection) return true;
        if (!root.TryGetAsLibraryArchive(out var archive)) return false;
        var entries = archive.Children.Take(2).ToArray();
        return entries.Length == 1 &&
               entries[0].Path.ToString().Equals("collection.json", StringComparison.OrdinalIgnoreCase);
    }

    private NmaMod InspectMod(LibraryFile.ReadOnly root)
    {
        var nexus = NexusModsLibraryItem.Load(_source, root.Id);
        var isNexus = nexus.IsValid();
        var game = isNexus
            ? _games.FirstOrDefault(g => g.NexusModsGameId == nexus.FileMetadata.Uid.GameId)
            : SingleGame(root.Id);
        var name = isNexus ? nexus.ModPageMetadata.Name : root.AsLibraryItem().Name;
        var label = root.FileName.ToString();
        var version = isNexus ? nexus.FileMetadata.Version :
            VersionInName().Match(Path.GetFileNameWithoutExtension(label)).Groups[1].Value.Replace('_', '.');

        EntityId? duplicate = null;
        foreach (var candidate in LibraryFile.FindByHash(_target, root.Hash))
        {
            if (candidate.Size != root.Size || !candidate.AsLibraryItem().IsValid() ||
                LibraryArchiveFileEntry.Load(_target, candidate.Id).IsValid()) continue;
            var remote = NexusModsLibraryItem.Load(_target, candidate.Id);
            if (isNexus != remote.IsValid() || isNexus && nexus.FileMetadata.Uid != remote.FileMetadata.Uid) continue;
            var local = LocalFile.Load(_target, candidate.Id);
            if (!isNexus && (!local.IsValid() || local.TargetGame.HasValue && game != null && local.TargetGame.Value != game.GameId)) continue;
            duplicate = candidate.Id;
            break;
        }

        var stack = new Stack<LibraryFile.ReadOnly>();
        var entities = new HashSet<EntityId>();
        var samples = new List<string>();
        var leaves = new HashSet<Hash>();
        var status = duplicate is null ? NmaStatus.Ready : NmaStatus.Existing;
        var files = 0;
        Part? cover = null;
        var bestRank = 100;
        stack.Push(root);
        while (stack.TryPop(out var file))
        {
            _token.ThrowIfCancellationRequested();
            if (!entities.Add(file.Id) || !SafePath(file.FileName.ToString()))
            {
                status = NmaStatus.Incompatible;
                break;
            }
            if (file.TryGetAsLibraryArchive(out var archive))
            {
                foreach (var child in archive.Children)
                {
                    var path = child.Path.ToString();
                    if (!SafePath(path)) status = NmaStatus.Incompatible;
                    if (samples.Count < 6) samples.Add(path);
                    var part = child.AsLibraryFile();
                    if (bestRank != 0 && part.Size.Value is > 0 and <= 8388608 &&
                        ArchiveImage.Rank(path) is var rank && rank < bestRank &&
                        _parts.TryGetValue(part.Hash, out var image) && image.Entry.DecompressedSize == part.Size.Value)
                    {
                        cover = image;
                        bestRank = rank;
                    }
                    stack.Push(part);
                }
                continue;
            }
            files++;
            if (file.Hash == EmptyFile && file.Size.Value == 0) continue;
            leaves.Add(file.Hash);
            if (_store.Exists(file.Hash)) continue;
            if (!Available(file.Hash, file.Size.Value)) status = NmaStatus.Missing;
            else if (status == NmaStatus.Existing) status = NmaStatus.Repair;
        }
        if (files == 0) status = NmaStatus.Incompatible;
        _trees.Add(root.Id, new ModTree(entities.ToArray(), leaves.ToArray(), duplicate, game?.GameId));
        return new NmaMod(root.Id, name, label, version, game?.DisplayName ?? (isNexus ? nexus.ModPageMetadata.GameDomain.ToString() : ""),
            root.Size.Value, files, status, samples.ToArray())
        {
            DisplayFileName = isNexus && TemporaryName(label) ? nexus.FileMetadata.Name : label,
            ReadThumbnail = isNexus && NexusModsModPageMetadata.ThumbnailResource.TryGetValue(nexus.ModPageMetadata, out var resource)
                ? Thumbnail(resource) : null,
            ReadArchiveCover = cover != null ? ArchiveCover(cover, _fs) : null,
        };
    }

    // Versions of one Nexus page share the same small encoded thumbnail. Keep a
    // bounded preview in memory so selecting rows doesn't repeatedly reopen RocksDB.
    private Func<CancellationToken, Task<byte[]>>? Thumbnail(EntityId id)
    {
        if (_thumbnails.TryGetValue(id, out var read)) return read;
        if (_thumbnailBudget <= 0) return CachedCover(_services, _location, _identity, id);
        var resource = PersistedDbResource.Load(_source, id);
        if (!resource.IsValid()) return null;
        var data = resource.Data;
        if (data.Length is 0 or > 8388608) return null;
        if (data.Length > _thumbnailBudget) return CachedCover(_services, _location, _identity, id);
        _thumbnailBudget -= data.Length;
        var bytes = data.ToArray();
        return _thumbnails[id] = token => token.IsCancellationRequested
            ? Task.FromCanceled<byte[]>(token) : Task.FromResult(bytes);
    }

    // Static factories keep the source DB and archive index out of the preview's lifetime.
    private static Func<CancellationToken, Task<byte[]>> ArchiveCover(Part part, IFileSystem fs) => async token =>
    {
        token.ThrowIfCancellationRequested();
        if (NmaArchive.Inspect(part.Archive.FileName) != part.Archive) return [];
        await using var stream = NxFileStore.OpenEntry(fs.FromUnsanitizedFullPath(part.Archive.FileName), part.Entry, capacity: 1);
        var bytes = new byte[checked((int)part.Entry.DecompressedSize)];
        await stream.ReadExactlyAsync(bytes, token).ConfigureAwait(false);
        return bytes.xxHash3() == Hash.From(part.Entry.Hash) ? bytes : [];
    };

    private static Func<CancellationToken, Task<byte[]>> CachedCover(IServiceProvider services, NmaSource source,
        string identity, EntityId id) => token =>
    {
        token.ThrowIfCancellationRequested();
        using var database = new NmaSourceDatabase(services, source);
        if (database.Identity != identity) return Task.FromResult(Array.Empty<byte>());
        var image = PersistedDbResource.Load(database.Db, id);
        return Task.FromResult(image.IsValid() && image.Data.Length is > 0 and <= 8388608
            ? image.Data.ToArray() : Array.Empty<byte>());
    };

    private IGameData? SingleGame(EntityId libraryItem)
    {
        var games = LibraryLinkedLoadoutItem.FindByLibraryItem(_source, libraryItem)
            .Select(x => x.AsLoadoutItem().Loadout).Where(p => p.IsVisible())
            .Select(p => p.Installation.GameId).Distinct().Take(2).ToArray();
        return games.Length == 1 ? _games.FirstOrDefault(g => g.NexusModsGameId == games[0]) : null;
    }

    private bool Available(Hash hash, ulong size) =>
        _parts.TryGetValue(hash, out var part) && part.Entry.DecompressedSize == size;

    private static bool SafePath(string value) =>
        !string.IsNullOrWhiteSpace(value) && value.IndexOfAny([':', '\0']) < 0 &&
        value.Split('/', '\\').All(p => p.Length > 0 && p.TrimEnd() is not (".." or "." or ""));
}
