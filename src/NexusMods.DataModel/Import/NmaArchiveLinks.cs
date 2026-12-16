using System.Collections.Frozen;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NexusMods.Archives.Nx.FileProviders;
using NexusMods.Archives.Nx.Headers;
using NexusMods.Archives.Nx.Headers.Managed;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Library;

namespace NexusMods.DataModel.Import;

internal sealed record NmaArchive(string FileName, long Length, long Modified)
{
    public static NmaArchive Inspect(string path)
    {
        var info = new System.IO.FileInfo(path);
        if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.Length < 4096)
            throw new InvalidDataException("Missing or invalid NX file");
        return new NmaArchive(path, info.Length, info.LastWriteTimeUtc.Ticks);
    }

    public FileEntry[] Read()
    {
        using var stream = File.OpenRead(FileName);
        Span<byte> signature = stackalloc byte[4];
        stream.ReadExactly(signature);
        if (!signature.SequenceEqual("NXUS"u8)) throw new InvalidDataException("Invalid NX signature");
        stream.Position = 0;
        return HeaderParser.ParseHeader(new FromStreamProvider(stream)).Entries;
    }
}

/// <summary>External paths never become archive locations. Backup, compaction and garbage
/// collection own only the regular NMA2 store. Links describe just the selected content.</summary>
internal sealed class NmaArchiveLinks(IConnection connection, IFileSystem fs, ILogger logger)
{
    private const string Key = "nma/archives/1";
    private sealed record Link(NmaArchive Archive, ulong[] Files);
    private sealed record Target(NmaArchive Archive, Lazy<Dictionary<Hash, FileEntry>> Entries);

    // Delay reading both the manifest and NX headers until a local miss.
    private volatile FrozenDictionary<Hash, Target>? _active;
    private readonly Lock _sync = new();

    public void Invalidate()
    {
        lock (_sync) _active = null;
    }

    private static Link[] Read(IDb db)
    {
        var doc = UpdateDocument.FindByKey(db, Key).SingleOrDefault();
        return doc.Id == default(EntityId) ? [] : JsonSerializer.Deserialize<Link[]>(doc.Payload) ?? [];
    }

    private FrozenDictionary<Hash, Target> Load()
    {
        var map = new Dictionary<Hash, Target>();
        foreach (var link in Read(connection.Db))
        {
            var archive = link.Archive;
            var target = new Target(archive, new Lazy<Dictionary<Hash, FileEntry>>(() =>
            {
                var entries = new Dictionary<Hash, FileEntry>();
                foreach (var entry in archive.Read()) entries[Hash.From(entry.Hash)] = entry;
                return entries;
            }));
            foreach (var file in link.Files) map[Hash.From(file)] = target;
        }
        return map.ToFrozenDictionary();
    }

    public bool TryGet(Hash hash, out AbsolutePath path, out FileEntry entry)
    {
        path = default;
        entry = default;
        var map = _active;
        if (map == null)
            lock (_sync) map = _active ??= Load();
        if (!map.TryGetValue(hash, out var target)) return false;
        try
        {
            // The original app may have compacted or removed an archive since preview.
            // Offsets from an earlier header must never be used for a replacement file.
            if (NmaArchive.Inspect(target.Archive.FileName) != target.Archive ||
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
