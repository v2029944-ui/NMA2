using NexusMods.App.UI.Windows;
using NexusMods.HyperDuck;

namespace NexusMods.UI.Tests;

public sealed class QueryShutdownTests
{
    [Fact]
    public async Task JoiningLiveQueriesDoesNotCloseTheDatabaseOrStartAnotherLoop()
    {
        await using var database = DuckDB.Open();
        await WindowQuerySession.StopAsync(database);
        await database.FlushQueries().WaitAsync(TimeSpan.FromSeconds(10));
        await WindowQuerySession.StopAsync(database);
        await WindowQuerySession.StopAsync(database);
        using var connection = database.Connect();
        Assert.NotNull(connection);
    }
}
