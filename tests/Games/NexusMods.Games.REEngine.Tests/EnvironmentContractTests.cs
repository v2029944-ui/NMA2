using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class EnvironmentContractTests
{
    private static readonly string ExecutableHash = new('A', 64);
    private static readonly string ContentHash = new('B', 64);
    private static readonly string LoaderHash = new('C', 64);
    private static readonly ReInstallDefinition Definition = new("sample", "rules-1", 17, "game.exe", ["body.bin"], ["loader.dll"]);
    private static readonly ReRootSelection Root = new("root", new RePhysicalObject("volume", "directory"));
    private static readonly ReSteamCandidate Steam = new("root", 17, 28, [45, 67]);
    private static readonly ReFileEvidence Executable = File("game.exe", ExecutableHash, "1");
    private static readonly ReFileEvidence Content = File("body.bin", ContentHash, "2");
    private static readonly ReFileEvidence Loader = File("loader.dll", LoaderHash, "3");
    private static readonly RePakMode Mode = new("enabled", "extras", "container", new string('D', 64));
    private static readonly ReInstallationEvidence Observed = new(
        "root", ReEvidenceStatus.Observed, Root, Steam, Executable, [Content], [Loader], Mode);
    private static readonly ReBuildReference Build = new(
        "sample", "rules-1", 17, new ReFileFingerprint("game.exe", ExecutableHash, "1"),
        [new ReFileFingerprint("body.bin", ContentHash)], 28, [67, 45]);
    private static readonly ReCompatibilityRecord Lua = new(
        "script", 1, new DateOnly(2025, 3, 16), ReCapabilityKind.Lua, Build,
        [new ReFileFingerprint("loader.dll", LoaderHash, "3")]);
    private static readonly ReCompatibilityRecord Pak = Lua with { Id = "resource", Kind = ReCapabilityKind.Pak, PakMode = Mode };
    private static readonly ReCompatibilityRecord Mixed = Pak with { Id = "combined", Kind = ReCapabilityKind.Mixed };

    private static ReFileEvidence File(string path, string digest, string version) =>
        new(path, ReEvidenceStatus.Observed, digest, version, new RePhysicalObject("volume", path));

    private static ReInstallationReport Evaluate(ReInstallationEvidence evidence) =>
        ReCompatibility.Assess(Definition, evidence, [Lua, Pak, Mixed]);

    [Fact]
    public void EmptyReferencesPreserveReadEvidenceWithoutGrantingCompatibility()
    {
        var result = ReCompatibility.Assess(Definition, Observed);
        var request = new ReDiscoveryRequest([Steam], Root.Path, Root, 8);
        var timestamp = DateTimeOffset.UnixEpoch;
        var report = new ReDiscoveryReport(request.Generation, timestamp, [result], result, ReEvidenceStatus.Observed);

        Assert.Equal(8L, report.Generation);
        Assert.Equal(timestamp, report.ObservedAt);
        Assert.Equal(ReEvidenceStatus.Observed, report.SelectionStatus);
        Assert.Same(result, Assert.Single(report.Candidates));
        Assert.Same(result, report.Selected);
        Assert.Equal(request.ManualRoot, result.Root);
        Assert.Equal(request.PreviousSelection, result.Selection);
        Assert.Equal(Assert.Single(request.SteamCandidates), result.Steam);
        Assert.Equal(Executable, result.Executable);
        Assert.Equal(Content, Assert.Single(result.RequiredFiles));
        Assert.Equal(Loader, Assert.Single(result.Loaders));
        Assert.Equal("sample", result.GameKey);
        Assert.Equal("rules-1", result.RulesVersion);
        Assert.Equal(ReEvidenceStatus.NoRecord, result.InstallationStatus);
        var unavailable = new ReCapabilityDecision(ReCapabilityStatus.Unverified, ReEvidenceStatus.NoRecord);
        Assert.Equal(new ReCapabilityDecisions(unavailable, unavailable, unavailable), result.Decisions);
    }

    [Fact]
    public void MissingStoreWrongAppOrChangedRootPreventsRecognition()
    {
        Assert.Equal(ReEvidenceStatus.Unspecified, Evaluate(Observed with { Steam = null }).InstallationStatus);
        Assert.Equal(ReEvidenceStatus.Conflicting, Evaluate(Observed with { Steam = Steam with { AppId = 22 } }).InstallationStatus);
        Assert.Equal(ReEvidenceStatus.Conflicting, Evaluate(Observed with { Steam = Steam with { Root = "other" } }).InstallationStatus);
        Assert.Equal(ReEvidenceStatus.Changed, Evaluate(Observed with { Root = "other" }).InstallationStatus);
        Assert.Equal(ReEvidenceStatus.Unspecified, Evaluate(Observed with { Selection = null }).InstallationStatus);
        Assert.Equal(ReEvidenceStatus.Conflicting, Evaluate(Observed with { RootStatus = ReEvidenceStatus.Verified }).InstallationStatus);
        Assert.False(Evaluate(Observed with { Steam = null }).Decisions.Lua.IsCompatible);
    }

    [Fact]
    public void CopiesOfAnExecutableAndAliasesCannotSubstituteForIndependentContent()
    {
        Assert.Equal(ReEvidenceStatus.Unspecified, Evaluate(Observed with { RequiredFiles = [] }).InstallationStatus);
        var alias = Content with { Identity = Executable.Identity };
        Assert.Equal(ReEvidenceStatus.Conflicting, Evaluate(Observed with { RequiredFiles = [alias] }).InstallationStatus);
        var changed = Content with { Sha256 = ExecutableHash };
        Assert.Equal(ReEvidenceStatus.UnknownBuild, Evaluate(Observed with { RequiredFiles = [changed] }).InstallationStatus);
        Assert.Equal(ReEvidenceStatus.Unverified, Evaluate(Observed with { Executable = Executable with { Sha256 = "A" } }).InstallationStatus);
        Assert.Equal(ReEvidenceStatus.Unverified, Evaluate(Observed with { RequiredFiles = [Content with { Sha256 = new string('X', 64) }] }).InstallationStatus);
        var absent = Content with { Status = ReEvidenceStatus.Missing };
        Assert.Equal(ReEvidenceStatus.Missing, Evaluate(Observed with { RequiredFiles = [absent] }).InstallationStatus);
    }

    [Fact]
    public void StoreBuildAndDepotManifestRequirementsAreIndependent()
    {
        var valid = Evaluate(Observed);
        Assert.Equal(ReEvidenceStatus.Verified, valid.InstallationStatus);
        Assert.Equal(new ReCapabilityDecision(ReCapabilityStatus.Available, ReEvidenceStatus.Verified,
            "script", 1, new DateOnly(2025, 3, 16)), valid.Decisions.Lua);
        Assert.True(valid.Decisions.Pak.IsCompatible);
        Assert.True(valid.Decisions.Mixed.IsCompatible);
        var legacy = Observed with { Steam = Steam with { BuildId = null } };
        Assert.Equal(ReEvidenceStatus.UnknownBuild, Evaluate(legacy).InstallationStatus);
        var optional = Lua with { Build = Build with { BuildId = null } };
        Assert.True(ReCompatibility.Assess(Definition, legacy, [optional]).Decisions.Lua.IsCompatible);
        Assert.False(Evaluate(Observed with { Steam = Steam with { BuildId = 45 } }).Decisions.Lua.IsCompatible);
        Assert.False(Evaluate(Observed with { Steam = Steam with { DepotManifests = [45, 28] } }).Decisions.Lua.IsCompatible);
        Assert.False(ReCompatibility.Assess(Definition with { RulesVersion = "updated" }, Observed, [Lua]).Decisions.Lua.IsCompatible);
        Assert.False(ReCompatibility.Assess(Definition with { GameKey = "another" }, Observed, [Lua]).Decisions.Lua.IsCompatible);
    }

    [Fact]
    public void EachReadFailureRemainsDistinctFromAbsence()
    {
        var denied = Evaluate(Observed with { Steam = Steam with { Status = ReEvidenceStatus.AccessDenied } });
        Assert.Equal(ReEvidenceStatus.AccessDenied, denied.InstallationStatus);
        Assert.Equal(ReEvidenceStatus.AccessDenied, denied.Decisions.Pak.Reason);
        Assert.Equal(ReEvidenceStatus.Busy, Evaluate(Observed with { Executable = Executable with { Status = ReEvidenceStatus.Busy } }).InstallationStatus);
        Assert.Equal(ReEvidenceStatus.Unreadable, Evaluate(Observed with { RootStatus = ReEvidenceStatus.Unreadable }).InstallationStatus);
        var occupied = Evaluate(Observed with { Loaders = [Loader with { Status = ReEvidenceStatus.Busy }] });
        Assert.Equal(ReEvidenceStatus.Verified, occupied.InstallationStatus);
        Assert.Equal(new ReCapabilityDecision(ReCapabilityStatus.Unverified, ReEvidenceStatus.Busy), occupied.Decisions.Lua);
        var missing = Evaluate(Observed with { Loaders = [Loader with { Status = ReEvidenceStatus.Missing }] });
        Assert.Equal(new ReCapabilityDecision(ReCapabilityStatus.MissingDependency, ReEvidenceStatus.Missing), missing.Decisions.Lua);
    }

    [Fact]
    public void MatchingLoaderVersionDoesNotOverrideForeignContentsOrAlias()
    {
        var copy = Loader with { Sha256 = ContentHash };
        var foreign = Evaluate(Observed with { Loaders = [copy] });
        Assert.Equal(new ReCapabilityDecision(ReCapabilityStatus.Prohibited, ReEvidenceStatus.Foreign), foreign.Decisions.Lua);
        var unknown = Evaluate(Observed with { Loaders = [copy with { Version = "unknown" }] });
        Assert.Equal(ReEvidenceStatus.UnknownBuild, unknown.Decisions.Pak.Reason);
        var shared = Evaluate(Observed with { Loaders = [Loader with { Identity = Content.Identity }] });
        Assert.Equal(ReEvidenceStatus.Conflicting, shared.Decisions.Lua.Reason);
    }

    [Fact]
    public void BothIndependentRecordsAndAnExactModeStillRequireAnExplicitMixedRecord()
    {
        var separate = ReCompatibility.Assess(Definition, Observed, [Lua, Pak]);
        Assert.True(separate.Decisions.Lua.IsCompatible);
        Assert.True(separate.Decisions.Pak.IsCompatible);
        Assert.Equal(ReEvidenceStatus.NoRecord, separate.Decisions.Mixed.Reason);
        var missing = Evaluate(Observed with { PakMode = null });
        Assert.True(missing.Decisions.Lua.IsCompatible);
        Assert.Equal(ReEvidenceStatus.UnknownMode, missing.Decisions.Pak.Reason);
        Assert.False(missing.Decisions.Mixed.IsCompatible);
        Assert.False(Evaluate(Observed with { PakMode = Mode with { Folder = "elsewhere" } }).Decisions.Pak.IsCompatible);
        Assert.False(Evaluate(Observed with { PakMode = Mode with { Format = "new" } }).Decisions.Mixed.IsCompatible);
        Assert.False(Evaluate(Observed with { PakMode = Mode with { SourceSha256 = ExecutableHash } }).Decisions.Pak.IsCompatible);
    }

    [Fact]
    public void RevocationTakesPrecedenceAndConflictsCannotSilentlyGrantAccess()
    {
        var revoked = Pak with { Revision = 2, Revoked = true };
        var result = ReCompatibility.Assess(Definition, Observed, [Lua, Pak, Mixed, revoked]);
        Assert.True(result.Decisions.Lua.IsCompatible);
        Assert.Equal(new ReCapabilityDecision(ReCapabilityStatus.Prohibited, ReEvidenceStatus.Revoked,
            "resource", 2, new DateOnly(2025, 3, 16)), result.Decisions.Pak);
        Assert.Equal(ReEvidenceStatus.Revoked, result.Decisions.Mixed.Reason);
        Assert.False(result.Decisions.Mixed.IsCompatible);
        var duplicate = ReCompatibility.Assess(Definition, Observed, [Lua, Lua with { Revision = 3 }]);
        Assert.Equal(ReEvidenceStatus.Conflicting, duplicate.Decisions.Lua.Reason);
        Assert.False(duplicate.Decisions.Mixed.IsCompatible);
    }

    [Fact]
    public void RemovalRequiresSeparateEvidenceEvenWhenTheLoaderIsGone()
    {
        var unconfirmed = new ReRemovalEvidence(Root, Root, Content, Content);
        Assert.False(unconfirmed.MeetsRemovalConditions);
        var valid = unconfirmed with
        {
            OwnershipProven = true,
            OwnerCount = 1,
            NoBlockedOwnerExposed = true,
            Confirmed = true,
            ExclusiveLease = true,
            GameStopped = true,
            RecoveryClear = true,
        };
        Assert.True(valid.MeetsRemovalConditions);
        Assert.False((valid with { CurrentRoot = Root with { Path = "other" } }).MeetsRemovalConditions);
        Assert.False((valid with { CurrentFile = Content with { Sha256 = LoaderHash } }).MeetsRemovalConditions);
        Assert.False((valid with { CurrentFile = Content with { Identity = Loader.Identity } }).MeetsRemovalConditions);
        Assert.False((valid with { CurrentFile = Content with { Status = ReEvidenceStatus.Busy } }).MeetsRemovalConditions);
        Assert.False((valid with { OwnerCount = 2 }).MeetsRemovalConditions);
        Assert.False((valid with { OwnershipProven = false }).MeetsRemovalConditions);
        Assert.False((valid with { NoBlockedOwnerExposed = false }).MeetsRemovalConditions);
        Assert.False((valid with { Confirmed = false }).MeetsRemovalConditions);
        Assert.False((valid with { ExclusiveLease = false }).MeetsRemovalConditions);
        Assert.False((valid with { GameStopped = false }).MeetsRemovalConditions);
        Assert.False((valid with { RecoveryClear = false }).MeetsRemovalConditions);
    }
}
