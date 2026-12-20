using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NexusMods.Archives.Nx.Headers.Managed;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Library;

namespace NexusMods.DataModel.Import;

/// <summary>External paths never become archive locations. Backup, compaction and garbage
/// collection own only the regular NMA2 store. Links describe just the selected content.</summary>
internal sealed partial class NmaArchiveLinks(IConnection connection, IFileSystem fs, ILogger logger)
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "A linked NMA archive is unavailable ({Reason})")]
    private static partial void LogMissing(ILogger logger, string reason);

    private const string Key = "nma/archives/1";
    private sealed record Link(NmaArchive Archive, ulong[] Files);
    // Old manifests predate SHA-256. New links share a single verification per archive
    // and loaded index. Looking up a library row must not hash gigabytes on the UI thread.
    private sealed class Target(NmaArchive archive, ulong[] files, Lazy<Dictionary<Hash, FileEntry>> entries)
    {
        private readonly Lock _gate = new();
        private bool? _verified;

        public NmaArchive Archive => archive;
        public ulong[] Files => files;
        public Lazy<Dictionary<Hash, FileEntry>> Entries => entries;

        public bool IsCurrent(IFileSystem fileSystem, bool readContent)
        {
            if (!archive.MatchesStamp()) return false;
            if (archive.Sha256 is null) return true;

            lock (_gate)
            {
                if (_verified.HasValue) return _verified.Value;
                if (!readContent) return true;
                using var file = fileSystem.FromUnsanitizedFullPath(archive.FileName)
                    .Open(FileMode.Open, FileAccess.Read, FileShare.Read);
                var digest = Convert.ToHexString(SHA256.HashData(file));
                _verified = string.Equals(digest, archive.Sha256, StringComparison.Ordinal);
                return _verified.Value;
            }
        }
    }

    // Delay reading both the manifest and NX headers until a local miss.
    private sealed record Index(List<Target> Archives, FrozenDictionary<Hash, Target> Files);
    private volatile Index? _active;
    private readonly Lock _sync = new();

    public void Invalidate()
    {
        lock (_sync) _active = null;
    }

    internal static IEnumerable<NmaArchive> DescribeExternal(IDb db)
        => db.AttributeCache.Has(UpdateDocument.Key.Id) ? Read(db).Select(item => item.Archive) : [];

    private static Link[] Read(IDb db)
    {
        var doc = UpdateDocument.FindByKey(db, Key).SingleOrDefault();
        return doc.Id == default(EntityId) ? [] : JsonSerializer.Deserialize<Link[]>(doc.Payload) ?? [];
    }

    private Index Current
    {
        get
        {
            if (_active is { } current) return current;
            lock (_sync) return _active ??= Load();
        }
    }

    private Index Load()
    {
        var map = new Dictionary<Hash, Target>();
        var archives = new List<Target>();
        foreach (var link in Read(connection.Db))
        {
            var archive = link.Archive;
            var target = new Target(archive, link.Files, new Lazy<Dictionary<Hash, FileEntry>>(() =>
            {
                var entries = new Dictionary<Hash, FileEntry>();
                foreach (var entry in archive.Read(fs)) entries[Hash.From(entry.Hash)] = entry;
                return entries;
            }));
            archives.Add(target);
            foreach (var file in link.Files) map[Hash.From(file)] = target;
        }
        return new Index(archives, map.ToFrozenDictionary());
    }

    public IEnumerable<Hash> Unavailable(CancellationToken token)
    {
        // One filesystem probe per linked NX archive, not per leaf or per catalog row.
        foreach (var link in Current.Archives)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (link.IsCurrent(fs, readContent: false)) continue;
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                if (logger.IsEnabled(LogLevel.Debug))
                {
                    var reason = error.GetType().Name;
                    LogMissing(logger, reason);
                }
            }
            foreach (var value in link.Files)
            {
                token.ThrowIfCancellationRequested();
                yield return Hash.From(value);
            }
        }
    }

    public bool TryGet(Hash hash, out AbsolutePath path, out FileEntry entry, bool readContent = true)
    {
        path = default;
        entry = default;
        if (!Current.Files.TryGetValue(hash, out var target)) return false;
        try
        {
            // The original app may have compacted or removed an archive since preview.
            // Offsets from an earlier header must never be used for a replacement file.
            if (!target.IsCurrent(fs, readContent) ||
                !target.Entries.Value.TryGetValue(hash, out entry)) return false;
            path = fs.FromUnsanitizedFullPath(target.Archive.FileName);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            logger.LogDebug(e, "Linked NMA content is unavailable");
            return false;
        }
    }

    internal static void Stage(ITransaction tx, IDb db, IReadOnlyDictionary<Hash, NmaArchive> additions)
    {
        if (additions.Count == 0) return;
        var merged = new Dictionary<ulong, NmaArchive>();
        foreach (var link in Read(db))
            foreach (var hash in link.Files)
                merged[hash] = link.Archive;
        foreach (var (hash, archive) in additions) merged[hash.Value] = archive;

        var json = JsonSerializer.Serialize(merged.GroupBy(pair => pair.Value, pair => pair.Key)
            .Select(g => new Link(g.Key, g.ToArray())));
        var existing = UpdateDocument.FindByKey(db, Key).SingleOrDefault();
        if (existing.Id == default(EntityId))
            _ = new UpdateDocument.New(tx) { Key = Key, Payload = json };
        else tx.Add(existing.Id, UpdateDocument.Payload, json);
    }
}
