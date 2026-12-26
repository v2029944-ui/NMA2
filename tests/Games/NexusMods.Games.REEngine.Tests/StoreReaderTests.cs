using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed partial class StoreReaderTests : IDisposable
{
    private readonly DirectoryInfo _sandbox = Directory.CreateTempSubdirectory("re-store-");

    private string Library(string name)
    {
        var library = _sandbox.CreateSubdirectory(name);
        library.CreateSubdirectory(Path.Join("steamapps", "common", "Example"));
        return library.FullName;
    }

    private static string Index(string root) => Path.Join(root, "steamapps", "libraryfolders.vdf");

    private static string Manifest(string root) => Path.Join(root, "steamapps", "appmanifest_42.acf");

    private static string Escape(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal);

    private static string State(string extra = "", string folder = "Example", string app = "42", string? flags = "4")
    {
        var status = flags == null ? "" : $"\"StateFlags\" \"{flags}\"";
        return $$"""
            "AppState"
            {
                "appid" "{{app}}"
                "installdir" "{{Escape(folder)}}"
                {{status}}
                {{extra}}
            }
            """;
    }

    private static async Task RejectAsync(string root, ReEvidenceStatus expected)
    {
        var scan = await ReSteamReader.ReadAsync(42, [root]);
        Assert.Empty(scan.Candidates);
        Assert.Equal(expected, Assert.Single(scan.Problems));
    }

    [Fact]
    public async Task ReadsOnlyTheRequestedAppAcrossBothIndexFormatsAndExplicitLibraries()
    {
        var primary = Library("Launcher");
        var current = Library("Библиотека");
        var old = Library("Legacy");
        var direct = Library("External");
        var excluded = Library("Not-listed");
        var index = $$"""
            // Both shapes occur in library folder lists.
            "LibraryFolders" {
                "TimeNextStatsReport" "0"
                "0" { "path" "{{Escape(primary)}}" }
                "1" { "path" "{{Escape(current)}}" "apps" { "99" "321" } }
                "2" "{{Escape(old)}}"
            }
            """;
        await File.WriteAllTextAsync(Index(primary), index, new UTF8Encoding(true));
        await File.WriteAllTextAsync(Index(current), "\"libraryfolders\" { \"3\" \"" + Escape(excluded) + "\" }");
        await File.WriteAllTextAsync(Path.Join(primary, "steamapps", "appmanifest_99.acf"), State());
        var metadata = State("""
            "buildid" "123"
            "TargetBuildID" "456"
            "LastOwner" "ignored"
            "UserConfig" { "buildid" "999" "installdir" "elsewhere" }
            "InstalledDepots" {
                "5" { "manifest" "18446744073709551614" }
                "17" { "size" "555" "Manifest" "77" }
            }
            """);
        foreach (var root in new[] { current, old, direct, excluded })
            await File.WriteAllTextAsync(Manifest(root), metadata);

        var scan = await ReSteamReader.ReadAsync(42, [primary, direct, primary + Path.DirectorySeparatorChar]);
        Assert.Empty(scan.Problems);
        var expected = new[] { current, old, direct }.Select(root => Path.Join(root, "steamapps", "common", "Example"));
        Assert.Equal(expected.Order(StringComparer.Ordinal), scan.Candidates.Select(c => c.Root));
        foreach (var candidate in scan.Candidates)
        {
            Assert.Equal(ReEvidenceStatus.Observed, candidate.Status);
            Assert.Equal(42u, candidate.AppId);
            Assert.Equal(123u, candidate.BuildId);
            Assert.Equal(new ulong[] { 77, 18_446_744_073_709_551_614 }, candidate.DepotManifests.ToArray());
        }
        Assert.Equal(metadata, await File.ReadAllTextAsync(Manifest(current)));
        Assert.Equal(index, await File.ReadAllTextAsync(Index(primary)));
    }

    [Fact]
    public async Task ADepotOrPlannedBuildDoesNotReplaceARegularBuildNumber()
    {
        var root = Library("Single");
        await File.WriteAllTextAsync(Manifest(root), State("""
            "TargetBuildID" "111"
            "InstalledDepots" { "22" { "manifest" "99" } }
            """));
        var scan = await ReSteamReader.ReadAsync(42, [root, root]);
        Assert.Empty(scan.Problems);
        var candidate = Assert.Single(scan.Candidates);
        Assert.Null(candidate.BuildId);
        Assert.Equal(99UL, Assert.Single(candidate.DepotManifests));
        Assert.Equal(ReEvidenceStatus.Observed, candidate.Status);
    }

    [Fact]
    public async Task MissingIncompleteOrUpdatingInstallsDoNotAcquireTrustOnRescan()
    {
        var root = Library("Incomplete");
        await RejectAsync(root, ReEvidenceStatus.Missing);
        foreach (var state in new string?[] { null, "0", "2", "6", "36", "68", "260" })
        {
            await File.WriteAllTextAsync(Manifest(root), State(flags: state));
            var scan = await ReSteamReader.ReadAsync(42, [root]);
            Assert.Equal(ReEvidenceStatus.Unverified, Assert.Single(scan.Candidates).Status);
        }
        await File.WriteAllTextAsync(Manifest(root), State());
        Assert.Equal(ReEvidenceStatus.Observed, Assert.Single((await ReSteamReader.ReadAsync(42, [root])).Candidates).Status);
        await File.WriteAllTextAsync(Manifest(root), State(folder: "Replaced"));
        await RejectAsync(root, ReEvidenceStatus.Missing);
    }

    [Fact]
    public async Task ForeignOrDuplicateIdentityCannotSelectAnInstallation()
    {
        var root = Library("Conflicts");
        await File.WriteAllTextAsync(Manifest(root), State(app: "43"));
        await RejectAsync(root, ReEvidenceStatus.Foreign);
        string[] conflicts =
        [
            "\"APPID\" \"43\"",
            "\"installDir\" \"Other\"",
            "\"buildid\" \"10\" \"BuildID\" \"11\"",
            "\"StateFlags\" \"4\"",
            "\"InstalledDepots\" { \"1\" { \"manifest\" \"7\" \"MANIFEST\" \"8\" } }",
            "\"InstalledDepots\" { \"1\" { \"manifest\" \"7\" } \"01\" { \"manifest\" \"8\" } }",
        ];
        foreach (var conflict in conflicts)
        {
            await File.WriteAllTextAsync(Manifest(root), State(conflict));
            await RejectAsync(root, ReEvidenceStatus.Conflicting);
        }
    }

    [Fact]
    public async Task AConflictingIndexDoesNotPublishTheFirstPathBeforeTheError()
    {
        var root = Library("Primary");
        var secondary = Library("Secondary");
        var path = Escape(secondary);
        await File.WriteAllTextAsync(Manifest(secondary), State());
        await File.WriteAllTextAsync(Index(root), $$"""
            "libraryfolders" { "1" "{{path}}" "01" { "path" "{{Escape(root)}}" } }
            """);
        await RejectAsync(root, ReEvidenceStatus.Conflicting);
        await File.WriteAllTextAsync(Index(root), $$"""
            "libraryfolders" { "0" { "path" "{{path}}" "PATH" "{{Escape(root)}}" } }
            """);
        await RejectAsync(root, ReEvidenceStatus.Conflicting);
        await File.WriteAllTextAsync(Index(root), "\"libraryfolders\" { \"0\" { \"path\" {} } }");
        await RejectAsync(root, ReEvidenceStatus.Unreadable);
    }

    [Fact]
    public async Task MalformedOrTruncatedRecordsFailWithoutHidingOtherLibraries()
    {
        var root = Library("Damaged");
        string[] invalid =
        [
            State()[..^1], State() + " \"other\" {}", "#base \"other.acf\"\n" + State(),
            "\"AppState\" { \"appid\" \"42\" }", State("\"buildid\" {}"),
            State("\"buildid\" \"0\""), State("\"buildid\" \"4294967296\""),
            State(app: "-42"), State(flags: "four"), State("\"InstalledDepots\" \"77\""),
            State("\"InstalledDepots\" { \"1\" { \"size\" \"4\" } }"),
            State("\"InstalledDepots\" { \"1\" { \"manifest\" \"18446744073709551616\" } }"),
        ];
        foreach (var text in invalid)
        {
            await File.WriteAllTextAsync(Manifest(root), text);
            await RejectAsync(root, ReEvidenceStatus.Unreadable);
        }
        await File.WriteAllBytesAsync(Manifest(root), [0xFF, 0xFE, 0x00]);
        var second = Library("Healthy");
        await File.WriteAllTextAsync(Manifest(second), State());
        var scan = await ReSteamReader.ReadAsync(42, [root, second]);
        Assert.Equal(ReEvidenceStatus.Unreadable, Assert.Single(scan.Problems));
        Assert.Equal(Path.Join(second, "steamapps", "common", "Example"), Assert.Single(scan.Candidates).Root);
    }

    [Fact]
    public async Task UnsafeLibraryAndInstallNamesAreRejectedBeforeUse()
    {
        var root = Library("Names");
        await RejectAsync("relative-root", ReEvidenceStatus.UnsafePath);
        await File.WriteAllTextAsync(Index(root), "\"libraryfolders\" { \"1\" \"../nested\" }");
        await RejectAsync(root, ReEvidenceStatus.UnsafePath);
        File.Delete(Index(root));
        foreach (var name in new[] { "../Example", @"..\Example", "sub/Example", ".", "C:Example", "con.txt", "X. ", "x:stream" })
        {
            await File.WriteAllTextAsync(Manifest(root), State(folder: name));
            await RejectAsync(root, ReEvidenceStatus.UnsafePath);
        }
    }

    [Fact]
    public async Task ALinkedManifestCannotProvideAnInstallation()
    {
        var root = Library("Links");
        var original = Path.Join(_sandbox.FullName, "isolated.acf");
        var contents = State();
        await File.WriteAllTextAsync(original, contents);
        if (OperatingSystem.IsWindows())
            Assert.NotEqual(0, CreateHardLinkW(Manifest(root), original, 0));
        else
            File.CreateSymbolicLink(Manifest(root), original);

        await RejectAsync(root, ReEvidenceStatus.UnsafePath);
        Assert.Equal(contents, await File.ReadAllTextAsync(original));
    }

    [Fact]
    public async Task IndexAndManifestSizeBudgetsAreIndependentAndInclusive()
    {
        var root = Library("Budgets");
        var maxIndex = "\"libraryfolders\" {}".PadRight(1024 * 1024);
        var maxManifest = State().PadRight(512 * 1024);
        await File.WriteAllTextAsync(Index(root), maxIndex);
        await File.WriteAllTextAsync(Manifest(root), maxManifest);
        var allowed = await ReSteamReader.ReadAsync(42, [root]);
        Assert.Empty(allowed.Problems);
        Assert.Equal(ReEvidenceStatus.Observed, Assert.Single(allowed.Candidates).Status);
        await File.WriteAllTextAsync(Manifest(root), maxManifest + " ");
        await RejectAsync(root, ReEvidenceStatus.TooLarge);
        File.Delete(Manifest(root));
        await File.WriteAllTextAsync(Index(root), maxIndex + " ");
        await RejectAsync(root, ReEvidenceStatus.TooLarge);
    }

    [Fact]
    public async Task UnknownObjectsStillObeyDepthTokenAndFieldLimits()
    {
        var root = Library("Depth");
        static string Nested(int levels) => string.Concat(Enumerable.Repeat("\"opaque\" { ", levels)) + new string('}', levels);
        await File.WriteAllTextAsync(Manifest(root), State(Nested(15) + " \"data\" \"" + new string('a', 16_384) + "\""));
        var allowed = await ReSteamReader.ReadAsync(42, [root]);
        Assert.Equal(ReEvidenceStatus.Observed, Assert.Single(allowed.Candidates).Status);

        var fields = string.Concat(Enumerable.Range(1, 32_765).Select(i => $"\"{i}\" \"v\" "));
        foreach (var extra in new[] { Nested(16), "\"data\" \"" + new string('a', 16_385) + "\"", "\"opaque\" { " + fields + " }" })
        {
            await File.WriteAllTextAsync(Manifest(root), State(extra));
            await RejectAsync(root, ReEvidenceStatus.TooLarge);
        }
    }

    [Fact]
    public async Task InvalidRequestsAndCancellationDoNotPoisonTheNextScan()
    {
        var root = Library("Requests");
        await File.WriteAllTextAsync(Manifest(root), State());
        var invalid = await ReSteamReader.ReadAsync(0, [root]);
        Assert.Empty(invalid.Candidates);
        Assert.Equal(ReEvidenceStatus.Unspecified, Assert.Single(invalid.Problems));
        var oversized = await ReSteamReader.ReadAsync(42, Enumerable.Repeat(root, 65).ToArray());
        Assert.Empty(oversized.Candidates);
        Assert.Equal(ReEvidenceStatus.TooLarge, Assert.Single(oversized.Problems));
        using var source = new CancellationTokenSource();
        source.Cancel();
        var canceled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReSteamReader.ReadAsync(42, [root], source.Token));
        Assert.Equal(source.Token, canceled.CancellationToken);
        var result = await ReSteamReader.ReadAsync(42, [root]);
        Assert.Empty(result.Problems);
        Assert.Equal(ReEvidenceStatus.Observed, Assert.Single(result.Candidates).Status);
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial int CreateHardLinkW(string link, string existing, nint attributes);

    public void Dispose() => _sandbox.Delete(recursive: true);
}
