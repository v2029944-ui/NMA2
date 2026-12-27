using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using NexusMods.Abstractions.Games;
using NexusMods.Games.DragonsDogma2;
using NexusMods.Sdk.Localization;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class DragonArchiveEnvironmentTests : IDisposable
{
    private const string Script = "reframework/autorun/Map.lua";
    private const string Game = "SyntheticGame";
    private const string Payload = "-- inert sample";
    private const string Image = "inert cover bytes";
    private const string ModVersion = "99.5";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private readonly DirectoryInfo _sandbox = Directory.CreateTempSubdirectory("dd2-repeat-");
    private readonly string _archive;
    private readonly byte[] _original;
    private readonly HashSet<Guid> _reads = [];
    private ArchiveCover? _previousCover;

    public DragonArchiveEnvironmentTests()
    {
        _archive = Path.Join(_sandbox.FullName, "map.zip");
        using (var zip = ZipFile.Open(_archive, ZipArchiveMode.Create))
        {
            Add("modinfo.ini", $"name=Map\nversion={ModVersion}\nscreenshot=cover.png");
            Add("cover.png", Image);
            Add(Script, Payload);

            void Add(string entry, string value)
            {
                using var stream = zip.CreateEntry(entry, CompressionLevel.NoCompression).Open();
                stream.Write(Encoding.UTF8.GetBytes(value));
            }
        }

        _original = File.ReadAllBytes(_archive);
    }

    public void Dispose() => _sandbox.Delete(recursive: true);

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
        var directory = _sandbox.CreateSubdirectory(name).FullName;
        CreateLayout(GameRoot(directory), name);
        WriteManifest(directory, build);
        return directory;
    }

    private static DragonsDogma2Preview Preview(Func<IReadOnlyList<string>> roots) =>
        new(DragonsDogma2Game.ReadOnlyPreview, roots);

    private static string Detail(GameInspection result, string key) =>
        Assert.Single(result.Details, fact => fact.Name == key).Value;

    private static string Digest(GameInspection result) =>
        Assert.Single(result.Fingerprints, fact => fact.Name == "DD2.exe").Value;

    private async Task<GameInspection> InspectAsync(DragonsDogma2Preview session, string? root = null)
    {
        var generation = session.State.Generation + 1;
        await session.CheckAsync(root, force: true).WaitAsync(Deadline);
        var current = session.State;
        Assert.Equal(generation, current.Generation);
        Assert.False(current.Reading);
        Assert.Null(current.Message);
        var result = Assert.IsType<GameInspection>(current.Result);
        Assert.Equal(new[] { "Lua", "PAK", "Lua + PAK" }, result.Capabilities.Select(c => c.Name));
        Assert.All(result.Capabilities, c => Assert.Equal(
            result.Selected is null ? UiText.InspectUnverified : UiText.InspectLoaderMissing, c.Value));

        var files = Entries();
        var report = await session.Archives.ReadAsync(_archive, generation, CancellationToken.None).WaitAsync(Deadline);
        Assert.True(report.Complete);
        Assert.True(_reads.Add(report.Id));
        Assert.Equal(3, report.DeclaredCount);
        Assert.Equal(ModVersion, report.Version);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(_original)), report.Sha256);
        var script = Assert.Single(report.Lines, line => line.Name == Script);
        Assert.Equal(Script, script.Destination);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Payload))), script.Sha256);
        Assert.DoesNotContain(report.Lines, line => line.Destination is not null && Path.IsPathRooted(line.Destination));
        var cover = Assert.IsType<ArchiveCover>(report.Cover);
        Assert.NotSame(_previousCover, cover);
        _previousCover = cover;
        Assert.Equal(Encoding.UTF8.GetBytes(Image), (await cover.ReadAsync(CancellationToken.None).WaitAsync(Deadline)).ToArray());
        Assert.Same(current, session.State);
        Assert.Equal(_original, await File.ReadAllBytesAsync(_archive));
        Assert.Equal(files, Entries());
        return result;

        string[] Entries() => Directory.EnumerateFileSystemEntries(_sandbox.FullName, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(_sandbox.FullName, path)).Order(StringComparer.Ordinal).ToArray();
    }

    [Theory]
    [InlineData("Editor")]
    [InlineData("Empty")]
    [InlineData("Renamed")]
    [InlineData("ExecutableOnly")]
    public async Task IncompleteManualRootsAllowOnlyRelativeInspection(string example)
    {
        var root = _sandbox.CreateSubdirectory("candidate").FullName;
        if (example == "Editor") File.WriteAllText(Path.Join(root, "DD2CC.exe"), "editor");
        if (example == "Renamed") File.WriteAllText(Executable(root), "renamed data");
        if (example == "ExecutableOnly")
        {
            var installed = GameRoot(Library("reference", "13"));
            File.Copy(Executable(installed), Executable(root));
        }

        var result = await InspectAsync(Preview(() => []), root);
        Assert.Equal(UiText.InspectMissingFile, result.Status);
        Assert.Equal(UiText.InspectNoStore, Detail(result, "Steam AppID"));
        if (example == "ExecutableOnly")
            Assert.Equal(Convert.ToHexString(SHA256.HashData("reference"u8)), Digest(result));
    }

    [Theory]
    [InlineData("Missing")]
    [InlineData("Busy")]
    [InlineData("Denied")]
    [InlineData("Unreadable")]
    public async Task RestoredAccessNeedsANewInspectionAndDoesNotReuseOldStoreEvidence(string condition)
    {
        var library = Library("first", "11");
        var exe = Executable(GameRoot(library));
        var deny = false;
        var session = Preview(() => deny ? throw new UnauthorizedAccessException() : [library]);
        var initial = await InspectAsync(session);
        Assert.Equal(UiText.InspectDetected, initial.Status);
        Assert.Equal("11", Detail(initial, "BuildID"));

        if (condition == "Missing") File.Delete(exe);
        if (condition == "Unreadable") File.WriteAllBytes(Manifest(library), [0xFF, 0xFE, 0x00]);
        deny = condition == "Denied";
        using (condition == "Busy" ? File.Open(exe, FileMode.Open, FileAccess.ReadWrite, FileShare.None) : null)
        {
            var unavailable = await InspectAsync(session);
            Assert.Equal(initial.Selected, unavailable.Selected);
            if (condition is "Missing" or "Busy")
            {
                Assert.Equal(condition == "Missing" ? UiText.InspectMissingFile : UiText.InspectBusy, unavailable.Status);
                Assert.DoesNotContain(unavailable.Fingerprints, fact => fact.Name == "DD2.exe");
            }
            else
            {
                Assert.Equal(UiText.InspectNoStore, unavailable.Status);
                Assert.Equal(condition == "Denied" ? UiText.InspectDenied : UiText.InspectUnreadable, Detail(unavailable, "Steam"));
                Assert.Equal(UiText.InspectNoValue, Detail(unavailable, "BuildID"));
            }
        }

        deny = false;
        if (condition == "Missing") File.WriteAllText(exe, "first");
        WriteManifest(library, "12");
        var restored = await InspectAsync(session);
        Assert.Equal(UiText.InspectDetected, restored.Status);
        Assert.Equal("12", Detail(restored, "BuildID"));
        Assert.Equal(Digest(initial), Digest(restored));
        Assert.Equal(3, _reads.Count);
    }

    [Fact]
    public async Task PackageAndSidecarVersionsDoNotStandInForStoreOrBuildEvidence()
    {
        var root = _sandbox.CreateSubdirectory("manual").FullName;
        CreateLayout(root, "unversioned game");
        File.WriteAllText(Path.Join(root, "profile-version.txt"), "77.0");
        var session = Preview(() => []);
        var initial = await InspectAsync(session, root);
        File.WriteAllText(Path.Join(root, "profile-version.txt"), ModVersion);
        var current = await InspectAsync(session);
        foreach (var result in new[] { initial, current })
        {
            Assert.Equal(UiText.InspectNoStore, result.Status);
            Assert.Equal(UiText.InspectNoVersion, result.Version);
            Assert.True(result.IsVersionMissing);
            Assert.Equal(UiText.InspectNoValue, Detail(result, "BuildID"));
            Assert.Equal(UiText.InspectNoStore, Detail(result, "Steam AppID"));
        }
    }

    [Fact]
    public async Task TwoLibrariesRetainOnlyTheExplicitSessionChoiceWhenSearchOrderReverses()
    {
        var first = Library("A", "11");
        var second = Library("B", "22");
        string[] roots = [first, second];
        var session = Preview(() => roots);
        var ambiguous = await InspectAsync(session);
        Assert.Equal(UiText.InspectChoose, ambiguous.Status);
        Assert.Null(ambiguous.Selected);
        Assert.Equal(2, ambiguous.Candidates.Length);
        var choice = await InspectAsync(session, GameRoot(second));
        Assert.Equal("22", Detail(choice, "BuildID"));
        Assert.Equal(UiText.InspectDetected, choice.Status);
        roots = [second, first];
        var retained = await InspectAsync(session);
        Assert.Equal(choice.Selected, retained.Selected);
        Assert.Equal("22", Detail(retained, "BuildID"));
        Assert.Equal(Digest(choice), Digest(retained));

        var fresh = await InspectAsync(Preview(() => roots));
        Assert.Null(fresh.Selected);
        Assert.Equal(UiText.InspectChoose, fresh.Status);
        Assert.Equal(2, fresh.Candidates.Length);
    }

    [Fact]
    public async Task MovingReplacingAndUpdatingARootRevokesThePreviousReadEvenIfItFinishesLast()
    {
        var library = Library("A", "11");
        var root = GameRoot(library);
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var scans = 0;
        var session = Preview(() =>
        {
            if (Interlocked.Increment(ref scans) == 2)
            {
                pending.SetResult();
                if (!release.Wait(Deadline)) throw new TimeoutException();
            }

            return [library];
        });
        var original = await InspectAsync(session);
        Assert.Equal(UiText.InspectDetected, original.Status);
        var stale = session.CheckAsync(force: true);
        try
        {
            await pending.Task.WaitAsync(Deadline);
            Assert.True(session.State.Reading);
            Assert.Null(session.State.Result);
            Assert.Empty(session.State.History);

            Directory.Move(root, root + "-moved");
            CreateLayout(root, "B");
            var changed = await InspectAsync(session);
            Assert.Null(changed.Selected);
            Assert.Equal(UiText.InspectChanged, changed.Status);
            var repeated = await InspectAsync(session);
            Assert.Null(repeated.Selected);
            Assert.Equal(UiText.InspectChanged, repeated.Status);
        }
        finally
        {
            release.Set();
            await stale.WaitAsync(Deadline);
        }

        Assert.Equal(4, session.State.Generation);
        Assert.Null(session.State.Result!.Selected);
        Assert.Equal(UiText.InspectChanged, session.State.Result.Status);
        var selected = await InspectAsync(session, root);
        Assert.Equal(UiText.InspectDetected, selected.Status);
        Assert.NotEqual(Digest(original), Digest(selected));
        Assert.Equal("11", Detail(selected, "BuildID"));

        WriteManifest(library, "33");
        var exe = Executable(root);
        var timestamp = File.GetLastWriteTimeUtc(exe);
        File.WriteAllText(exe, "C");
        File.SetLastWriteTimeUtc(exe, timestamp);
        var updated = await InspectAsync(session);
        Assert.Equal("33", Detail(updated, "BuildID"));
        Assert.Equal(selected.Selected, updated.Selected);
        Assert.Equal(Convert.ToHexString(SHA256.HashData("C"u8)), Digest(updated));
        Assert.NotEqual(Digest(selected), Digest(updated));
        Assert.Equal(6, scans);
        Assert.Equal(5, _reads.Count);
    }
}
