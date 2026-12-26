using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed partial class EnvironmentProbeTests : IDisposable
{
    private static readonly ReInstallDefinition Definition = new("example", "1", 42, "engine.exe", ["build.id"], ["adapter.dll"])
    {
        LayoutFiles = ["content/base.pack"],
    };

    private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("re-observation-");

    private string CreateInstallation(string name)
    {
        var root = _temp.CreateSubdirectory(name).FullName;
        Directory.CreateDirectory(Path.Combine(root, "content"));
        File.WriteAllBytes(Path.Combine(root, "engine.exe"), PortableImage());
        File.WriteAllBytes(Path.Combine(root, "build.id"), "sample"u8.ToArray());
        File.WriteAllBytes(Path.Combine(root, "adapter.dll"), PortableImage());
        File.WriteAllBytes(Path.Combine(root, "content", "base.pack"), [11, 22, 33]);
        return root;
    }

    private static ReSteamCandidate Store(string root) => new(root, 42, 73, [12, 11]);

    private static Task<ReDiscoveryReport> Inspect(ReDiscoveryRequest request) =>
        ReEnvironmentProbe.InspectAsync(Definition, request);

    [Fact]
    public async Task ReadsVersionAndDigestAsDataAndInspectsLargeLayoutFilesByMetadataOnly()
    {
        var root = CreateInstallation("Синтетическая игра");
        var report = await Inspect(new ReDiscoveryRequest([Store(root)], Generation: 9));
        Assert.Equal(9L, report.Generation);
        Assert.Equal(ReEvidenceStatus.Observed, report.SelectionStatus);
        var installation = Assert.Single(report.Candidates);
        Assert.Same(installation, report.Selected);
        Assert.NotNull(installation.Selection);
        Assert.Equal(installation.Selection.Path, installation.Root);
        Assert.NotNull(installation.Steam);
        Assert.Equal(42u, installation.Steam.AppId);
        Assert.Equal(73u, installation.Steam.BuildId);
        Assert.Equal(new ulong[] { 11, 12 }, installation.Steam.DepotManifests.ToArray());
        Assert.Equal("1.2.3.4", installation.Executable.Version);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(PortableImage())), installation.Executable.Sha256);
        Assert.Equal("1.2.3.4", Assert.Single(installation.Loaders).Version);
        Assert.Equal(Convert.ToHexString(SHA256.HashData("sample"u8)), Assert.Single(installation.RequiredFiles).Sha256);
        var layout = Assert.Single(installation.LayoutFiles);
        Assert.Equal(ReEvidenceStatus.Observed, layout.Status);
        Assert.Equal(3L, layout.Length);
        Assert.NotNull(layout.Identity);
        Assert.Null(layout.Sha256);
        Assert.Null(layout.Version);
        Assert.Equal(ReEvidenceStatus.NoRecord, installation.InstallationStatus);
        Assert.False(installation.Decisions.Lua.IsCompatible);
        Assert.False(installation.Decisions.Pak.IsCompatible);
        Assert.False(installation.Decisions.Mixed.IsCompatible);
    }

    [Fact]
    public async Task CanonicalAliasesAndRepeatedManualInputResolveToOneDirectory()
    {
        var root = CreateInstallation("Repeated installation");
        var alias = OperatingSystem.IsWindows() ? ShortPath(root).ToUpperInvariant() : root;
        var first = await Inspect(new ReDiscoveryRequest([Store(root), Store(alias)], root + Path.DirectorySeparatorChar));
        var second = await Inspect(new ReDiscoveryRequest([Store(alias), Store(root)], alias));
        var selected = Assert.Single(first.Candidates);
        Assert.Same(first.Selected, selected);
        Assert.Same(second.Selected, Assert.Single(second.Candidates));
        Assert.NotNull(selected.Selection);
        Assert.Equal(selected.Selection, second.Selected!.Selection);
        Assert.Equal(ReEvidenceStatus.NoRecord, second.Selected.InstallationStatus);
    }

    [Fact]
    public async Task AmbiguousRootsNeedAnExplicitChoiceBeforeFileReadsAndStickToItOnlyForThatSession()
    {
        var first = Store(CreateInstallation("First"));
        var second = Store(CreateInstallation("Second"));
        var ambiguous = await Inspect(new ReDiscoveryRequest([first, second]));
        Assert.Equal(ReEvidenceStatus.Ambiguous, ambiguous.SelectionStatus);
        Assert.Null(ambiguous.Selected);
        Assert.Equal(2, ambiguous.Candidates.Length);
        Assert.All(ambiguous.Candidates, item => Assert.Null(item.Executable.Sha256));

        var choice = await Inspect(new ReDiscoveryRequest([first, second], second.Root));
        Assert.NotNull(choice.Selected);
        Assert.NotNull(choice.Selected.Selection);
        var reordered = await Inspect(new ReDiscoveryRequest([second, first], PreviousSelection: choice.Selected.Selection));
        Assert.Equal(choice.Selected.Selection, reordered.Selected?.Selection);
        Assert.NotNull(reordered.Selected!.Executable.Sha256);
        Assert.Null((await Inspect(new ReDiscoveryRequest([second, first]))).Selected);
    }

    [Fact]
    public async Task ReplacingASelectedDirectoryRequiresAnotherChoiceEvenAtTheSamePath()
    {
        var root = CreateInstallation("Original");
        var first = await Inspect(new ReDiscoveryRequest([Store(root)]));
        Assert.NotNull(first.Selected);
        var old = first.Selected.Selection;
        Assert.NotNull(old);
        var moved = Path.GetFullPath(Path.Combine(_temp.FullName, "Moved"));
        Assert.Equal(_temp.FullName, Path.GetDirectoryName(root));
        Assert.Equal(_temp.FullName, Path.GetDirectoryName(moved));
        Directory.Move(root, moved);
        CreateInstallation("Original");
        var report = await Inspect(new ReDiscoveryRequest([Store(moved), Store(root)], PreviousSelection: old));
        Assert.Equal(ReEvidenceStatus.Changed, report.SelectionStatus);
        Assert.Null(report.Selected);
        Assert.All(report.Candidates, item => Assert.Null(item.Executable.Sha256));
        var confirmed = await Inspect(new ReDiscoveryRequest([Store(root)]));
        Assert.NotNull(confirmed.Selected?.Selection);
        Assert.NotEqual(old.Identity, confirmed.Selected.Selection.Identity);
    }

    [Fact]
    public async Task MissingGameAndManualFolderWithoutSteamRemainUnverified()
    {
        var root = CreateInstallation("Standalone");
        var missing = await Inspect(new ReDiscoveryRequest([], Path.Combine(root, "absent")));
        Assert.Equal(ReEvidenceStatus.Missing, missing.SelectionStatus);
        Assert.Null(missing.Selected);
        var manual = await Inspect(new ReDiscoveryRequest([Store(root) with { AppId = 75 }], root));
        Assert.NotNull(manual.Selected);
        Assert.Null(manual.Selected.Steam);
        Assert.Equal(ReEvidenceStatus.Unspecified, manual.Selected.InstallationStatus);
        Assert.False(manual.Selected.Decisions.Lua.IsCompatible);

        var installation = new ReDiscoveryRequest([Store(root)]);
        File.Delete(Path.Combine(root, "adapter.dll"));
        File.Delete(Path.Combine(root, "build.id"));
        File.Delete(Path.Combine(root, "content", "base.pack"));
        var onlyExecutable = await Inspect(installation);
        Assert.Equal(ReEvidenceStatus.Missing, onlyExecutable.Selected!.InstallationStatus);
        Assert.NotNull(onlyExecutable.Selected.Executable.Sha256);
        Assert.Equal(ReEvidenceStatus.Missing, Assert.Single(onlyExecutable.Selected.Loaders).Status);
        File.Delete(Path.Combine(root, "engine.exe"));
        var empty = await Inspect(installation);
        Assert.Equal(ReEvidenceStatus.Missing, empty.Selected!.Executable.Status);
        Assert.False(empty.Selected.Decisions.Mixed.IsCompatible);
    }

    [Fact]
    public async Task ConflictingStoreMetadataCannotDependOnEnumerationOrder()
    {
        var first = Store(CreateInstallation("Conflict"));
        var second = first with { BuildId = 900 };
        var a = await Inspect(new ReDiscoveryRequest([first, second]));
        var b = await Inspect(new ReDiscoveryRequest([second, first]));
        Assert.Equal(ReEvidenceStatus.Conflicting, Assert.Single(a.Candidates).InstallationStatus);
        Assert.Equal(ReEvidenceStatus.Conflicting, Assert.Single(b.Candidates).InstallationStatus);
        Assert.Null(a.Selected!.Steam!.BuildId);
        Assert.Null(b.Selected!.Steam!.BuildId);
        var denied = await Inspect(new ReDiscoveryRequest([first with { Status = ReEvidenceStatus.AccessDenied }]));
        Assert.Equal(ReEvidenceStatus.AccessDenied, denied.Selected!.InstallationStatus);
    }

    [Fact]
    public async Task BusyFilesDoNotBecomeMissingAndAreReopenedAfterRelease()
    {
        var root = CreateInstallation("Busy");
        var request = new ReDiscoveryRequest([Store(root)]);
        using (File.Open(Path.Combine(root, "engine.exe"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var busy = await Inspect(request);
            Assert.Equal(ReEvidenceStatus.Busy, busy.Selected!.Executable.Status);
            Assert.Equal(ReEvidenceStatus.Busy, busy.Selected.InstallationStatus);
            Assert.Null(busy.Selected.Executable.Sha256);
        }

        var recovered = await Inspect(request);
        Assert.Equal(ReEvidenceStatus.Observed, recovered.Selected!.Executable.Status);
        Assert.Equal(ReEvidenceStatus.NoRecord, recovered.Selected.InstallationStatus);
    }

    [Fact]
    public async Task EmptyMissingAndWrongTypeLayoutMarkersHaveDistinctOutcomes()
    {
        var root = CreateInstallation("Layout");
        var store = Store(root);
        var request = new ReDiscoveryRequest([store]);
        var marker = Path.Combine(root, "content", "base.pack");
        File.WriteAllBytes(marker, []);
        Assert.Equal(ReEvidenceStatus.Unverified, (await Inspect(request)).Selected!.InstallationStatus);
        File.Delete(marker);
        Assert.Equal(ReEvidenceStatus.Missing, (await Inspect(request)).Selected!.InstallationStatus);
        Directory.CreateDirectory(marker);
        Assert.Equal(ReEvidenceStatus.UnsafePath, (await Inspect(request)).Selected!.InstallationStatus);
        File.WriteAllBytes(Path.Combine(root, "empty"), []);
        var malformed = await ReEnvironmentProbe.InspectAsync(Definition with { LayoutFiles = ["content/../empty"] }, request);
        Assert.Equal(ReEvidenceStatus.UnsafePath, malformed.SelectionStatus);
        Assert.Empty(malformed.Candidates);
    }

    [Fact]
    public async Task PhysicalAliasesOfFilesAndUnsafeRootsCannotSupplyEvidence()
    {
        var root = CreateInstallation("Aliased");
        var source = Path.Combine(_temp.FullName, "unrelated");
        var target = Path.Combine(root, "adapter.dll");
        File.WriteAllBytes(source, [1, 2, 3, 4]);
        File.Delete(target);
        if (OperatingSystem.IsWindows()) Assert.NotEqual(0, CreateHardLinkW(target, source, 0));
        else File.CreateSymbolicLink(target, source);
        var linked = await Inspect(new ReDiscoveryRequest([Store(root)]));
        var loader = Assert.Single(linked.Selected!.Loaders);
        Assert.Equal(ReEvidenceStatus.UnsafePath, loader.Status);
        Assert.Null(loader.Sha256);
        Assert.False(linked.Selected.Decisions.Lua.IsCompatible);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(source));

        foreach (var path in new[] { "relative", Path.Combine(root, "..", "Aliased"), root + ":stream", @"\\host\folder" })
        {
            var unsafeRoot = await Inspect(new ReDiscoveryRequest([], path));
            Assert.Equal(ReEvidenceStatus.UnsafePath, unsafeRoot.SelectionStatus);
            Assert.Null(unsafeRoot.Selected);
        }
    }

    [Fact]
    public async Task ReplacingLoaderBytesWithPreservedLengthAndTimeCannotReuseAStaleFingerprint()
    {
        var root = CreateInstallation("Version");
        var request = new ReDiscoveryRequest([Store(root)]);
        var loader = Path.Combine(root, "adapter.dll");
        var time = File.GetLastWriteTimeUtc(loader);
        var original = Assert.Single((await Inspect(request)).Selected!.Loaders);
        var bytes = PortableImage();
        bytes[700] ^= 0xFF;
        File.WriteAllBytes(loader, bytes);
        File.SetLastWriteTimeUtc(loader, time);
        var updated = Assert.Single((await Inspect(request)).Selected!.Loaders);
        Assert.Equal(original.Version, updated.Version);
        Assert.NotEqual(original.Sha256, updated.Sha256);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), updated.Sha256);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(60), uint.MaxValue);
        File.WriteAllBytes(loader, bytes);
        var malformed = Assert.Single((await Inspect(request)).Selected!.Loaders);
        Assert.Null(malformed.Version);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), malformed.Sha256);
    }

    [Fact]
    public async Task LimitsRejectTheEntireSearchAndCancellationIsCooperative()
    {
        var store = Store(CreateInstallation("Limits"));
        var atLimit = await Inspect(new ReDiscoveryRequest(Enumerable.Repeat(store, 64).ToImmutableArray()));
        Assert.Equal(ReEvidenceStatus.Observed, atLimit.SelectionStatus);
        Assert.Single(atLimit.Candidates);
        var excessive = await Inspect(new ReDiscoveryRequest(Enumerable.Repeat(store, 65).ToImmutableArray()));
        Assert.Equal(ReEvidenceStatus.TooLarge, excessive.SelectionStatus);
        Assert.Empty(excessive.Candidates);
        var files = Enumerable.Range(1, 30).Select(value => $"item{value}").ToImmutableArray();
        var request = new ReDiscoveryRequest([store]);
        var tooMany = await ReEnvironmentProbe.InspectAsync(Definition with { LayoutFiles = files }, request);
        Assert.Equal(ReEvidenceStatus.TooLarge, tooMany.SelectionStatus);
        Assert.Empty(tooMany.Candidates);
        var duplicate = await ReEnvironmentProbe.InspectAsync(Definition with { LayoutFiles = ["BUILD.ID"] }, request);
        Assert.Equal(ReEvidenceStatus.Conflicting, duplicate.SelectionStatus);
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ReEnvironmentProbe.InspectAsync(Definition, request, stopped.Token));
    }

    // Minimal, non-executable test bytes with a PE32+ resource directory and VS_FIXEDFILEINFO.
    private static byte[] PortableImage()
    {
        var data = new byte[1024];
        void Write16(int address, ushort value) => BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(address), value);
        void Write32(int address, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(address), value);

        Write16(0, 0x5A4D);
        Write32(60, 128);
        Write32(128, 0x4550);
        Write16(134, 1);
        Write16(148, 240);
        Write16(152, 0x20B);
        Write32(260, 16);
        Write32(280, 0x2000);
        Write32(284, 512);
        Write32(404, 0x2000);
        Write32(408, 512);
        Write32(412, 512);
        Write16(526, 1);
        Write32(528, 16);
        Write32(532, 0x80000020);
        Write16(558, 1);
        Write32(560, 1);
        Write32(564, 0x80000040);
        Write16(590, 1);
        Write32(592, 1033);
        Write32(596, 96);
        Write32(608, 0x2080);
        Write32(612, 92);
        Write16(640, 92);
        Write16(642, 52);
        Encoding.Unicode.GetBytes("VS_VERSION_INFO\0").CopyTo(data, 646);
        Write32(680, 0xFEEF04BD);
        Write32(688, 0x00010002);
        Write32(692, 0x00030004);
        return data;
    }

    private static unsafe string ShortPath(string path)
    {
        var buffer = new char[32768];
        fixed (char* value = buffer)
        {
            var length = GetShortPathNameW(path, value, (uint)buffer.Length);
            Assert.InRange(length, 1u, (uint)buffer.Length - 1);
            return new string(buffer, 0, (int)length);
        }
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial uint GetShortPathNameW(string source, char* target, uint length);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CreateHardLinkW(string newPath, string existingPath, nint securityAttributes);

    public void Dispose()
    {
        _temp.Refresh();
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        Assert.Equal(parent, _temp.Parent?.FullName);
        Assert.StartsWith("re-observation-", _temp.Name);
        Assert.False(_temp.Attributes.HasFlag(FileAttributes.ReparsePoint));
        _temp.Delete(recursive: true);
    }
}
