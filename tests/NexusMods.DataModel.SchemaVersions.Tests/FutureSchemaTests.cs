using Microsoft.Extensions.DependencyInjection;
using NexusMods.MnemonicDB.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace NexusMods.DataModel.SchemaVersions.Tests;

public sealed class FutureSchemaTests(ITestOutputHelper helper) : ALegacyDatabaseTest(helper)
{
    [Fact]
    public async Task FutureSchemaIsRejectedWithoutAWrite()
    {
        await using var fixture = await ConnectionFor("Migration-8.rocksdb.zip");
        var connection = fixture.Connection;
        var version = SchemaVersion.All(connection.Db).Single();
        using (var tx = connection.BeginTransaction())
        {
            tx.Add(version.Id, SchemaVersion.CurrentVersion, MigrationId.From(ushort.MaxValue));
            await tx.Commit();
        }

        var before = connection.Db.BasisTxId;
        var migrations = fixture.Host.Services.GetRequiredService<MigrationService>();
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => migrations.MigrateAll());
        Assert.Contains("65535", error.Message);
        Assert.Equal(before, connection.Db.BasisTxId);
        Assert.Equal(ushort.MaxValue, SchemaVersion.All(connection.Db).Single().CurrentVersion.Value);
    }
}
