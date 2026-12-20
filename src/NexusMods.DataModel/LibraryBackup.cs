using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.DataModel.Import;
using NexusMods.DataModel.SchemaVersions;
using NexusMods.Paths;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Library;

namespace NexusMods.DataModel;

/// <summary>Offline, local-only snapshot of one default DataModel store. Never switches the active library.</summary>
public static class LibraryBackup
{
    private const string Database = "MnemonicDB.rocksdb";
    private const string Archives = "Archives";
    private const string ManifestName = "snapshot.json";
    private const int Format = 1;
    private static readonly string[] Excluded = ["external-links", "custom-archive-roots", "account", "settings", "game-files"];
    private sealed record Entry(string Path, string Role, long Size, string Sha256);
    private sealed record External(string Name, long Size, string? Sha256);
    private sealed record Snapshot(int Format, Guid SnapshotId, DateTimeOffset CreatedUtc, string Build, ushort Schema,
        string DatabaseId, Entry[] Files, External[] ExternalArchives, string[] Exclusions, bool Complete);

    // Keep this operation independent of the running app, settings, game discovery
    // and IPC. Never resolve the writable IConnection or start hosted services.
    public static string Run(string operation, string source, string? destination = null)
    {
        using var provider = new ServiceCollection().AddLogging().AddDataModel().AddLibraryModels().BuildServiceProvider();
        var root = RequireDirectory(source);
        var data = string.Equals(operation, "backup", StringComparison.Ordinal) ? root : RequireDirectory(Path.Combine(root, "DataModel"));
        var manifest = operation switch
        {
            "backup" => null,
            "verify" or "restore" => ReadManifest(root),
            _ => throw new ArgumentException("Expected backup, verify or restore.", nameof(operation)),
        };
        if (manifest != null) VerifyFiles(data, manifest);

        using var database = Open(provider, data);
        var schema = MigrationService.ValidateVersion(database.Db, provider.GetServices<MigrationDefinition>());
        var external = NmaArchiveLinks.DescribeExternal(database.Db)
            .Select(a => new External(Path.GetFileName(a.FileName.Replace('\\', '/')), a.Length, a.Sha256)).ToArray();
        var snapshot = manifest ?? new Snapshot(Format, Guid.NewGuid(), DateTimeOffset.UtcNow,
            typeof(LibraryBackup).Assembly.GetName().Version!.ToString(), schema, database.Identity,
            Inventory(data), external, Excluded, Complete: true);
        if (schema != snapshot.Schema || !string.Equals(database.Identity, snapshot.DatabaseId, StringComparison.Ordinal) ||
            !external.SequenceEqual(snapshot.ExternalArchives)) throw new InvalidDataException("Database metadata mismatch.");
        if (!string.Equals(operation, "verify", StringComparison.Ordinal))
        {
            var target = NewTarget(root, destination ?? throw new ArgumentException("A new destination is required.", nameof(destination)));
            Publish(provider, data, target, snapshot, string.Equals(operation, "backup", StringComparison.Ordinal));
        }

        return $"Schema {schema}, {snapshot.Files.Length} local files, {external.Length} external archives excluded. " +
               "Custom archive locations, credentials, settings and game folders are outside this snapshot.";
    }

    private static NmaSourceDatabase Open(IServiceProvider provider, string data)
    {
        // Inspect the tree before the native read-only open. No junctions or symlinks.
        _ = Files(data).Count();
        return new NmaSourceDatabase(provider, FileSystem.Shared.FromUnsanitizedFullPath(Path.Combine(data, Database)));
    }

    private static string RequireDirectory(string path)
    {
        var root = new DirectoryInfo(Path.GetFullPath(path));
        for (var dir = root; dir != null; dir = dir.Parent)
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Missing or redirected library directory.");
        return Path.TrimEndingDirectorySeparator(root.FullName);
    }

