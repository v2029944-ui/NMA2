using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Workbench;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Threading;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CleanupRevalidationTests
{
    // Use the real connection. Pause the first file inventory after the catalog
    // snapshot is taken, or the second inventory just before the deletion transaction.
    private sealed class PausedFiles(IServiceProvider services, bool afterRead) : IFileStore, IServiceProvider
    {
        private readonly IFileStore _inner = services.GetRequiredService<IFileStore>();
        private int _remaining = afterRead ? 1 : 2;
        internal Action? Pause;

        public object? GetService(Type type) => type == typeof(IFileStore) ? this : services.GetService(type);

        public IEnumerable<Hash> UnavailableExternalContent(CancellationToken token)
        {
            if (Interlocked.Decrement(ref _remaining) == 0) Pause?.Invoke();
            return _inner.UnavailableExternalContent(token);
        }

        public ValueTask<bool> HaveFile(Hash hash) => _inner.HaveFile(hash);

        public Task BackupFiles(IEnumerable<ArchivedFileEntry> backups, bool deduplicate, CancellationToken token) =>
            _inner.BackupFiles(backups, deduplicate, token);

        public Task ExtractFiles(IEnumerable<(Hash Hash, AbsolutePath Dest)> files, CancellationToken token,
            Action<(int Current, int Max)>? progress) => _inner.ExtractFiles(files, token, progress);

        public Task<Dictionary<Hash, byte[]>> ExtractFiles(IEnumerable<Hash> files, CancellationToken token) =>
            _inner.ExtractFiles(files, token);

        public Task<Stream> GetFileStream(Hash hash, CancellationToken token) => _inner.GetFileStream(hash, token);
        public Task<byte[]> Load(Hash hash, CancellationToken token) => _inner.Load(hash, token);
        public AsyncFriendlyReaderWriterLock.WriteLockDisposable WriteLock() => _inner.WriteLock();
        public void ReloadCaches() => _inner.ReloadCaches();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewReleaseDuringCleanupRequiresReviewBeforeAnyDeletion(bool afterRead)
    {
        using var fixture = new NmaFixture();
        await using var services = fixture.Open();
        var connection = services.GetRequiredService<IConnection>();
        using var writer = new VersionCatalog(services);
        string Archive(string version) => VersionCatalogTests.Archive(fixture.Root, "Street garden", version, "streetgarden");
        var files = await writer.AddArchivesAsync([Archive("1.0"), Archive("1.1")], default);
        var old = Assert.Single(await writer.ReadAsync(null, default), row => row.CanClean);
        Assert.Equal(files[0].Id, old.File.Id);
        Assert.Equal(files[1].Id, old.Next!.Id);

        var gate = new PausedFiles(services, afterRead);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var resume = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(30);
        using var cleanup = new VersionCatalog(gate, connection);
        gate.Pause = () =>
        {
            reached.SetResult();
            if (!resume.Wait(timeout)) throw new TimeoutException("The second catalog did not complete the write");
        };
        var attempt = Task.Run(() => cleanup.CleanConfirmedAsync([old], null, default));
        ModRelease added;
        try
        {
            var first = await Task.WhenAny(attempt, reached.Task).WaitAsync(timeout);
            if (first == attempt) await attempt;
            Assert.Same(reached.Task, first);
            added = Assert.Single(await writer.AddArchivesAsync([Archive("1.2")], default));
        }
        finally { resume.Set(); }

        await Assert.ThrowsAsync<SelectionChangedException>(() => attempt);
        Assert.True(LibraryItem.Load(connection.Db, files[0].Id).IsValid());
        Assert.True(LibraryItem.Load(connection.Db, files[1].Id).IsValid());
        var current = Assert.Single(await writer.ReadAsync(null, default), row => row.File.Id == files[0].Id);
        Assert.True(current.CanClean);
        Assert.Equal(added.Id, current.Next!.Id);
        Assert.Equal(1, await cleanup.CleanConfirmedAsync([current], null, default));
        Assert.False(LibraryItem.Load(connection.Db, files[0].Id).IsValid());
        Assert.True(LibraryItem.Load(connection.Db, files[1].Id).IsValid());
        Assert.True(LibraryItem.Load(connection.Db, added.Id).IsValid());
    }
}
