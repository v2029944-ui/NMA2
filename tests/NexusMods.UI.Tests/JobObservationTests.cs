using System.Collections.ObjectModel;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using Avalonia.Threading;
using DynamicData;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI;
using NexusMods.App.UI.LeftMenu.Items;
using NexusMods.Sdk.Jobs;
using NexusMods.UI.Tests.Framework;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class JobObservationTests(AvaloniaApp app)
{
    [Fact]
    public void GameStateIsCurrentEvenAfterAllButtonsHadBeenClosed()
    {
        using var jobs = new SourceCache<IJob, JobId>(job => job.Id);
        using var binding = jobs.Connect().Bind(out ReadOnlyObservableCollection<IJob> list).Subscribe();
        var monitor = Substitute.For<IJobMonitor>();
        monitor.Jobs.Returns(list);
        monitor.GetObservableChangeSet<IRunGameTool>().Returns(jobs.Connect());
        using var status = new BehaviorSubject<JobStatus>(JobStatus.Running);
        var running = Job(Substitute.For<IRunGameTool>(), status);
        jobs.AddOrUpdate(running);
        var tracker = new GameRunningTracker(monitor);
        using var lifetime = tracker as IDisposable;
        var values = new List<bool>();
        using (tracker.GetWithCurrentStateAsStarting().Subscribe(values.Add))
        {
            Assert.NotEmpty(values);
            Assert.All(values, value => Assert.True(value));
        }

        jobs.Remove(running.Id);
        values.Clear();
        using var observing = tracker.GetWithCurrentStateAsStarting().Subscribe(values.Add);
        Assert.NotEmpty(values);
        Assert.All(values, value => Assert.False(value));
        jobs.AddOrUpdate(running);
        Assert.True(values[^1]);
        status.OnNext(JobStatus.Paused);
        Assert.True(values[^1]);
        jobs.Remove(running.Id);
        Assert.False(values[^1]);
    }

    [Fact]
    public void StartingGameTrackingWhileJobsChangeDoesNotEnumerateTheUiList()
    {
        using var jobs = new SourceCache<IJob, JobId>(job => job.Id);
        var monitor = Substitute.For<IJobMonitor>();
        monitor.GetObservableChangeSet<IRunGameTool>().Returns(jobs.Connect());
        var changing = ChangingList();
        monitor.Jobs.Returns(changing);
        var tracker = new GameRunningTracker(monitor);
        using var lifetime = tracker as IDisposable;
        var values = new List<bool>();
        using var observer = tracker.GetWithCurrentStateAsStarting().Subscribe(values.Add);
        Assert.NotEmpty(values);
        Assert.All(values, value => Assert.False(value));
    }

    [Fact]
    public Task ApplyingWhileTheJobListChangesUsesTheActiveJobStream() => CheckApply(mutate: true);

    [Fact]
    public Task SynchronizingTwoProfilesShowsOnlyTheCurrentProfilesStatus() => CheckApply(mutate: false);

    private async Task CheckApply(bool mutate)
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var game = NmaFixture.Game(services);
        var manager = services.GetRequiredService<ILoadoutManager>();
        var first = await manager.CreateLoadout(game, "First");
        var second = await manager.CreateLoadout(game, "Second");
        var other = new SynchronizeLoadoutJob(first.LoadoutId);
        var mine = new SynchronizeLoadoutJob(second.LoadoutId);
        other.SetStatus("other");
        mine.SetStatus("selected");
        using var jobs = new SourceCache<IJob, JobId>(job => job.Id);
        using var binding = jobs.Connect().Bind(out ReadOnlyObservableCollection<IJob> list).Subscribe();
        using var status = new BehaviorSubject<JobStatus>(JobStatus.Running);
        var job = Job(mine, status);
        jobs.AddOrUpdate(Job(other, status));
        jobs.AddOrUpdate(job);
        var monitor = Substitute.For<IJobMonitor>();
        monitor.GetObservableChangeSet<SynchronizeLoadoutJob>().Returns(jobs.Connect());
        monitor.GetObservableChangeSet<ProcessLoadoutChangesJob>().Returns(Observable.Never<IChangeSet<IJob, JobId>>());
        monitor.GetObservableChangeSet<UnmanageGameJob>().Returns(Observable.Never<IChangeSet<IJob, JobId>>());
        var boundJobs = mutate ? ChangingList() : list;
        monitor.Jobs.Returns(boundJobs);

        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var control = ActivatorUtilities.CreateInstance<ApplyControlViewModel>(services, second.LoadoutId, monitor);
            using (control.Activator.Activate())
            {
                await Flush();
                Assert.True(control.IsApplying);
                Assert.Equal("selected", control.ProcessingText);
                other.SetStatus("wrong profile");
                mine.SetStatus("working");
                await Flush();
                Assert.Equal("working", control.ProcessingText);
                jobs.Remove(job.Id);
                await Flush();
                Assert.False(control.IsApplying);
                Assert.Equal(string.Empty, control.ProcessingText);
            }

            jobs.AddOrUpdate(job);
            mine.SetStatus("again");
            using (control.Activator.Activate())
            {
                await Flush();
                Assert.True(control.IsApplying);
                Assert.Equal("again", control.ProcessingText);
            }
        });

        static async Task Flush() => await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static IJob Job(IJobDefinition definition, BehaviorSubject<JobStatus> status)
    {
        var job = Substitute.For<IJob>();
        job.Id.Returns(JobId.From(Guid.NewGuid()));
        job.Definition.Returns(definition);
        job.Status.Returns(_ => status.Value);
        job.ObservableStatus.Returns(status);
        return job;
    }

    // Deterministically insert a job between consecutive MoveNext calls, as can happen
    // when JobMonitor receives an update from a worker during activation.
    private static ReadOnlyObservableCollection<IJob> ChangingList()
    {
        var item = Substitute.For<IJob>();
        var next = Substitute.For<IJob>();
        var unrelated = Substitute.For<IJobDefinition>();
        var list = new ObservableCollection<IJob> { item };
        item.Definition.Returns(_ =>
        {
            list.Add(next);
            return unrelated;
        });
        return new ReadOnlyObservableCollection<IJob>(list);
    }
}
