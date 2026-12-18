using System.Reactive;
using System.Reactive.Subjects;
using System.Threading.Channels;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.NexusWebApi.UpdateFilters;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class HintActivationTests(AvaloniaApp app)
{
    private record Request(LoadoutId? Profile, CancellationToken Token)
    {
        public TaskCompletionSource<ModChoice[]> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static readonly EntityId File = EntityId.From(91);

    private static ModChoice[] Choices(string next)
    {
        static ModRelease Archive(EntityId id, string version) =>
            new(LibraryItemId.From(id), "sample.zip", 50, DateTimeOffset.UnixEpoch,
                new ModDetails("Sample", "a", version), [], false, null, null);
        return [new ModChoice(Archive(File, "1.0"), Archive(EntityId.From(92), next), null)];
    }

    [Fact]
    public async Task RowSubscriptionsShareTheFeedAndNeverReplayAClosedSession()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        using var fixture = new NmaFixture();
        await using var database = fixture.Open();
        using var updates = new Subject<Unit>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var calls = Channel.CreateUnbounded<Request>();
        var planner = Substitute.For<IUpdatePlanner>();
        planner.ReadAsync(Arg.Any<LoadoutId?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var request = new Request(call.Arg<LoadoutId?>(), call.Arg<CancellationToken>());
            calls.Writer.TryWrite(request);
            return request.Answer.Task;
        });
        var filters = Substitute.For<IModUpdateFilterService>();
        filters.FilterTrigger.Returns(updates);
        await using var services = new ServiceCollection().AddLogging()
            .AddSingleton(database.GetRequiredService<IConnection>())
            .AddSingleton(planner).AddSingleton(filters).BuildServiceProvider();

        await WindowHost.OnUi(async () =>
        {
            var profile = LoadoutId.From(EntityId.From(31));
            var other = LoadoutId.From(EntityId.From(32));
            var hints = new VersionHints(services, profile);
            using var first = new CompositeItemModel<EntityId>(File);
            using var second = new CompositeItemModel<EntityId>(File);
            hints.Add(first);
            hints.Add(second);
            static string? Target(CompositeItemModel<EntityId> row) =>
                row.TryGet<VersionHintComponent>(VersionHintComponent.Key, out var c) ? c.Value.Value.Target : null;
            async Task WaitFor(CompositeItemModel<EntityId> row, string value)
            {
                while (Target(row) != value) await Task.Delay(10, timeout.Token);
            }

            using (var firstActivation = first.Activate())
            using (second.Activate())
            {
                var initial = await calls.Reader.ReadAsync(timeout.Token);
                Assert.Equal(profile, initial.Profile);
                initial.Answer.SetResult(Choices("1.1"));
                await WaitFor(first, "1.1");
                await WaitFor(second, "1.1");
                Assert.False(calls.Reader.TryPeek(out _));
                firstActivation.Dispose();
                updates.OnNext(Unit.Default);
                var live = await calls.Reader.ReadAsync(timeout.Token);
                Assert.False(live.Token.IsCancellationRequested);
                live.Answer.SetResult(Choices("1.2"));
                await WaitFor(second, "1.2");
                updates.OnNext(Unit.Default);
                var quitting = await calls.Reader.ReadAsync(timeout.Token);
                second.Dispose();
                Assert.True(quitting.Token.IsCancellationRequested);
                quitting.Answer.SetResult(Choices("1.3"));
            }
            Assert.False(updates.HasObservers);

            using var reopened = new CompositeItemModel<EntityId>(File);
            hints.Add(reopened);
            using var activation = reopened.Activate();
            var latest = await calls.Reader.ReadAsync(timeout.Token);
            Assert.Equal(profile, latest.Profile);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Null(Target(reopened));
            latest.Answer.SetResult(Choices("1.4"));
            await WaitFor(reopened, "1.4");

            using var different = new CompositeItemModel<EntityId>(File);
            new VersionHints(services, other).Add(different);
            using var active = different.Activate();
            var parallel = await calls.Reader.ReadAsync(timeout.Token);
            Assert.Equal(other, parallel.Profile);
            Assert.Null(Target(different));
            parallel.Answer.SetResult(Choices("2.0"));
            await WaitFor(different, "2.0");
            Assert.Equal("1.4", Target(reopened));
            Assert.False(calls.Reader.TryPeek(out _));
        });
    }
}
