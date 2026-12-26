using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using NexusMods.Abstractions.Games;
using NexusMods.Games.DragonsDogma2;
using NexusMods.Sdk.Localization;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

/// <summary>
/// Independent regressions for DD-02/03 generation handling around a complete read. The tests drive the real
/// DragonsDogma2Preview, DragonsDogma2Archives and RePackageReader chain over synthetic archives and a synthetic
/// Steam layout. Only the steam roots delegate is gated so that the test decides when a real inspection may finish.
/// </summary>
public sealed class ArchiveGenerationTests : IDisposable
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private const string Lua = "reframework/autorun/Compass.lua";
    private const string Game = "SyntheticGame";
    private const string FirstBody = "-- inert sample";
    private const string SecondBody = "-- other sample";

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("dd2-generation-");

    public void Dispose() => _root.Delete(recursive: true);

    private static DragonsDogma2Preview Preview(Func<IReadOnlyList<string>> roots) =>
        new(DragonsDogma2Game.ReadOnlyPreview, roots);

    private static DragonsDogma2Preview ArchivePreview() =>
        new(DragonsDogma2Game.ReadOnlyPreview,
            () => throw new InvalidOperationException("Archive inspection must not discover installed games"));

    private string Zip(string name, params (string Path, string Body)[] items)
    {
        var path = Path.Combine(_root.FullName, name);
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8);
        foreach (var (entry, content) in items)
        {
            using var output = archive.CreateEntry(entry, CompressionLevel.NoCompression).Open();
            output.Write(Encoding.UTF8.GetBytes(content));
        }

        return path;
    }

    private static string Manifest(string library) => Path.Join(library, "steamapps", "appmanifest_2054970.acf");
    private static string GameRoot(string library) => Path.Join(library, "steamapps", "common", Game);
    private static string Executable(string root) => Path.Join(root, "DD2.exe");

    private static void WriteManifest(string library, string build) =>
        File.WriteAllText(Manifest(library), $$"""
            "AppState" { "appid" "2054970" "StateFlags" "4" "installdir" "{{Game}}" "buildid" "{{build}}" }
            """);

    private static void CreateLayout(string root, string executable)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Executable(root), executable);
        File.WriteAllText(Path.Join(root, "steam_api64.dll"), "inert marker");
        File.WriteAllText(Path.Join(root, "re_chunk_000.pak"), "inert layout");
    }

    private string Library(string name, string build)
    {
        var directory = _root.CreateSubdirectory(name).FullName;
        CreateLayout(GameRoot(directory), name);
        WriteManifest(directory, build);
        return directory;
    }

    private static string Detail(GameInspection result, string key) =>
        Assert.Single(result.Details, fact => fact.Name == key).Value;

    private static string ExecutableDigest(GameInspection result) =>
        Assert.Single(result.Fingerprints, fact => fact.Name == "DD2.exe").Value;

    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static void AssertReadingState(InspectionState state, long generation)
    {
        Assert.Equal(generation, state.Generation);
        Assert.True(state.Reading);
        Assert.Null(state.Result);
        Assert.Null(state.Message);
        Assert.Empty(state.History);
    }

    private static void AssertPublishedState(InspectionState state, long generation, GameInspection expected)
    {
        Assert.Equal(generation, state.Generation);
        Assert.False(state.Reading);
        Assert.Same(expected, state.Result);
        Assert.Null(state.Message);
    }

    [Fact]
    public async Task FullInspectionFinishesOnlyWhenReleasedAndArchiveReadNeverChangesTheSessionState()
    {
        var library = Library("A", "11");
        var archivePath = Zip("map.zip", (Lua, FirstBody));
        var original = await File.ReadAllBytesAsync(archivePath);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var scans = 0;
        var session = Preview(() =>
        {
            if (Interlocked.Increment(ref scans) == 1)
            {
                entered.SetResult();
                if (!release.Wait(Deadline)) throw new TimeoutException();
            }

            return [library];
        });
        var events = new ConcurrentQueue<InspectionState>();
        using var observer = session.Observe(() => events.Enqueue(session.State));
        var scan = session.CheckAsync();
        await entered.Task.WaitAsync(Deadline);
        Assert.False(scan.IsCompleted);
        AssertReadingState(Assert.Single(events), 1);
        Assert.Same(events.Single(), session.State);

        release.Set();
        await scan.WaitAsync(Deadline);
        var current = session.State;
        var result = Assert.IsType<GameInspection>(current.Result);
        Assert.Equal(1, scans);
        Assert.Equal(UiText.InspectDetected, result.Status);
        Assert.Equal("11", Detail(result, "BuildID"));
        Assert.Equal(Convert.ToHexString(SHA256.HashData("A"u8)), ExecutableDigest(result));
        Assert.Equal(new[] { "Lua", "PAK", "Lua + PAK" }, result.Capabilities.Select(c => c.Name));
        Assert.All(result.Capabilities, c => Assert.Equal(UiText.InspectLoaderMissing, c.Value));
        Assert.Collection(events,
            state => AssertReadingState(state, 1),
            state => AssertPublishedState(state, 1, result));

        var report = await session.Archives.ReadAsync(archivePath, current.Generation, CancellationToken.None).WaitAsync(Deadline);
        Assert.True(report.Complete);
        Assert.Equal(1, report.DeclaredCount);
        Assert.Equal(original.LongLength, report.SourceBytes);
        Assert.Equal(Digest(original), report.Sha256);
        var row = Assert.Single(report.Lines);
        Assert.Equal(0, row.Ordinal);
        Assert.Equal(Lua, row.Name);
        Assert.Equal(Lua, row.Destination);
        Assert.Equal(ArchiveSection.Destinations, row.Section);
        Assert.Equal(Digest(Encoding.UTF8.GetBytes(FirstBody)), row.Sha256);
        Assert.Equal(UiText.PkgLua, report.PrimaryMessage);
        Assert.Equal(RePackageIssueCode.LuaExecution, report.ReasonCode);
        Assert.Same(current, session.State);
        Assert.Equal(2, events.Count);
        Assert.Equal(original, await File.ReadAllBytesAsync(archivePath));
        Assert.Equal(1, scans);
    }

    [Fact]
    public async Task ChangingTheSelectedInstallationAdvancesGenerationAndSeparatesArchiveRevisions()
    {
        var first = Library("A", "11");
        var second = Library("B", "22");
        string[] roots = [first, second];
        var session = Preview(() => roots);
        var archivePath = Zip("map.zip", (Lua, FirstBody));
        var original = await File.ReadAllBytesAsync(archivePath);

        await session.CheckAsync(GameRoot(first), force: true).WaitAsync(Deadline);
        var initial = session.State;
        var before = Assert.IsType<GameInspection>(initial.Result);
        Assert.Equal(1, initial.Generation);
        Assert.Equal(UiText.InspectDetected, before.Status);
        Assert.Equal("11", Detail(before, "BuildID"));
        Assert.NotNull(before.Selected);
        Assert.Equal(Convert.ToHexString(SHA256.HashData("A"u8)), ExecutableDigest(before));
        var oldReport = await session.Archives.ReadAsync(archivePath, initial.Generation, CancellationToken.None).WaitAsync(Deadline);
        Assert.True(oldReport.Complete);
        Assert.Equal(Digest(original), oldReport.Sha256);

        await session.CheckAsync(GameRoot(second)).WaitAsync(Deadline);
        var moved = session.State;
        var after = Assert.IsType<GameInspection>(moved.Result);
        Assert.Equal(initial.Generation + 1, moved.Generation);
        Assert.Equal(UiText.InspectDetected, after.Status);
        Assert.Equal("22", Detail(after, "BuildID"));
        Assert.NotNull(after.Selected);
        Assert.NotEqual(before.Selected, after.Selected);
        Assert.Equal(Convert.ToHexString(SHA256.HashData("B"u8)), ExecutableDigest(after));
        Assert.NotEqual(ExecutableDigest(before), ExecutableDigest(after));
        Assert.Empty(moved.History);
        Assert.Same(moved, session.State);

        var newReport = await session.Archives.ReadAsync(archivePath, moved.Generation, CancellationToken.None).WaitAsync(Deadline);
        Assert.True(newReport.Complete);
        Assert.Equal(Digest(original), newReport.Sha256);
        Assert.Equal(original.LongLength, newReport.SourceBytes);
        Assert.Equal(Lua, Assert.Single(newReport.Lines).Destination);
        Assert.NotEqual(oldReport.Id, newReport.Id);
        Assert.Same(moved, session.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateCompletionOfASupersededGenerationDoesNotReplaceTheCurrentPlan(bool lateFailure)
    {
        var first = Library("A", "11");
        var second = Library("B", "22");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var scans = 0;
        var session = Preview(() =>
        {
            if (Interlocked.Increment(ref scans) == 1)
            {
                entered.SetResult();
                if (!release.Wait(Deadline)) throw new TimeoutException();
                if (lateFailure) throw new InvalidOperationException("late sample");
                return [first];
            }

            return [second];
        });
        var events = new ConcurrentQueue<InspectionState>();
        using var observer = session.Observe(() => events.Enqueue(session.State));
        var stale = session.CheckAsync(GameRoot(first));
        try
        {
            await entered.Task.WaitAsync(Deadline);
            Assert.False(stale.IsCompleted);
            AssertReadingState(Assert.Single(events), 1);

            var current = session.CheckAsync(GameRoot(second));
            await current.WaitAsync(Deadline);
            var plan = session.State;
            var published = Assert.IsType<GameInspection>(plan.Result);
            Assert.Equal(2, plan.Generation);
            Assert.False(plan.Reading);
            Assert.Equal(UiText.InspectDetected, published.Status);
            Assert.Equal("22", Detail(published, "BuildID"));
            Assert.Equal(Convert.ToHexString(SHA256.HashData("B"u8)), ExecutableDigest(published));
            Assert.Empty(plan.History);
            Assert.Collection(events,
                state => AssertReadingState(state, 1),
                state => AssertReadingState(state, 2),
                state => AssertPublishedState(state, 2, published));
            Assert.False(stale.IsCompleted);
            Assert.Equal(2, scans);

            release.Set();
            await stale.WaitAsync(Deadline);
            Assert.Same(plan, session.State);
            Assert.Same(published, session.State.Result);
            Assert.Equal(2, session.State.Generation);
            Assert.False(session.State.Reading);
            Assert.Null(session.State.Message);
            Assert.Empty(session.State.History);
            Assert.Equal(3, events.Count);
            Assert.Equal(2, scans);
        }
        finally
        {
            release.Set();
            await stale.WaitAsync(Deadline);
        }
    }

    [Fact]
    public async Task AnArchiveReplacedWithTheSameLengthAndTimestampIsReadAgain()
    {
        var target = Zip("PkgA.zip", (Lua, FirstBody));
        var source = Zip("PkgB.zip", (Lua, SecondBody));
        var original = await File.ReadAllBytesAsync(target);
        var replacement = await File.ReadAllBytesAsync(source);
        var stamp = new DateTime(2026, 3, 4, 5, 6, 8, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(target, stamp);
        File.Delete(source);
        Assert.Equal(original.Length, replacement.Length);
        Assert.NotEqual(Digest(original), Digest(replacement));

        var session = ArchivePreview();
        var before = await session.Archives.ReadAsync(target, 0, CancellationToken.None).WaitAsync(Deadline);
        Assert.True(before.Complete);
        Assert.Equal(Digest(original), before.Sha256);
        var beforeLine = Assert.Single(before.Lines);
        Assert.Equal(Lua, beforeLine.Destination);
        Assert.Equal(Digest(Encoding.UTF8.GetBytes(FirstBody)), beforeLine.Sha256);
        var length = new FileInfo(target).Length;
        var timestamp = File.GetLastWriteTimeUtc(target);

        await File.WriteAllBytesAsync(target, replacement);
        File.SetLastWriteTimeUtc(target, stamp);
        Assert.Equal(length, new FileInfo(target).Length);
        Assert.Equal(timestamp, File.GetLastWriteTimeUtc(target));

        var after = await session.Archives.ReadAsync(target, 0, CancellationToken.None).WaitAsync(Deadline);
        Assert.True(after.Complete);
        Assert.NotEqual(before.Id, after.Id);
        Assert.NotEqual(before.Sha256, after.Sha256);
        Assert.Equal(Digest(replacement), after.Sha256);
        var afterLine = Assert.Single(after.Lines);
        Assert.Equal(Lua, afterLine.Name);
        Assert.Equal(Lua, afterLine.Destination);
        Assert.Equal(Digest(Encoding.UTF8.GetBytes(SecondBody)), afterLine.Sha256);
        Assert.Equal(UiText.PkgLua, after.PrimaryMessage);
        Assert.Equal(RePackageIssueCode.LuaExecution, after.ReasonCode);
        Assert.Equal(replacement, await File.ReadAllBytesAsync(target));
        Assert.Equal(target, Assert.Single(Directory.EnumerateFileSystemEntries(_root.FullName)));
    }

    [Fact]
    public async Task ANewInspectionObservesAnExecutableReplacedWithTheSameLengthAndTimestamp()
    {
        var library = Library("A", "11");
        var exe = Executable(GameRoot(library));
        var stamp = File.GetLastWriteTimeUtc(exe);
        var session = Preview(() => [library]);
        await session.CheckAsync(GameRoot(library), force: true).WaitAsync(Deadline);
        var initial = session.State;
        var before = Assert.IsType<GameInspection>(initial.Result);
        Assert.Equal(UiText.InspectDetected, before.Status);
        Assert.Equal("11", Detail(before, "BuildID"));
        Assert.Equal(Convert.ToHexString(SHA256.HashData("A"u8)), ExecutableDigest(before));
        Assert.Equal(1L, new FileInfo(exe).Length);

        await File.WriteAllTextAsync(exe, "B");
        File.SetLastWriteTimeUtc(exe, stamp);
        Assert.Equal(1L, new FileInfo(exe).Length);
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(exe));

        await session.CheckAsync(force: true).WaitAsync(Deadline);
        var updated = session.State;
        var after = Assert.IsType<GameInspection>(updated.Result);
        Assert.Equal(initial.Generation + 1, updated.Generation);
        Assert.Equal(UiText.InspectDetected, after.Status);
        Assert.Equal("11", Detail(after, "BuildID"));
        Assert.Equal(Convert.ToHexString(SHA256.HashData("B"u8)), ExecutableDigest(after));
        Assert.NotEqual(ExecutableDigest(before), ExecutableDigest(after));
        Assert.Equal(before.Selected, after.Selected);
    }

    [Fact]
    public async Task RepeatingTheSameRequestWhilePendingJoinsTheSingleRealInspection()
    {
        var library = Library("A", "11");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var scans = 0;
        var session = Preview(() =>
        {
            if (Interlocked.Increment(ref scans) == 1)
            {
                entered.SetResult();
                if (!release.Wait(Deadline)) throw new TimeoutException();
            }

            return [library];
        });
        var events = new ConcurrentQueue<InspectionState>();
        using var observer = session.Observe(() => events.Enqueue(session.State));
        var root = GameRoot(library);
        var first = session.CheckAsync(root);
        try
        {
            await entered.Task.WaitAsync(Deadline);
            var repeated = session.CheckAsync(root);
            var joined = session.CheckAsync();
            Assert.True(repeated.IsCompletedSuccessfully);
            Assert.True(joined.IsCompletedSuccessfully);
            Assert.Equal(1, scans);
            Assert.False(first.IsCompleted);
            AssertReadingState(Assert.Single(events), 1);

            release.Set();
            await Task.WhenAll(first, repeated, joined).WaitAsync(Deadline);
            var result = Assert.IsType<GameInspection>(session.State.Result);
            Assert.Equal(1, scans);
            Assert.Equal(1, session.State.Generation);
            Assert.Equal(UiText.InspectDetected, result.Status);
            Assert.Equal("11", Detail(result, "BuildID"));
            Assert.Collection(events,
                state => AssertReadingState(state, 1),
                state => AssertPublishedState(state, 1, result));
        }
        finally
        {
            release.Set();
            await first.WaitAsync(Deadline);
        }
    }

    [Fact]
    public async Task RepeatedRequestsAfterCompletionReuseNothingAndAdvanceGeneration()
    {
        var library = Library("A", "11");
        var archivePath = Zip("map.zip", (Lua, FirstBody));
        var original = await File.ReadAllBytesAsync(archivePath);
        var scans = 0;
        var session = Preview(() =>
        {
            Interlocked.Increment(ref scans);
            return [library];
        });
        await session.CheckAsync(GameRoot(library), force: true).WaitAsync(Deadline);
        var initial = session.State;
        var before = Assert.IsType<GameInspection>(initial.Result);
        Assert.Equal(UiText.InspectDetected, before.Status);
        Assert.Equal("11", Detail(before, "BuildID"));
        Assert.Equal(1, scans);
        var oldReport = await session.Archives.ReadAsync(archivePath, initial.Generation, CancellationToken.None).WaitAsync(Deadline);
        Assert.True(oldReport.Complete);
        Assert.Equal(Digest(original), oldReport.Sha256);

        await session.CheckAsync().WaitAsync(Deadline);
        Assert.Same(initial, session.State);
        Assert.Equal(1, scans);

        await session.CheckAsync(force: true).WaitAsync(Deadline);
        var refreshed = session.State;
        var after = Assert.IsType<GameInspection>(refreshed.Result);
        Assert.Equal(initial.Generation + 1, refreshed.Generation);
        Assert.NotSame(before, after);
        Assert.Equal(UiText.InspectDetected, after.Status);
        Assert.Equal("11", Detail(after, "BuildID"));
        Assert.Equal(before.Selected, after.Selected);
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(ExecutableDigest(before), ExecutableDigest(after));
        Assert.Empty(refreshed.History);
        Assert.Equal(2, scans);
        Assert.Same(refreshed, session.State);

        var newReport = await session.Archives.ReadAsync(archivePath, refreshed.Generation, CancellationToken.None).WaitAsync(Deadline);
        Assert.True(newReport.Complete);
        Assert.NotEqual(oldReport.Id, newReport.Id);
        Assert.Equal(oldReport.Sha256, newReport.Sha256);
        Assert.Equal(original.LongLength, newReport.SourceBytes);
        Assert.Equal(Lua, Assert.Single(newReport.Lines).Destination);
        Assert.Same(refreshed, session.State);
    }
}