    private static string NewTarget(string source, string target)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
        RequireDirectory(Path.GetDirectoryName(path) ?? throw new IOException("Invalid destination."));
        var relative = Path.GetRelativePath(source, path);
        if ((!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) ||
            File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget != null)
            throw new IOException("Choose a new folder outside the source.");
        return path;
    }

    private static IEnumerable<FileInfo> Files(string data)
    {
        foreach (var subfolder in new[] { Database, Archives })
        {
            var dir = new DirectoryInfo(RequireDirectory(Path.Combine(data, subfolder)));
            foreach (var item in dir.EnumerateFileSystemInfos())
            {
                if (item is not FileInfo file || file.Attributes.HasFlag(FileAttributes.ReparsePoint) ||
                    file.Name.Contains('\\', StringComparison.Ordinal) || file.Name.Contains(':', StringComparison.Ordinal) ||
                    (string.Equals(subfolder, Archives, StringComparison.Ordinal) && !file.Extension.Equals(".nx", StringComparison.OrdinalIgnoreCase)))
                    throw new IOException("Only flat, local RocksDB and NX stores can be backed up.");
                yield return file;
            }
        }
    }

    private static Stream ReadFile(FileInfo file)
    {
        // Closing any second descriptor for LOCK releases this process's POSIX
        // record lock. RocksDB uses an empty marker, never read it a second time.
        if (!string.Equals(file.Name, "LOCK", StringComparison.Ordinal)) return file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        if (file.Length != 0) throw new InvalidDataException("Unexpected RocksDB lock contents.");
        return Stream.Null;
    }

    private static Entry[] Inventory(string data)
    {
        var entries = new List<Entry>();
        foreach (var file in Files(data))
        {
            var path = Path.GetRelativePath(data, file.FullName).Replace('\\', '/');
            using var stream = ReadFile(file);
            entries.Add(new Entry(path, path.StartsWith(Database + "/", StringComparison.Ordinal) ? "database" : "owned-archive",
                stream.Length, Convert.ToHexString(SHA256.HashData(stream))));
        }
        return entries.OrderBy(e => e.Path, StringComparer.Ordinal).ToArray();
    }

    private static void VerifyFiles(string data, Snapshot snapshot)
    {
        if (!Inventory(data).SequenceEqual(snapshot.Files))
            throw new InvalidDataException("Missing, changed or unexpected snapshot data.");
    }

    private static Snapshot ReadManifest(string root)
    {
        var fs = FileSystem.Shared;
        var dir = fs.FromUnsanitizedFullPath(root);
        var manifest = dir.Combine(ManifestName);
        var digest = dir.Combine(ManifestName + ".sha256");
        if (new FileInfo(manifest.GetFullPath()).LinkTarget != null || new FileInfo(digest.GetFullPath()).LinkTarget != null)
            throw new IOException("Redirected manifest.");
        var bytes = LocalFiles.ReadBounded(manifest, 32 * 1024 * 1024);
        if (!SHA256.HashData(bytes).AsSpan().SequenceEqual(LocalFiles.ReadBounded(digest, SHA256.HashSizeInBytes)))
            throw new InvalidDataException("Snapshot manifest checksum mismatch.");
        var snapshot = JsonSerializer.Deserialize<Snapshot>(bytes);
        if (snapshot is not { Format: Format, Complete: true, Files.Length: > 0, ExternalArchives: not null, Exclusions: not null } ||
            snapshot.SnapshotId == Guid.Empty || !snapshot.Exclusions.SequenceEqual(Excluded))
            throw new InvalidDataException("Unrecognized or incomplete snapshot.");
        return snapshot;
    }

    private static void Publish(IServiceProvider provider, string data, string target, Snapshot snapshot, bool backup)
    {
        var parent = Path.GetDirectoryName(target)!;
        var required = snapshot.Files.Aggregate(1024L * 1024, (total, e) => checked(total + e.Size + 8192));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var volume = DriveInfo.GetDrives().OrderByDescending(d => d.Name.Length)
            .FirstOrDefault(d => target.StartsWith(Path.EndsInDirectorySeparator(d.Name)
                ? d.Name : d.Name + Path.DirectorySeparatorChar, comparison));
        if (volume == null || volume.AvailableFreeSpace < required)
            throw new IOException($"Insufficient space for snapshot ({required} bytes required).");

        // Never remove an existing backup or reuse an incomplete one. On failure retain
        // the staging directory for inspection, without a published destination.
        var stage = Path.Combine(parent, $".nma2-{Guid.NewGuid():N}.incomplete");
        var copy = backup ? Path.Combine(stage, "DataModel") : stage;
        Directory.CreateDirectory(Path.Combine(copy, Database));
        Directory.CreateDirectory(Path.Combine(copy, Archives));
        RequireDirectory(copy);
        // Source paths always come from the actual filesystem, never from supplied JSON.
        foreach (var file in Files(data))
        {
            var output = Path.Combine(copy, Path.GetRelativePath(data, file.FullName));
            using var input = ReadFile(file);
            using var stream = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(stream);
            stream.Flush(flushToDisk: true);
        }
        VerifyFiles(copy, snapshot);
        using (var check = Open(provider, copy))
        {
            if (!string.Equals(check.Identity, snapshot.DatabaseId, StringComparison.Ordinal) ||
                MigrationService.ValidateVersion(check.Db, provider.GetServices<MigrationDefinition>()) != snapshot.Schema)
                throw new InvalidDataException("Restored library is incompatible.");
        }
        VerifyFiles(copy, snapshot);
        VerifyFiles(data, snapshot);
        if (backup)
        {
            var manifest = Path.Combine(stage, ManifestName);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot);
            WriteNew(manifest, bytes);
            WriteNew(manifest + ".sha256", SHA256.HashData(bytes));
            VerifyFiles(copy, ReadManifest(stage));
        }
        Directory.Move(stage, target);
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        output.Write(bytes);
        output.Flush(flushToDisk: true);
    }
}
