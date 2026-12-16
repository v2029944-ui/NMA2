using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.MnemonicDB;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Storage;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Settings;
using RocksBackend = NexusMods.MnemonicDB.Storage.RocksDbBackend.Backend;

namespace NexusMods.DataModel.Import;

/// <summary>Owns a short-lived read-only connection with its own attribute cache.
/// No migrations, app settings, SQL tables or analyzers run against this connection.</summary>
internal sealed class NmaSourceDatabase : IDisposable
{
    private FileStream? _guard;
    private RocksBackend? _backend;
    private DatomStore? _store;
    private Connection? _connection;
    public IDb Db => _connection!.Db;
    public NmaSource Location { get; }
    public string Identity { get; }
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public NmaSourceDatabase(IServiceProvider services, NmaSource request)
    {
        var fs = services.GetRequiredService<IFileSystem>();
        Location = Resolve(request, fs, services.GetRequiredService<ISettingsManager>().Get<DataModelSettings>());
        var path = Location.Folder;
        if (!File.Exists(Path.Combine(path, "CURRENT")) || !File.Exists(Path.Combine(path, "LOCK")) ||
            !File.Exists(Path.Combine(path, "IDENTITY")))
            throw new NmaImportException(NmaFailure.InvalidSource);

        var manifest = File.ReadAllText(Path.Combine(path, "CURRENT")).Trim();
        if (!manifest.StartsWith("MANIFEST-", StringComparison.Ordinal) || !manifest[9..].All(char.IsAsciiDigit) ||
            !File.Exists(Path.Combine(path, manifest)))
            throw new NmaImportException(NmaFailure.InvalidSource);
        Identity = File.ReadAllText(Path.Combine(path, "IDENTITY")).Trim();
        if (!Guid.TryParse(Identity, out _)) throw new NmaImportException(NmaFailure.InvalidSource);

        try
        {
            // RocksDB writers open LOCK for writing. Do not create a missing lock file.
            _guard = File.Open(Path.Combine(path, "LOCK"), FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        catch (IOException e) { throw new NmaImportException(NmaFailure.InUse, e); }
        try
        {
            _backend = new RocksBackend(readOnly: true);
            _store = new DatomStore(services.GetRequiredService<ILogger<DatomStore>>(),
                new DatomStoreSettings { Path = fs.FromUnsanitizedFullPath(path) }, _backend);
            _connection = new Connection(services.GetRequiredService<ILogger<Connection>>(), _store, services, [],
                readOnlyMode: true, prefix: "nma_source");
            var ids = Db.AttributeCache.AllAttributeIds.ToHashSet();
            if (!ids.Contains(LibraryFile.Hash.Id) || !ids.Contains(LibraryArchiveFileEntry.Parent.Id) ||
                !ids.Contains(Sdk.Loadouts.Loadout.Installation.Id))
                throw new NmaImportException(NmaFailure.Incompatible);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private static NmaSource Resolve(NmaSource request, IFileSystem fs, DataModelSettings target)
    {
        var root = Folder(request.Folder);
        var db = root;
        string[] folders = [];
        if (!File.Exists(Path.Combine(root, "CURRENT")))
        {
            var config = Path.Combine(root, "Configs", "NexusMods.DataModel.DataModelSettings.json");
            if (File.Exists(config))
            {
                var settings = JsonSerializer.Deserialize<DataModelSettings>(File.ReadAllText(config),
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (settings is null) throw new NmaImportException(NmaFailure.InvalidSource);
                db = settings.MnemonicDBPath.ToPath(fs).GetFullPath();
                folders = settings.ArchiveLocations.Select(a => a.ToPath(fs).GetFullPath()).ToArray();
            }
            else
            {
                var model = Directory.Exists(Path.Combine(root, "DataModel")) ? Path.Combine(root, "DataModel") : root;
                db = Path.Combine(model, "MnemonicDB.rocksdb");
            }
        }
        db = Folder(db);
        if (request.Archives.Length > 0) folders = request.Archives;
        if (folders.Length == 0) folders = [Path.Combine(Path.GetDirectoryName(db)!, "Archives")];
        folders = folders.Select(Folder).Distinct(Paths).ToArray();

        var owned = target.ArchiveLocations.Select(a => a.ToPath(fs).GetFullPath()).Append(target.MnemonicDBPath.ToPath(fs).GetFullPath());
        foreach (var own in owned)
        {
            if (folders.Append(db).Any(p => Overlap(own, p)))
                throw new NmaImportException(NmaFailure.SameLocation);
        }
        return new NmaSource(db, folders);
    }

    private static bool Overlap(string first, string second)
    {
        static bool Inside(string parent, string child)
        {
            var relative = Path.GetRelativePath(parent, child);
            return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }
        return Inside(first, second) || Inside(second, first);
    }

    private static string Folder(string value)
    {
        value = value.Trim().Trim('"');
        if (!Path.IsPathFullyQualified(value) || !Directory.Exists(value))
            throw new NmaImportException(NmaFailure.InvalidSource);
        var folder = new DirectoryInfo(Path.GetFullPath(value));
        for (var dir = folder; dir != null; dir = dir.Parent)
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new NmaImportException(NmaFailure.InvalidSource);
        return Path.TrimEndingDirectorySeparator(folder.FullName);
    }

    public void Dispose()
    {
        _connection?.Dispose();
        _store?.Dispose();
        _backend?.Dispose();
        _guard?.Dispose();
    }
}
