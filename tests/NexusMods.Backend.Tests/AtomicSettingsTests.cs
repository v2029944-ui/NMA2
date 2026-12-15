using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Settings;

namespace NexusMods.Backend.Tests;

public class AtomicSettingsTests
{
    public sealed class Model : ISettings
    {
        public string Name { get; set; }
        public string? Fault => Name == "throw" ? throw new InvalidOperationException("Simulated interruption") : null;
        public static ISettingsBuilder Configure(ISettingsBuilder settingsBuilder) => settingsBuilder;
        public Model() => Name = "";
    }

    [Test]
    public void SerializationFailurePreservesPreviousDocumentAndLeavesNoTemporaryFile()
    {
        using var temp = new TemporaryFileManager(FileSystem.Shared);
        using var folder = temp.CreateFolder("NMA2-Settings");
        using var backend = new JsonStorageBackend(NullLogger<JsonStorageBackend>.Instance, folder.Path, new Lazy<JsonSerializerOptions>(() => new()));
        backend.Save(new Model { Name = "Профиль 1" }, null);
        var fail = () => backend.Save(new Model { Name = "throw" }, null);
        fail.Should().Throw<InvalidOperationException>();
        backend.Load<Model>(null)!.Name.Should().Be("Профиль 1");
        backend.Save(new Model { Name = "Новый" }, null);
        backend.Load<Model>(null)!.Name.Should().Be("Новый");
        Directory.GetFiles(folder.Path.ToString()).Should().ContainSingle().Which.Should().EndWith(".json");
    }

    [Test]
    public async Task StopsOnlyAfterTheFinalQueuedWriteAndRejectsLaterWork()
    {
        var queue = new SettingsWriteQueue();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var results = new List<int>();
        var first = queue.Enqueue(async () =>
        {
            await gate.Task;
            results.Add(1);
        });
        var second = queue.Enqueue(() =>
        {
            results.Add(2);
            return Task.CompletedTask;
        });
        var stop = queue.StoppingAsync(CancellationToken.None);
        stop.IsCompleted.Should().BeFalse();
        gate.SetResult();
        await stop.WaitAsync(TimeSpan.FromSeconds(5));
        await first;
        await second;
        results.Should().Equal(1, 2);
        var rejected = () => { _ = queue.Enqueue(() => Task.CompletedTask); };
        rejected.Should().Throw<InvalidOperationException>();
    }

    [Test]
    public async Task FailedTransactionDoesNotDropTheNextChange()
    {
        var queue = new SettingsWriteQueue();
        var failed = queue.Enqueue(() => Task.FromException(new IOException("Test failure"))).AsTask();
        var ran = false;
        var next = queue.Enqueue(() =>
        {
            ran = true;
            return Task.CompletedTask;
        });
        Func<Task> failure = () => failed;
        await failure.Should().ThrowAsync<IOException>();
        await queue.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5));
        await next;
        ran.Should().BeTrue();
    }
}
