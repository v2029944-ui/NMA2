using Microsoft.Extensions.DependencyInjection;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Sdk.Library;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class UnrelatedCleanupTests
{
    private sealed class CatalogServices(IServiceProvider services, IModUpdateService updates) : IServiceProvider
    {
        public object? GetService(Type type) => type == typeof(IModUpdateService) ? updates : services.GetService(type);
    }

    [Fact]
    public async Task AddingAnUnrelatedArchiveDuringReviewPreservesTheConfirmedChoice()
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var connection = services.GetRequiredService<IConnection>();
        using var writer = new VersionCatalog(services);
        string Archive(string version) => VersionCatalogTests.Archive(fixture.Root, "Street garden", version, "streetgarden");
        var files = await writer.AddArchivesAsync([Archive("1.0"), Archive("1.1")], default);
        var selected = Assert.Single(await writer.ReadAsync(null, default), row => row.CanClean);
        Assert.Equal(files[0].Id, selected.File.Id);
        Assert.Equal(files[1].Id, selected.Next!.Id);

        // Pause between reading the local files and merging the remote update list.
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = TimeSpan.FromSeconds(30);
        using var resume = new ManualResetEventSlim();
        var updates = Substitute.For<IModUpdateService>();
        var original = services.GetRequiredService<IModUpdateService>();
        updates.GetAllModPagesWithUpdates().Returns(_ =>
        {
            if (ready.TrySetResult() && !resume.Wait(timeout))
                throw new TimeoutException("The other archive was not added in time");
            return original.GetAllModPagesWithUpdates();
        });
        using var cleanup = new VersionCatalog(new CatalogServices(services, updates), connection);
        var attempt = Task.Run(() => cleanup.CleanConfirmedAsync([selected], null, default));
        ModRelease unrelated;
        try
        {
            var first = await Task.WhenAny(attempt, ready.Task).WaitAsync(timeout);
            if (first == attempt) await attempt;
            Assert.Same(ready.Task, first);
            var path = VersionCatalogTests.Archive(fixture.Root, "City map", "2.0", "map");
            unrelated = Assert.Single(await writer.AddArchivesAsync([path], default));
        }
        finally { resume.Set(); }

        Assert.Equal(1, await attempt);
        Assert.False(LibraryItem.Load(connection.Db, files[0].Id).IsValid());
        Assert.True(LibraryItem.Load(connection.Db, files[1].Id).IsValid());
        Assert.True(LibraryItem.Load(connection.Db, unrelated.Id).IsValid());
    }
}
