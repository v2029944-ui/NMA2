using System.Reactive;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi.UpdateFilters;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class VersionIndexTests
{
    private record Read(CancellationToken Token)
    {
        public readonly TaskCompletionSource<ModChoice[]> Result = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static readonly EntityId File = EntityId.From(15);
    private static readonly LoadoutId Profile = LoadoutId.From(EntityId.From(27));

    private static ModChoice[] Choices(string version) =>
    [
        new(new ModRelease(LibraryItemId.From(File), "data.zip", 100, DateTimeOffset.UnixEpoch,
            new ModDetails("Name", "family", version), [], false, null, null), null, null),
    ];

    [Fact]
    public async Task PagesShareReadsCancelOnChangeAndDoNotReplayAfterClosing()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var reads = Channel.CreateUnbounded<Read>();
        var planner = Substitute.For<IUpdatePlanner>();
        planner.ReadAsync(Profile, Arg.Any<CancellationToken>()).Returns(call =>
        {
            var read = new Read(call.Arg<CancellationToken>());
            reads.Writer.TryWrite(read);
            return read.Result.Task;
        });
        using var updates = new Subject<Unit>();
        var filters = Substitute.For<IModUpdateFilterService>();
        filters.FilterTrigger.Returns(updates);
        using var fixture = new NmaFixture();
        await using var database = fixture.Open();
        await using var scope = new ServiceCollection().AddLogging()
            .AddSingleton(database.GetRequiredService<IConnection>())
            .AddSingleton(planner).AddSingleton(filters).BuildServiceProvider();
        var a = new VersionHints(scope, Profile);
        var b = new VersionHints(scope, Profile);
        var displayed = Channel.CreateUnbounded<string>();
        IDisposable Open(VersionHints hints) => hints.ObserveArtwork(File)
            .Where(value => value != null).Subscribe(value => displayed.Writer.TryWrite(value!.Info.Version));

        using var first = Open(a);
        using var second = Open(b);
        var initial = await reads.Reader.ReadAsync(timeout.Token);
        initial.Result.SetResult(Choices("1.0"));
        Assert.Equal("1.0", await displayed.Reader.ReadAsync(timeout.Token));
        Assert.Equal("1.0", await displayed.Reader.ReadAsync(timeout.Token));

        updates.OnNext(Unit.Default);
        var stale = await reads.Reader.ReadAsync(timeout.Token);
        for (var i = 0; i < 50; i++) updates.OnNext(Unit.Default);
        Assert.True(stale.Token.IsCancellationRequested);
        stale.Result.SetResult(Choices("1.1"));
        var latest = await reads.Reader.ReadAsync(timeout.Token);
        first.Dispose();
        Assert.False(latest.Token.IsCancellationRequested);
        latest.Result.SetResult(Choices("1.2"));
        Assert.Equal("1.2", await displayed.Reader.ReadAsync(timeout.Token));
        Assert.False(reads.Reader.TryPeek(out _));

        updates.OnNext(Unit.Default);
        var closing = await reads.Reader.ReadAsync(timeout.Token);
        second.Dispose();
        Assert.True(closing.Token.IsCancellationRequested);
        Assert.False(updates.HasObservers);
        closing.Result.SetResult(Choices("1.3"));
        using var reopened = Open(b);
        var fresh = await reads.Reader.ReadAsync(timeout.Token);
        fresh.Result.SetResult(Choices("1.4"));
        Assert.Equal("1.4", await displayed.Reader.ReadAsync(timeout.Token));
    }

    [Fact]
    public async Task SubscriptionAllocationsGrowLinearlyWithRowCount()
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var hints = new VersionHints(services, Profile);
        var values = hints.ObserveArtwork(File);
        using var anchor = values.Subscribe();
        long Measure(int count)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var rows = new IDisposable[count];
            for (var i = 0; i < count; ++i) rows[i] = values.Subscribe();
            foreach (var row in rows) row.Dispose();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Measure(64);
        var small = Measure(512);
        var large = Measure(4096);
        // Eight times as many rows. Allow for array capacity growth, but not quadratic copies.
        Assert.True(large < 16 * small, $"512 rows allocated {small:N0} B, 4096 allocated {large:N0} B");
    }
}
