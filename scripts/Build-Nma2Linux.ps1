#Requires -Version 7.2
[CmdletBinding()]
param(
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts/linux'),
    [string] $ToolDirectory = (Join-Path $PSScriptRoot '../artifacts/linux-inputs'),
    [string] $DataDirectory,
    [string] $NativeDirectory,
    [string] $Python = 'python3',
    [switch] $Offline,
    [switch] $Test,
    [ValidateRange(1, 32)] [int] $Jobs = 2
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath "$PSScriptRoot/..").Path
$target = 'x86_64-unknown-linux-gnu'
if (!$IsLinux -and (!$NativeDirectory -or $Test)) {
    throw 'Use a Linux x64 host for tests and AppImage. Cross-publishing the ZIP requires -NativeDirectory.'
}
if ($IsLinux -and [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw 'Native packaging requires Linux x64.'
}
function Invoke-LinuxBuild([string] $Tool, [string[]] $Arguments) {
    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Tool failed ($LASTEXITCODE)" }
}
function New-LinuxBuildFolder([string] $Path) {
    $dir = [IO.Path]::GetFullPath($Path, (Get-Location).Path)
    [IO.Directory]::CreateDirectory($dir) | Out-Null
    return $dir
}
$work = New-LinuxBuildFolder $OutputDirectory
if (Get-ChildItem -LiteralPath $work -Force) { throw "Select an empty output directory: $work" }
$tools = New-LinuxBuildFolder $ToolDirectory
if ($DataDirectory) { $DataDirectory = (Resolve-Path -LiteralPath $DataDirectory).Path }
if ($NativeDirectory) { $NativeDirectory = (Resolve-Path -LiteralPath $NativeDirectory).Path }
$extractor = Join-Path $work 'extractor'
$publish = Join-Path $work 'publish'
$packages = Join-Path $work 'packages'
$version = ([xml][IO.File]::ReadAllText("$root/Directory.Build.props")).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
. "$PSScriptRoot/BuildInputs.ps1"

$oldEpoch = $env:SOURCE_DATE_EPOCH
$oldTarget = $env:CARGO_TARGET_DIR
$oldFlags = $env:CARGO_ENCODED_RUSTFLAGS
Push-Location -LiteralPath $root
try {
    if (!(Test-Path -LiteralPath 'extern/SMAPI/src/SMAPI.Toolkit')) {
        if ($Offline) { throw 'Missing extern/SMAPI submodule in offline build.' }
        Invoke-LinuxBuild git @('submodule', 'update', '--init', '--depth', '1', '--', 'extern/SMAPI')
    }
    $expectedSmapi = ([xml][IO.File]::ReadAllText("$root/Directory.Build.props")).SelectSingleNode('/Project/PropertyGroup/Nma2SmapiRevision').InnerText
    $smapi = git -C extern/SMAPI rev-parse HEAD
    if ($LASTEXITCODE -or $smapi -cne $expectedSmapi) { throw "Expected SMAPI $expectedSmapi, found $smapi." }
    $revision = git rev-parse HEAD
    if ($LASTEXITCODE -or "$revision" -cnotmatch '^[0-9a-f]{40}$') { throw 'Missing Git revision' }
    if (git status --porcelain --untracked-files=normal) { $revision += ' + local changes' }
    if (!$env:SOURCE_DATE_EPOCH) { $env:SOURCE_DATE_EPOCH = git log -1 --format=%ct }
    if ($env:SOURCE_DATE_EPOCH -cnotmatch '^[1-9][0-9]{8,9}$') { throw 'Invalid SOURCE_DATE_EPOCH' }
    $timestamp = [DateTimeOffset]::FromUnixTimeSeconds([long] $env:SOURCE_DATE_EPOCH).UtcDateTime.ToString('o')

    & "$PSScriptRoot/Get-Nma2LinuxInputs.ps1" -Directory $tools -Offline:$Offline
    $pack = @('scripts/package-linux.py', $tools, $extractor)
    Invoke-LinuxBuild $Python $pack
    & ./scripts/Test-Nma2Resources.ps1
    & ./scripts/Test-Nma2Translations.ps1
    $data = ([xml][IO.File]::ReadAllText("$root/data/BuildInputs.props")).Project.PropertyGroup
    $inputs = @(
        Get-Nma2BuildData 'NexusMods.Networking.NexusWebApi' 'games.json' $data.GamesJsonInput $data.GamesJsonSha256 $DataDirectory $Offline.IsPresent
        Get-Nma2BuildData 'NexusMods.Games.FileHashes' 'games_hashes_db.zip' $data.HashesDatabaseInput $data.HashesDatabaseSha256 $DataDirectory $Offline.IsPresent
    )
    if (!$NativeDirectory) {
        $env:CARGO_TARGET_DIR = "$root/native/nma2-engine/target"
        $homeDir = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $HOME '.cargo' }
        $env:CARGO_ENCODED_RUSTFLAGS = @("--remap-path-prefix=$root=/nma2", "--remap-path-prefix=$homeDir=/cargo") -join [char]31
        $cargo = @('--manifest-path', 'native/nma2-engine/Cargo.toml', '--locked', '-j', "$Jobs")
        if ($Offline) { $cargo += '--offline' }
        if ($Test) {
            Invoke-LinuxBuild cargo @('fmt', '--manifest-path', 'native/nma2-engine/Cargo.toml', '--all', '--', '--check')
            Invoke-LinuxBuild cargo (@('test') + $cargo)
            Invoke-LinuxBuild cargo (@('clippy', '--all-targets') + $cargo + @('--', '-D', 'warnings'))
        }
        Invoke-LinuxBuild cargo (@('build', '--release') + $cargo)
        $NativeDirectory = "$env:CARGO_TARGET_DIR/release"
    }
    $options = @('-r', 'linux-x64', '-p:SelfContained=true', '-p:Configuration=Release', "-m:$Jobs",
        '-v:minimal', "-p:Nma2ExtractorDirectory=$extractor", "-p:Nma2BuildTimestamp=$timestamp",
        '-p:Nma2WorkerName=nma2-engine', "-p:Nma2Worker=$NativeDirectory/nma2-engine",
        '-p:Nma2MatcherName=libnma2_match.so', "-p:Nma2Matcher=$NativeDirectory/libnma2_match.so",
        '-p:Nma2Distribution=Archive')
    $source = 'https://api.nuget.org/v3/index.json'
    if ($Offline) {
        $source = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }
        $options += @('-p:Nma2Offline=true', '-p:UsedAvaloniaProducts=')
    }
    Invoke-LinuxBuild dotnet @('build', 'tools/Nma2.Symbols/Nma2.Symbols.csproj', '-c', 'Release',
        '--source', $source, '-p:PublishReadyToRun=false', "-m:$Jobs", '-v:quiet')
    $options += "-p:Nma2SymbolTool=$root/tools/Nma2.Symbols/bin/Release/net10.0/Nma2.Symbols.dll"
    if ($Test) {
        $session = "$PSScriptRoot/linux-tests/session.sh"
        $accountTests = 'tests/Networking/NexusMods.Networking.NexusWebApi.Tests/NexusMods.Networking.NexusWebApi.Tests.csproj'
        $suites = [ordered]@{
            'tests/NexusMods.Features.Updates.Tests/NexusMods.Features.Updates.Tests.csproj' = 'BrowserArchiveTests|PipeExchangeTests|PreviewWorkerStreamingTests|ReleaseBundleTests|ExternalProfilePreviewTests|CompanionReviewTests|ReleaseStagingTests|ExternalArchiveMatchTests|ExternalOriginConflictTests|CompanionReachabilityTests'
            'tests/NexusMods.UI.Tests/NexusMods.UI.Tests.csproj' = 'SelfTestStartupTests|NmaImportTests|NmaImportWindowTests|ImportSearchTests|NexusAccountTests|ArchiveReviewTests|ChunkedStreamLifetimeTests|RuntimeDependencyLifetimeTests|ProcessOwnershipTests|LegacyResourceLifetimeTests|SubscriptionCloseTests|ReviewWorkerTests|ApplicationReleaseTests|ReleaseVariantTests|NxmPreferencesTests|LocalizedSizeTests|SizeSearchTests|TextFilter_ShouldMatchPartialSizeText|UpdateCheckerTests|SupportExportTests|SupportReportTests|DownloadRecoveryTests|ReleaseJourneyTests|ButtonTemplateTests|NavigationViewTests|ColumnCellTests|TreeGridLifetimeTests|ActiveGridTests|CollectionActivationTests|CollectionContentsTests|CollectionVersionTests|CollectionManifestTests|ThemeScopeTests|ScopedViewStylesTests|RowToggleTests|CollectionMenuLifetimeTests|.CollectionRemovalTests.|CollectionRemovalUiTests|LiveQueryLifetimeTests|WorkspaceOrientationTests|RowStyleTests|CleanupRevalidationTests|UnrelatedCleanupTests|SyncTreeSnapshotTests|HashSnapshotTests|JobObservationTests|PictogramTests|LibraryMenuTests|LocalThumbnailTests|ArtworkRevisionTests|.PreviewCollectionRemovalTests.|.PreviewCollectionSourceTests.|.PreviewDescriptorReferenceTests.|.PreviewPatchOwnerTests.|.PreviewRemovalBoundaryTests.|.PreviewRemovalRaceTests.|.PreviewReservationBoundaryTests.|PreviewConfirmationTests|PreviewVersionRowTests|PreviewUpdateBoundaryTests|PreviewUpdateLookupTests|PreviewActivationGuardTests|PreviewArchiveGuardTests|PreviewCommandGuardTests|PreviewRelationGuardTests|PreviewSharedArchiveGuardTests|PreviewStoreGuardTests|PreviewOwnerChangeTests|PreviewArchiveTransactionTests|PreviewIndirectLinkTests|PreviewMutationGuardTests|PreviewSavedProfileGuardTests|GameCardArtworkLifetimeTests|GameCardCommandTests|GameCardOwnerTests|GameCardPresentationTests|GameCardVersionTests|GameCardSharingTests|ArchiveCheckReviewTests|ArchiveCheckCodesTests|ArchiveCheckExportTests|ArchiveCheckReportTests|ArchiveOperationPrivacyTests|ArchiveCoverDecoderTests|GameArchiveSnapshotTests|GameArchivePanelTests|GameInspectionCardTests|.ArchiveContinuityTests.|.ArchiveHintTests.|.ArchiveReentryTests.|.ArchiveRetargetTests.|.ContrastRegressionTests.|.DescriptorIsolationTests.|.DescriptorReservationTests.|.DescriptorRestoreTests.|.GamesDoubleScaleTests.|.GamesModelResetTests.|.UndoRefusalReasonTests.|.UndoRegressionTests.'
            'tests/NexusMods.Library.Tests/NexusMods.Library.Tests.csproj' = 'DownloadsServiceTests'
            'tests/Games/NexusMods.Games.REEngine.Tests/NexusMods.Games.REEngine.Tests.csproj' = 'NexusMods.Games.REEngine.Tests'
            'tests/NexusMods.DataModel.Tests/NexusMods.DataModel.Tests.csproj' = 'SynchronizerRuleTests|ApplyProtectionTests|ApplyResolutionTests|DependencyCommandOrderTests|DependencyQueryContractTests|ApplyPreparationTests|FragmentVerificationTests|ApplyRecoveryTests|ChangedGameOriginalTests'
            'tests/NexusMods.DataModel.SchemaVersions.Tests/NexusMods.DataModel.SchemaVersions.Tests.csproj' = 'DatabaseOpenTests|FutureSchemaTests|LibraryBackupTests|DamagedStoreTests|PortableSnapshotTests'
            'tests/Networking/NexusMods.Networking.HttpDownloader.Tests/NexusMods.Networking.HttpDownloader.Tests.csproj' = 'DownloadDestinationTests|DownloadPublicationTests|PartialContentMetadataTests'
            $accountTests = 'AccountStorageTests|OAuthTests|NXMModUrlTests'
        }
        foreach ($project in $suites.Keys) {
            $filter = (($suites[$project] -split '\|') | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
            $report = [IO.Path]::GetFileNameWithoutExtension($project) + '.trx'
            Invoke-LinuxBuild dotnet (@('restore', $project, '--source', $source) + $options)
            $testOptions = $options
            if ($project -eq $accountTests) {
                $testOptions += "-p:CustomAfterMicrosoftCommonTargets=$PSScriptRoot/linux-tests/Probe.targets"
            }
            Invoke-LinuxBuild bash (@($session, 'dotnet', 'test', $project, '--no-restore', '--filter', $filter,
                '--logger', "trx;LogFileName=$report", '--results-directory', "$work/tests") + $testOptions)
            $counters = ([xml][IO.File]::ReadAllText("$work/tests/$report")).TestRun.ResultSummary.Counters
            if (!$counters -or [int]$counters.passed -lt 1 -or $counters.total -ne $counters.passed) {
                throw "Incomplete Linux suite $project"
            }
            & "$PSScriptRoot/Test-Nma2TestRun.ps1" -Report "$work/tests/$report" -Filter $filter
        }
        Invoke-LinuxBuild bash (@($session, '--keyring', 'dotnet', 'test', $accountTests,
            '--no-restore', '--no-build', '--filter', 'FullyQualifiedName~LinuxKeyringProbe',
            '--logger', 'trx;LogFileName=keyring.trx', '--results-directory', "$work/tests") + $options)
        $keyring = ([xml][IO.File]::ReadAllText("$work/tests/keyring.trx")).TestRun.ResultSummary.Counters
        if (!$keyring -or [int]$keyring.passed -ne 1 -or $keyring.total -ne $keyring.passed) {
            throw "The Linux Secret Service check did not pass"
        }
        & "$PSScriptRoot/Test-Nma2TestRun.ps1" -Report "$work/tests/keyring.trx" -Filter 'FullyQualifiedName~LinuxKeyringProbe'
        & "$PSScriptRoot/Test-Nma2RunManifest.ps1" -Directory "$work/tests" -Platform linux
    }
    $app = 'src/NexusMods.App/NexusMods.App.csproj'
    Invoke-LinuxBuild dotnet (@('restore', $app, '--source', $source) + $options)
    Invoke-LinuxBuild dotnet (@('publish', $app, '--no-restore', '-o', $publish, '-p:Deterministic=true',
        '-p:CopyOutputSymbolsToPublishDirectory=false', '-p:ContinuousIntegrationBuild=true',
        '-p:PublishDocumentationFiles=false') + $options)
    # The portable data folder is named NMA2. Keep the extensionless Linux
    # apphost out of that path while retaining NMA2.dll as the entry assembly.
    Rename-Item -LiteralPath "$publish/NMA2" -NewName 'nma2-app'
    foreach ($file in @('LICENSE.md', 'NOTICE', 'docs/nma2/README-ru.txt', 'docs/nma2/OAuth-ru.txt', 'docs/nma2/BACKUP.md',
                          'src/NexusMods.App.UI/Assets/NMA2.svg', 'docs/nma2/Linux.md')) {
        Copy-Item -LiteralPath $file -Destination $publish
    }
    & ./scripts/Write-Nma2Notices.ps1 -Destination $publish -HostTriple $target
    @("NMA2 $version linux-x64", "Source $revision", "SOURCE_DATE_EPOCH $env:SOURCE_DATE_EPOCH",
        ".NET SDK $(dotnet --version)", "Target $target", '', 'SHA-256 of the embedded data files') +
        $inputs | Set-Content -LiteralPath "$publish/BUILD-DATA.txt" -Encoding utf8
    & "$PSScriptRoot/Test-Nma2CatalogAssembly.ps1" -Directory $publish -IncludeInstallers
    Invoke-LinuxBuild $Python ($pack + @('--publish', $publish, '--output', $packages, '--version', $version, '--jobs', "$Jobs"))
} finally {
    $env:SOURCE_DATE_EPOCH = $oldEpoch
    $env:CARGO_TARGET_DIR = $oldTarget
    $env:CARGO_ENCODED_RUSTFLAGS = $oldFlags
    Pop-Location
}
