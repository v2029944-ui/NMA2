using System.Text.Json;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Settings;

namespace NexusMods.Backend;

[UsedImplicitly(ImplicitUseKindFlags.InstantiatedNoFixedConstructorSignature)]
internal class MnemonicDBStorageBackend : IAsyncStorageBackend
{
    public StorageBackendId Id { get; } = StorageBackendId.From(Guid.Parse("6317967a-3ee9-4e3f-bb24-ebbe40560160"));

    private readonly ILogger _logger;
    private readonly SettingsWriteQueue _writes;
    private readonly Lazy<IConnection> _conn;
    private readonly Lazy<JsonSerializerOptions> _jsonOptions;

    public MnemonicDBStorageBackend(IServiceProvider serviceProvider)
    {
        _logger = serviceProvider.GetRequiredService<ILogger<MnemonicDBStorageBackend>>();
        _writes = serviceProvider.GetRequiredService<SettingsWriteQueue>();

        _conn = new Lazy<IConnection>(serviceProvider.GetRequiredService<IConnection>);
        _jsonOptions = new Lazy<JsonSerializerOptions>(serviceProvider.GetRequiredService<JsonSerializerOptions>);
    }

    private T? Deserialize<T>(string json) where T : class
    {
        try
        {
            var value = JsonSerializer.Deserialize<T>(json, _jsonOptions.Value);
            return value;
        }
        catch (Exception e)
        {
            _logger.LogError(e, "Exception while deserializing to `{Type}` from saved settings", typeof(T));
            return null;
        }
    }

    private static string GetId<T>(string? key) where T : ISettings
    {
        var typeName = typeof(T).FullName ?? typeof(T).Name;
        return string.IsNullOrWhiteSpace(key) ? typeName : $"{typeName}|{key}";
    }

    public ValueTask Save<T>(T value, string? key, CancellationToken cancellationToken) where T : class, ISettings, new()
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Serialize once, here. Later changes to the same settings object must not alter this write.
        // A serialization error leaves the last good value intact.
        var json = JsonSerializer.Serialize(value, _jsonOptions.Value);
        var name = GetId<T>(key);
        return _writes.Enqueue(() => WriteAsync(name, json));
    }

    private async Task WriteAsync(string name, string json)
    {
        var db = _conn.Value.Db;
        using var tx = _conn.Value.BeginTransaction();

        EntityId id;
        var settings = Setting.FindByName(db, name).ToArray();
        if (settings.Length == 0)
        {
            id = tx.TempId();
            tx.Add(id, Setting.Name, name);
        }
        else
        {
            id = settings.First().Id;
        }

        tx.Add(id, Setting.Value, json);
        await tx.Commit();
    }

    public ValueTask<T?> Load<T>(string? key, CancellationToken cancellationToken) where T : class, ISettings, new()
    {
        var settings = Setting.FindByName(_conn.Value.Db, GetId<T>(key)).ToArray();
        if (settings.Length == 0) return ValueTask.FromResult<T?>(null);
        return ValueTask.FromResult(Deserialize<T>(settings.First().Value));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
