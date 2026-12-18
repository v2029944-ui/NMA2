using System.Runtime.CompilerServices;
using NexusMods.HyperDuck;
using NexusMods.HyperDuck.Internals;
using NexusMods.MnemonicDB.Abstractions;

namespace NexusMods.App.UI.Windows;

/// <summary>
/// Resolving this singleton after the connection guarantees that the UI's live queries
/// finish before DI unregisters the connection from MnemonicDB or disposes DuckDB.
/// </summary>
internal sealed class WindowQuerySession(IConnection connection) : IAsyncDisposable
{
    internal IConnection Connection { get; } = connection;

    public ValueTask DisposeAsync() => StopAsync(Connection.DuckDBQueryEngine);

    internal static ValueTask StopAsync(DuckDB database)
    {
        var updater = GetUpdater(database);
        return updater.IsValueCreated ? updater.Value.DisposeAsync() : ValueTask.CompletedTask;
    }

    // HyperDuck 0.28.2 marks DuckDB disposed *before* joining this timer, which can
    // race a final Connect(). Stop only the updater. DI still owns the database.
    // Remove this pinned adapter when HyperDuck exposes a public shutdown hook.
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "LiveQueryUpdater")]
    private static extern ref Lazy<LiveQueryUpdater> GetUpdater(DuckDB database);
}
