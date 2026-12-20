using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.DataModel.SchemaVersions;
using NexusMods.MnemonicDB;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Storage;
using NexusMods.Paths;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Settings;
using RocksBackend = NexusMods.MnemonicDB.Storage.RocksDbBackend.Backend;

namespace NexusMods.DataModel.Import;

/// <summary>Owns a short-lived read-only connection with its own attribute cache.
/// No migrations, app settings, SQL tables or analyzers run against this connection.</summary>
internal sealed class NmaSourceDatabase : IDisposable
{
    private Stream? _guard;
    private RocksBackend? _backend;
    private DatomStore? _store;
    private Connection? _connection;
    public IDb Db => _connection!.Db;
    public NmaSource Location { get; }
    public string Identity { get; }
    public bool SupportsProfileRules { get; }

    public NmaSourceDatabase(IServiceProvider services, NmaSource request)
    {
        var fs = services.GetRequiredService<IFileSystem>();
        var layout = new NmaSourceLayout(fs, RequireNativeDirectory);
        var source = layout.Resolve(request, services.GetRequiredService<ISettingsManager>().Get<DataModelSettings>());
        // AbsolutePath uses '/' internally. The wizard and persisted links expose native paths.
        Location = new NmaSource(Path.GetFullPath(source.Folder), source.Archives.Select(Path.GetFullPath).ToArray());
        var path = fs.FromUnsanitizedFullPath(Location.Folder);
        Identity = Open(services, path);
        try
        {
            var ids = Db.AttributeCache.AllAttributeIds.ToHashSet();
            if (!ids.Contains(LibraryFile.Hash.Id) || !ids.Contains(LibraryArchiveFileEntry.Parent.Id) ||
                !ids.Contains(Sdk.Loadouts.Loadout.Installation.Id))
                throw new NmaImportException(NmaFailure.Incompatible);

            // Older NMA databases predate the group priority index. A read-only preview
            // must neither run migration 9 nor silently discard ordering on import.
            SupportsProfileRules = ids.Contains(LoadoutItemGroupPriority.Loadout.Id) &&
                                   ids.Contains(LoadoutItemGroupPriority.Target.Id) &&
                                   ids.Contains(LoadoutItemGroupPriority.Priority.Id) &&
                                   ids.Contains(SortOrder.Loadout.Id) &&
                                   ids.Contains(SortOrderItem.ParentSortOrder.Id);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal NmaSourceDatabase(IServiceProvider services, AbsolutePath path)
    {
        Location = new NmaSource(path.GetFullPath(), []);
        Identity = Open(services, path);
    }

    // This connection has no writers, migrations or analyzers. Do this before
    // resolving the application's writable backend, which can update attributes.
    internal static ushort CheckCompatibility(IServiceProvider services, AbsolutePath path)
    {
        using var source = new NmaSourceDatabase(services, path);
        return MigrationService.ValidateVersion(source.Db, services.GetServices<MigrationDefinition>());
    }

    private string Open(IServiceProvider services, AbsolutePath path)
    {
        try
        {
            _guard = NmaSourceLayout.OpenGuard(path);
            var identity = NmaSourceLayout.ReadIdentity(path);
            _backend = new RocksBackend(readOnly: true);
            _store = new DatomStore(services.GetRequiredService<ILogger<DatomStore>>(),
                new DatomStoreSettings { Path = path }, _backend);
            _connection = new Connection(services.GetRequiredService<ILogger<Connection>>(), _store, services, [],
                readOnlyMode: true, prefix: "nma_source");
            return identity;
        }
        catch (RocksDbSharp.RocksDbException ex)
        {
            Dispose();
            throw new InvalidDataException(UiText.DatabaseReadFailed, ex);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    // IFileSystem has no reparse-point API. RocksDB uses the native path, so verify its ancestors here.
    private static void RequireNativeDirectory(AbsolutePath folder)
    {
        for (var dir = new DirectoryInfo(folder.GetFullPath()); dir != null; dir = dir.Parent)
            if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new NmaImportException(NmaFailure.InvalidSource);
    }

    public void Dispose()
    {
        _connection?.Dispose();
        _store?.Dispose();
        _backend?.Dispose();
        _guard?.Dispose();
    }
}
