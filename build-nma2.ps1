#Requires -Version 7.2
[CmdletBinding()]
param(
    [switch] $Test,
    [switch] $SkipWindowsProtection,
    [switch] $Offline,
    [switch] $Coverage,
    [switch] $Dd2Preview,
    [string] $PackageDirectory,
    [switch] $AllowDataUpdate,
    [string] $DataDirectory,
    [string] $DeslopPath,
    [ValidatePattern('\A[A-Za-z0-9_.-]{1,200}\z')] [string] $OAuthClientId,
    [string] $OutputDirectory = (Join-Path $PSScriptRoot 'artifacts/win-x64'),
    [ValidatePattern('^[0-9a-f]{40}$')] [string] $SourceRevision,
    [ValidateRange(1, 32)] [int] $Jobs = 4
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw 'This build script targets Windows x64.'
}

function Invoke-Checked([string] $Program, [string[]] $Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program failed with exit code $LASTEXITCODE" }
}

function Restore-Project([string] $Project, [string] $SelfContained = 'true') {
    $options = @('restore', $Project, '-r', 'win-x64', "-p:SelfContained=$SelfContained", '-p:Configuration=Release',
        '-v:quiet', "-m:$Jobs", '--source', $nugetSource)
    if ($Project -eq $application) { $options += $appOptions }
    Invoke-Checked 'dotnet' $options
}

function Test-Project([string] $Project, [string] $Filter, [string] $Suffix = "") {
    $suite = [IO.Path]::GetFileNameWithoutExtension($Project) + $Suffix
    Restore-Project $Project
    $options = @('test', $Project, '--filter', $Filter, '--results-directory', $testResults,
        '--logger', "trx;LogFileName=$suite.trx") + $common
    if ($Coverage) { $options += @('--collect', 'XPlat Code Coverage', '--settings', 'scripts/coverage.runsettings') }
    # Observe only the first UI suite in the two Windows jobs, in this invocation.
    $frameStart = $null
    if ($suite -ceq 'NexusMods.UI.Tests' -and $Test -and $Coverage -and
        $env:GITHUB_ACTIONS -ceq 'true' -and $env:RUNNER_OS -ceq 'Windows' -and
        $env:GITHUB_EVENT_NAME -ceq 'workflow_dispatch' -and $env:GITHUB_REPOSITORY -ceq 'v2029944-ui/NMA2' -and
        $env:GITHUB_REF -ceq 'refs/heads/feature/dd2-p0' -and $env:GITHUB_SHA -ceq $SourceRevision -and
        $env:GITHUB_RUN_ID -cmatch '^[1-9][0-9]*$' -and $env:GITHUB_RUN_ATTEMPT -cmatch '^[1-9][0-9]*$' -and
        $env:GITHUB_JOB -ceq $(if ($Dd2Preview) { 'windows-dd2' } else { 'windows' })) {
        try {
            if (!(Test-Path -LiteralPath $testResults -ErrorAction Stop)) { $frameStart = [DateTimeOffset]::UtcNow }
        } catch { $frameStart = $null }
    }
    try {
        Invoke-Checked 'dotnet' $options
    } catch {
        $rc = $LASTEXITCODE
        if ($frameStart -and $rc -ne 0 -and $_.Exception.Message -ceq "dotnet failed with exit code $rc") {
            try {
                $code = 'UNKNOWN'
                try {
                    $answer = & "$PSScriptRoot/scripts/Read-Nma2FrameFailure.ps1" $testResults $frameStart ([DateTimeOffset]::UtcNow) *>&1
                    if ($answer -is [string]) {
                        switch -CaseSensitive ($answer) {
                            'NO_REPORT' { $code = 'NO_REPORT' }
                            'GAME_CARD_FIRST_FRAME_NULL' { $code = 'GAME_CARD_FIRST_FRAME_NULL' }
                            'GAME_CARD_SECOND_FRAME_NULL' { $code = 'GAME_CARD_SECOND_FRAME_NULL' }
                        }
                    }
                } catch { $code = 'UNKNOWN' }
                [Console]::Error.WriteLine($code)
            } catch { } finally { $global:LASTEXITCODE = $rc }
        }
        throw
    }
    $trx = [xml][IO.File]::ReadAllText((Join-Path $testResults "$suite.trx"))
    $total = $trx.TestRun.ResultSummary.Counters
    if ([int]$total.passed -eq 0 -or [int]$total.passed -ne [int]$total.total) {
        throw "Incomplete tests for $suite"
    }
    & "$PSScriptRoot/scripts/Test-Nma2TestRun.ps1" -Report (Join-Path $testResults "$suite.trx") -Filter $Filter
}

if ($Dd2Preview -and !$PSBoundParameters.ContainsKey('OutputDirectory')) {
    throw 'Use a separate -OutputDirectory for the DD2 preview.'
}
if ($env:Nma2GameManifest) { throw 'Unset Nma2GameManifest. Use -Dd2Preview for the dedicated preview build.' }
$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory, $PWD.Path)
if ($Coverage -and !$Test) { throw '-Coverage requires -Test.' }
if ($PackageDirectory) {
    $PackageDirectory = [IO.Path]::GetFullPath($PackageDirectory, $PWD.Path)
    foreach ($folder in @("$OutputDirectory-framework-dependent", $PackageDirectory)) {
        if ((Test-Path -LiteralPath $folder) -and (Get-ChildItem -LiteralPath $folder -Force)) {
            throw "Choose an empty output directory ($folder)"
        }
    }
}
$version = ([xml][IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Directory.Build.props'))).SelectSingleNode('/Project/PropertyGroup/Version').InnerText
if ($DataDirectory) { $DataDirectory = (Resolve-Path -LiteralPath $DataDirectory).Path }
. (Join-Path $PSScriptRoot 'scripts/BuildInputs.ps1')
$pinFile = Join-Path $PSScriptRoot 'data/BuildInputs.props'
$data = ([xml][IO.File]::ReadAllText($pinFile)).Project.PropertyGroup
if ($AllowDataUpdate) {
    if ($Test -or $env:GITHUB_ACTIONS -eq 'true') { throw 'Update data pins separately from tests and CI.' }
    Update-Nma2DataPins $DataDirectory $pinFile
    return
}

if ((Test-Path -LiteralPath $OutputDirectory) -and
    (!(Test-Path -LiteralPath $OutputDirectory -PathType Container) -or
     (Get-ChildItem -Force -LiteralPath $OutputDirectory | Select-Object -First 1))) {
    throw 'Choose an empty -OutputDirectory. Existing application data and releases will not be overwritten.'
}

$previous = @{}
foreach ($key in @('DOTNET_ROLL_FORWARD','DOTNET_CLI_TELEMETRY_OPTOUT','DOTNET_NOLOGO','NMA2_PORTABLE',
        'NEXUS_API_KEY','NMA2_OAUTH_CLIENT_ID','VSTEST_ARTIFACTS_DIRECTORY','CARGO_TARGET_DIR','CARGO_ENCODED_RUSTFLAGS')) {
    $previous[$key] = [Environment]::GetEnvironmentVariable($key)
}

Push-Location -LiteralPath $PSScriptRoot
try {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:DOTNET_NOLOGO = '1'
    # The pinned StrawberryShake generator uses a .NET 9 tool.
    $env:DOTNET_ROLL_FORWARD = 'Major'
    $env:NMA2_PORTABLE = '1'
    # Test fixtures must never depend on credentials from a developer's environment.
    $env:NEXUS_API_KEY = $null
    $env:NMA2_OAUTH_CLIENT_ID = $null
    $env:CARGO_TARGET_DIR = Join-Path $PSScriptRoot 'native/nma2-engine/target'
    $sdk = & dotnet --version
    if ($LASTEXITCODE -ne 0 -or $sdk -notlike '10.*') { throw 'Install .NET SDK 10.' }
    $rust = & rustc --version
    [string] $hostTriple = ((& rustc -vV) -match '^host: ') -replace '^host: ', ''
    if ($hostTriple -notin @('x86_64-pc-windows-msvc', 'x86_64-pc-windows-gnu')) {
        throw "Use the Windows x64 Rust toolchain. Selected target $hostTriple"
    }
    $cargoHome = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { Join-Path $HOME '.cargo' }
    $rustOptions = @()
    if ($env:CARGO_ENCODED_RUSTFLAGS) { $rustOptions = @($env:CARGO_ENCODED_RUSTFLAGS.Split([char]31)) }
    elseif ($env:RUSTFLAGS) { $rustOptions = @($env:RUSTFLAGS -split '\s+') }
    elseif ($hostTriple -eq 'x86_64-pc-windows-gnu') {
        $rustOptions = @('-C', 'linker=rust-lld', '-C', 'linker-flavor=ld.lld', '-C', 'link-self-contained=yes')
    }
    # Raw import libraries need dlltool even when rust-lld is the linker.
    if ($hostTriple -eq 'x86_64-pc-windows-gnu' -and !($rustOptions -like '*dlltool=*')) {
        $tool = Get-Command -Name 'dlltool.exe','llvm-dlltool.exe','x86_64-w64-mingw32-dlltool.exe' -CommandType Application -ErrorAction SilentlyContinue |
            Select-Object -First 1
        if (!$tool) { throw 'For Windows GNU, add LLVM dlltool or MinGW-w64 binutils (dlltool and as) to PATH.' }
        $rustOptions += @('-C', "dlltool=$($tool.Source)")
    }
    $rustOptions += @("--remap-path-prefix=$PSScriptRoot=/nma2", "--remap-path-prefix=$cargoHome=/cargo")
    $env:CARGO_ENCODED_RUSTFLAGS = $rustOptions -join [char]31
    $nugetSource = 'https://api.nuget.org/v3/index.json'
    $manifest = 'native/nma2-engine/Cargo.toml'
    if ($DeslopPath) {
        $linter = (Get-Command $DeslopPath -CommandType Application -ErrorAction Stop).Source
        Push-Location -LiteralPath (Split-Path -Parent $manifest)
        try {
            Invoke-Checked $linter @('--version')
            foreach ($target in @('x86_64-pc-windows-gnu','x86_64-pc-windows-msvc')) {
                Invoke-Checked $linter @('--lang','rust','--target',$target)
            }
        } finally { Pop-Location }
    }
    $cargoArgs = @('--locked', '--manifest-path', $manifest, '-j', "$Jobs")
    $common = @('--no-restore','-c','Release','-r','win-x64','-p:SelfContained=true',"-m:$Jobs",'-v:minimal')
    if ($Offline) {
        $nugetSource = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget/packages' }
        $cargoArgs += '--offline'
        # Skip optional Avalonia build statistics in offline builds.
        $common += @('-p:Nma2Offline=true', '-p:UsedAvaloniaProducts=')
    }

    if (!(Test-Path -LiteralPath 'extern/SMAPI/src/SMAPI.Toolkit')) {
        if ($Offline -or !(Test-Path -LiteralPath .git)) { throw 'Missing extern/SMAPI submodule.' }
        Invoke-Checked 'git' @('submodule','update','--init','--depth','1','--','extern/SMAPI')
    }
    if (!$SourceRevision -and (Test-Path -LiteralPath .git)) {
        $SourceRevision = & git rev-parse HEAD
        if ($LASTEXITCODE) { throw 'Could not determine source revision.' }
    }
    $epoch = $env:SOURCE_DATE_EPOCH
    if (!$epoch -and (Test-Path -LiteralPath .git)) {
        $epoch = & git show -s --format=%ct HEAD
        if ($LASTEXITCODE) { throw 'Cannot determine commit timestamp.' }
    }
    if (!$epoch) {
        if ($PackageDirectory) { throw 'Set SOURCE_DATE_EPOCH when packaging a source archive without Git metadata.' }
        $epoch = [DateTimeOffset]::UtcNow.ToUnixTimeSeconds()
    }
    if ("$epoch" -cnotmatch '^[1-9][0-9]{0,11}$') { throw 'Invalid SOURCE_DATE_EPOCH.' }
    $timestamp = [DateTimeOffset]::FromUnixTimeSeconds([long]$epoch).UtcDateTime.ToString('o')
    $common += "-p:Nma2BuildTimestamp=$timestamp"
    $workTree = ''
    if (Test-Path -LiteralPath .git) {
        $changes = & git status --porcelain --untracked-files=normal
        if ($LASTEXITCODE) { throw 'Cannot determine source tree status.' }
        if ($changes) { $workTree = ' + local changes' }
    }
    if ($env:GITHUB_REF_TYPE -eq 'tag' -and ($workTree -or $env:GITHUB_REF_NAME -ne "v$version")) {
        throw 'Release tags require a clean tree and a matching version.'
    }
    if ($SourceRevision) { $common += "-p:SourceRevisionId=$SourceRevision" }
    if (!(Test-Path -LiteralPath .git)) {
        $metadata = [xml][IO.File]::ReadAllText((Join-Path $PSScriptRoot 'NuGet.Build.props'))
        $repository = $metadata.SelectSingleNode('/Project/PropertyGroup/RepositoryUrl').InnerText
        $common += @('-p:EnableSourceControlManagerQueries=false', "-p:Nma2ArchiveRepository=$repository")
    }

    & ./scripts/Test-Nma2Resources.ps1
    & ./scripts/Test-Nma2Translations.ps1
    $inputs = @(
        Get-Nma2BuildData 'NexusMods.Networking.NexusWebApi' 'games.json' $data.GamesJsonInput $data.GamesJsonSha256 $DataDirectory $Offline.IsPresent
        Get-Nma2BuildData 'NexusMods.Games.FileHashes' 'games_hashes_db.zip' $data.HashesDatabaseInput $data.HashesDatabaseSha256 $DataDirectory $Offline.IsPresent
    )
    if ($Test) {
        Invoke-Checked 'cargo' @('fmt','--manifest-path',$manifest,'--all','--','--check')
        Invoke-Checked 'cargo' (@('test') + $cargoArgs)
        Invoke-Checked 'cargo' (@('clippy','--all-targets') + $cargoArgs + @('--','-D','warnings'))
    }
    Invoke-Checked 'cargo' (@('build','--release') + $cargoArgs)

    Invoke-Checked 'dotnet' @('build', 'tools/Nma2.Symbols/Nma2.Symbols.csproj', '-c', 'Release',
        '--source', $nugetSource, '-p:PublishReadyToRun=false', "-m:$Jobs", '-v:quiet')
    $common += "-p:Nma2SymbolTool=$PSScriptRoot/tools/Nma2.Symbols/bin/Release/net10.0/Nma2.Symbols.dll"
    $application = 'src/NexusMods.App/NexusMods.App.csproj'
    # Keep the opt-in local to the application graph, including both restores.
    $appOptions = @()
    $graphMode = 'Default'
    if ($Dd2Preview) {
        $project = (Resolve-Path -LiteralPath 'src/NexusMods.Games.DragonsDogma2/NexusMods.Games.DragonsDogma2.csproj').ProviderPath
        $appOptions += "-p:Nma2GameManifest=$project"
        $graphMode = 'DD2'
    }
    if ($Test) {
        $testResults = Join-Path $PSScriptRoot "artifacts/tests/$([guid]::NewGuid().ToString('N').Substring(0,12))"
        $env:VSTEST_ARTIFACTS_DIRECTORY = $testResults
        Test-Project 'tests/NexusMods.UI.Tests/NexusMods.UI.Tests.csproj' 'FullyQualifiedName~SelfTestStartupTests|FullyQualifiedName~MainWindowActivationTests|FullyQualifiedName~NmaWindowTests|FullyQualifiedName~ArchiveReviewTests|FullyQualifiedName~ChunkedStreamLifetimeTests|FullyQualifiedName~RuntimeDependencyLifetimeTests|FullyQualifiedName~ProcessOwnershipTests|FullyQualifiedName~CollectionPatchPublicationTests|FullyQualifiedName~SubscriptionCloseTests|FullyQualifiedName~GameIndexTests|FullyQualifiedName~ConflictPriorityEditorTests|FullyQualifiedName~ReviewScaleTests|FullyQualifiedName~SearchAlignmentTests|FullyQualifiedName~ReadOnlyConflictTests|FullyQualifiedName~CollectionPatchGuardTests|FullyQualifiedName~CollectionSelectionGuardTests|FullyQualifiedName~CollectionSharedArchiveTests|FullyQualifiedName~CollectionSourceGuardTests|FullyQualifiedName~ExternalPreviewWindowTests|FullyQualifiedName~ExtenderDialogTests|FullyQualifiedName~PluginOrderDialogTests|FullyQualifiedName~BlockedOrderDialogTests|FullyQualifiedName~LegacyResourceLifetimeTests|FullyQualifiedName~CollectionRevisionReviewTests|FullyQualifiedName~CollectionRevisionBoundaryTests|FullyQualifiedName~SupportAndFocusGuardTests|FullyQualifiedName~SupportPreviewTests|FullyQualifiedName~ReviewKeyboardTests|FullyQualifiedName~ArchiveReaderParityTests|FullyQualifiedName~ArchiveDestinationTests|FullyQualifiedName~ManagerUsabilityTests|FullyQualifiedName~GameSupportTests|FullyQualifiedName~GameDiscoveryTests|FullyQualifiedName~GameManifestTests|FullyQualifiedName~.PreviewCollectionRemovalTests.|FullyQualifiedName~.PreviewCollectionSourceTests.|FullyQualifiedName~.PreviewDescriptorReferenceTests.|FullyQualifiedName~.PreviewPatchOwnerTests.|FullyQualifiedName~.PreviewRemovalBoundaryTests.|FullyQualifiedName~.PreviewRemovalRaceTests.|FullyQualifiedName~.PreviewReservationBoundaryTests.|FullyQualifiedName~PreviewConfirmationTests|FullyQualifiedName~PreviewVersionRowTests|FullyQualifiedName~PreviewUpdateBoundaryTests|FullyQualifiedName~PreviewUpdateLookupTests|FullyQualifiedName~PreviewActivationGuardTests|FullyQualifiedName~PreviewArchiveGuardTests|FullyQualifiedName~PreviewCommandGuardTests|FullyQualifiedName~PreviewRelationGuardTests|FullyQualifiedName~PreviewSharedArchiveGuardTests|FullyQualifiedName~PreviewStoreGuardTests|FullyQualifiedName~PreviewOwnerChangeTests|FullyQualifiedName~PreviewArchiveTransactionTests|FullyQualifiedName~PreviewIndirectLinkTests|FullyQualifiedName~PreviewMutationGuardTests|FullyQualifiedName~PreviewSavedProfileGuardTests|FullyQualifiedName~GameCardArtworkLifetimeTests|FullyQualifiedName~GameCardCommandTests|FullyQualifiedName~GameCardOwnerTests|FullyQualifiedName~GameCardPresentationTests|FullyQualifiedName~GameCardVersionTests|FullyQualifiedName~GameCardSharingTests|FullyQualifiedName~ArchiveCheckReviewTests|FullyQualifiedName~ArchiveCheckCodesTests|FullyQualifiedName~ArchiveCheckExportTests|FullyQualifiedName~ArchiveCheckReportTests|FullyQualifiedName~ArchiveOperationPrivacyTests|FullyQualifiedName~ArchiveCoverDecoderTests|FullyQualifiedName~GameArchiveSnapshotTests|FullyQualifiedName~GameArchivePanelTests|FullyQualifiedName~GameInspectionCardTests|FullyQualifiedName~DiagnosticViewportTests|FullyQualifiedName~SettingsViewportTests|FullyQualifiedName~PreferencesTransferTests|FullyQualifiedName~QueryShutdownTests|FullyQualifiedName~DiagnosticPageTests|FullyQualifiedName~ProviderLifecycleTests|FullyQualifiedName~InitialInstallTests|FullyQualifiedName~LibraryMenuTests|FullyQualifiedName~PictogramTests|FullyQualifiedName~ButtonTemplateTests|FullyQualifiedName~NavigationViewTests|FullyQualifiedName~ColumnCellTests|FullyQualifiedName~TreeGridLifetimeTests|FullyQualifiedName~ActiveGridTests|FullyQualifiedName~CollectionActivationTests|FullyQualifiedName~CollectionContentsTests|FullyQualifiedName~CollectionVersionTests|FullyQualifiedName~CollectionManifestTests|FullyQualifiedName~ThemeScopeTests|FullyQualifiedName~ScopedViewStylesTests|FullyQualifiedName~RowToggleTests|FullyQualifiedName~CollectionMenuLifetimeTests|FullyQualifiedName~.CollectionRemovalTests.|FullyQualifiedName~CollectionRemovalUiTests|FullyQualifiedName~LiveQueryLifetimeTests|FullyQualifiedName~WorkspaceOrientationTests|FullyQualifiedName~RowStyleTests|FullyQualifiedName~CollectionRepeatTests|FullyQualifiedName~InstallerIdentityTests|FullyQualifiedName~CollectionPageTests|FullyQualifiedName~CollectionMemberTests|FullyQualifiedName~OptionalInstallTests|FullyQualifiedName~CollectionSnapshotTests|FullyQualifiedName~CollectionPatchTests|FullyQualifiedName~VersionIndexTests|FullyQualifiedName~VersionRenameTests|FullyQualifiedName~LiveVersionTests|FullyQualifiedName~LiveOfferTests|FullyQualifiedName~HintActivationTests|FullyQualifiedName~HintReuseTests|FullyQualifiedName~HintSortTests|FullyQualifiedName~LanguageSettingsTests|FullyQualifiedName~LocalizationCatalogTests|FullyQualifiedName~LocalizedSizeTests|FullyQualifiedName~SizeSearchTests|FullyQualifiedName~TextFilter_ShouldMatchPartialSizeText|FullyQualifiedName~ReleaseNotesTests|FullyQualifiedName~ResourceAccessorTests|FullyQualifiedName~KeyboardHelpTests|FullyQualifiedName~TitleStyleTests|FullyQualifiedName~PageReplacementTests|FullyQualifiedName~TreeBranchTests|FullyQualifiedName~RowDateTests|FullyQualifiedName~CreationTimeTests|FullyQualifiedName~TableInputTests|FullyQualifiedName~TableAppendTests|FullyQualifiedName~LoadoutToggleTests|FullyQualifiedName~RowLifetimeTests|FullyQualifiedName~ApplicationReleaseTests|FullyQualifiedName~ReleaseVariantTests|FullyQualifiedName~NxmPreferencesTests|FullyQualifiedName~UpdateCheckerTests|FullyQualifiedName~SupportExportTests|FullyQualifiedName~SupportReportTests|FullyQualifiedName~UiOperationTests|FullyQualifiedName~ReviewWorkerTests|FullyQualifiedName~ArtworkCacheTests|FullyQualifiedName~ArtworkRevisionTests|FullyQualifiedName~LocalThumbnailTests'
        Test-Project 'tests/NexusMods.UI.Tests/NexusMods.UI.Tests.csproj' 'FullyQualifiedName~NmaImport|FullyQualifiedName~ImportSelectionTests|FullyQualifiedName~ImportSearchTests|FullyQualifiedName~LinkedVersionTests' '-NmaImport'
        Test-Project 'tests/NexusMods.Features.Updates.Tests/NexusMods.Features.Updates.Tests.csproj' 'FullyQualifiedName~NexusMods.Features.Updates.Tests'
        $uiTests = 'tests/NexusMods.UI.Tests/NexusMods.UI.Tests.csproj'
        Test-Project $uiTests 'FullyQualifiedName~MetadataStartupTests' '-Startup'
        Test-Project $uiTests 'FullyQualifiedName~.ArchiveSnapshotTests.|FullyQualifiedName~GridReadTests|FullyQualifiedName~GridRecoveryTests|FullyQualifiedName~GridSnapshotTests|FullyQualifiedName~NavigationSnapshotTests|FullyQualifiedName~NavigationLifetimeTests|FullyQualifiedName~ReadIndicatorTests|FullyQualifiedName~StaleVersionActionTests|FullyQualifiedName~VersionReadLifetimeTests|FullyQualifiedName~.ArchiveContinuityTests.|FullyQualifiedName~.ArchiveHintTests.|FullyQualifiedName~.ArchiveReentryTests.|FullyQualifiedName~.ArchiveRetargetTests.|FullyQualifiedName~.ContrastRegressionTests.|FullyQualifiedName~.DescriptorIsolationTests.|FullyQualifiedName~.DescriptorReservationTests.|FullyQualifiedName~.DescriptorRestoreTests.|FullyQualifiedName~.GamesDoubleScaleTests.|FullyQualifiedName~.GamesModelResetTests.|FullyQualifiedName~.UndoRefusalReasonTests.|FullyQualifiedName~.UndoRegressionTests.' '-Navigation'
        Test-Project $uiTests 'FullyQualifiedName~VersionCatalogTests|FullyQualifiedName~VersionSearchTests|FullyQualifiedName~ModArtworkTests|FullyQualifiedName~UpdateBatchTests|FullyQualifiedName~UpdateHistoryTests|FullyQualifiedName~FomodChoiceTests|FullyQualifiedName~UpdatePersistenceTests|FullyQualifiedName~UpdateQueueTests|FullyQualifiedName~NexusUpdateFlowTests|FullyQualifiedName~.ConfirmationTests.|FullyQualifiedName~UpdateRevalidationTests|FullyQualifiedName~CleanupRevalidationTests|FullyQualifiedName~UnrelatedCleanupTests|FullyQualifiedName~SyncTreeSnapshotTests|FullyQualifiedName~HashSnapshotTests|FullyQualifiedName~JobObservationTests|FullyQualifiedName~DownloadRecoveryTests|FullyQualifiedName~ReleaseJourneyTests|FullyQualifiedName~CrossSessionTests|FullyQualifiedName~CatalogLifetimeTests|FullyQualifiedName~ProfileTransferTests|FullyQualifiedName~ProfileTransferWindowTests|FullyQualifiedName~MetadataCacheTests|FullyQualifiedName~InferredVersionTests' '-Versions'
        $accounts = 'FullyQualifiedName~NexusAccountTests'
        if ($SkipWindowsProtection) {
            Write-Warning 'Run SavedCredentialsRoundTripOnlyThroughWindowsProtection separately in a user session with DPAPI.'
            $accounts += '&FullyQualifiedName!~SavedCredentialsRoundTripOnlyThroughWindowsProtection'
        }
        Test-Project $uiTests $accounts '-Accounts'
        Test-Project 'tests/Networking/NexusMods.Networking.NexusWebApi.Tests/NexusMods.Networking.NexusWebApi.Tests.csproj' 'FullyQualifiedName~AccountStorageTests|FullyQualifiedName~OAuthTests|FullyQualifiedName~NXMModUrlTests|FullyQualifiedName~IgnoreModUpdateFilterTests|FullyQualifiedName~FileUidTests|FullyQualifiedName~ModUidTests|FullyQualifiedName~LocalMappingCacheTests'
        Test-Project 'tests/NexusMods.DataModel.Tests/NexusMods.DataModel.Tests.csproj' 'FullyQualifiedName~ApplyProtectionTests|FullyQualifiedName~ApplyResolutionTests|FullyQualifiedName~DependencyCommandOrderTests|FullyQualifiedName~DependencyQueryContractTests|FullyQualifiedName~ApplyPreparationTests|FullyQualifiedName~FragmentVerificationTests|FullyQualifiedName~ApplyRecoveryTests|FullyQualifiedName~ChangedGameOriginalTests|FullyQualifiedName~LocalGameBaselineTests|FullyQualifiedName~CheckpointTests|FullyQualifiedName~DiagnosticMonitorTests|FullyQualifiedName~NmaSourceLayoutTests'
        Test-Project 'tests/NexusMods.DataModel.Tests/NexusMods.DataModel.Tests.csproj' 'FullyQualifiedName~SynchronizerRuleTests' '-Rules'
        Test-Project 'tests/NexusMods.DataModel.SchemaVersions.Tests/NexusMods.DataModel.SchemaVersions.Tests.csproj' 'FullyQualifiedName~NexusMods.DataModel.SchemaVersions.Tests'
        Test-Project 'tests/NexusMods.DataModel.Synchronizer.Tests/NexusMods.DataModel.Synchronizer.Tests.csproj' 'FullyQualifiedName~NexusMods.DataModel.Synchronizer.Tests'
        Test-Project 'tests/Games/NexusMods.Games.Larian.Tests/NexusMods.Games.Larian.Tests.csproj' 'FullyQualifiedName~NexusMods.Games.Larian.Tests'
        Test-Project 'tests/Games/NexusMods.Games.RedEngine.Tests/NexusMods.Games.RedEngine.Tests.csproj' 'FullyQualifiedName~NexusMods.Games.RedEngine.Tests'
        Test-Project 'tests/Games/NexusMods.Games.REEngine.Tests/NexusMods.Games.REEngine.Tests.csproj' 'FullyQualifiedName~NexusMods.Games.REEngine.Tests'
        Test-Project 'tests/Games/NexusMods.Games.StardewValley.Tests/NexusMods.Games.StardewValley.Tests.csproj' 'FullyQualifiedName~LocalArchiveTests|FullyQualifiedName~StardewValleySynchronizerTests'
        Test-Project 'tests/Networking/NexusMods.Networking.HttpDownloader.Tests/NexusMods.Networking.HttpDownloader.Tests.csproj' 'FullyQualifiedName~DownloadDestinationTests|FullyQualifiedName~DownloadIntegrityTests|FullyQualifiedName~CheckpointStorageTests|FullyQualifiedName~DownloadPublicationTests|FullyQualifiedName~PartialContentMetadataTests'
        Test-Project 'tests/Networking/NexusMods.Networking.ModUpdates.Tests/NexusMods.Networking.ModUpdates.Tests.csproj' 'FullyQualifiedName~GetNewerFilesSelectorTests|FullyQualifiedName~FuzzySearchTests|FullyQualifiedName~NativeUpdateMatcherTests'
        if (!$SkipWindowsProtection) {
            & "$PSScriptRoot/scripts/Test-Nma2WindowsInventory.ps1" -Directory $testResults
        }
        $backend = 'tests/NexusMods.Backend.Tests/NexusMods.Backend.Tests.csproj'
        Restore-Project $backend
        Invoke-Checked 'dotnet' (@('build', $backend) + $common)
        $backendReports = Join-Path $testResults 'tunit'
        [void][IO.Directory]::CreateDirectory($backendReports)
        $backendSuite = 0
        Push-Location -LiteralPath 'tests/NexusMods.Backend.Tests/bin/Release/net10.0/win-x64'
        try {
            foreach ($filter in @('/*/*/AtomicSettingsTests/*','/*/NexusMods.Backend.Tests.FileExtractor/*/*')) {
                $backendSuite++
                Invoke-Checked './NexusMods.Backend.Tests.exe' @('--treenode-filter', $filter,
                    '--results-directory', $backendReports, '--report-trx', '--report-trx-filename', "backend-$backendSuite.trx")
            }
        } finally { Pop-Location }
        if (!$SkipWindowsProtection) {
            & "$PSScriptRoot/scripts/Test-Nma2RunManifest.ps1" -Directory $testResults -Platform windows
        }
    }

    if ($Coverage) {
        $reports = @(Get-ChildItem -LiteralPath $testResults -Recurse -File -Filter 'coverage.cobertura.xml')
        $runs = @(Get-ChildItem -LiteralPath $testResults -File -Filter '*.trx')
        if (!$runs.Count -or $reports.Count -lt $runs.Count) { throw "Incomplete coverage in $testResults" }
        Set-Content -LiteralPath (Join-Path $PSScriptRoot 'artifacts/tests/latest-coverage.txt') -Value (Split-Path $testResults -Leaf)
        Write-Host "Coverage results in $testResults"
    }
    Restore-Project $application
    $publish = @('publish',$application,'-p:CopyOutputSymbolsToPublishDirectory=false',
        '-p:DebugType=portable','-p:DebugSymbols=true','-p:ContinuousIntegrationBuild=true',
        '-p:Deterministic=true','-p:PublishDocumentationFiles=false','-p:Nma2Distribution=Archive') + $appOptions
    function Publish-Nma2([string] $Destination, [string[]] $Options) {
        Invoke-Checked 'dotnet' ($publish + @('-o', $Destination) + $Options)
        & ./scripts/Test-Nma2Dd2Graph.ps1 -Directory $Destination -Runtime win-x64 -Mode $graphMode
        foreach ($file in @('LICENSE.md','NOTICE','docs/nma2/README-ru.txt','docs/nma2/OAuth-ru.txt','docs/nma2/BACKUP.md','src/NexusMods.App.UI/Assets/NMA2.svg','scripts/NMA2-Portable.cmd')) {
            Copy-Item -LiteralPath $file -Destination $Destination
        }
        if ($OAuthClientId) {
            # Explicit public registration only. Never copy per-user account files into a release.
            [IO.File]::WriteAllText((Join-Path $Destination 'NMA2.oauth-client.txt'), $OAuthClientId)
        }
        & ./scripts/Write-Nma2Notices.ps1 -Destination $Destination -HostTriple $hostTriple
        $label = if ($Dd2Preview) { ' (DD2 preview only)' } else { '' }
        @("NMA2 $version win-x64$label", "Source $SourceRevision$workTree", "SOURCE_DATE_EPOCH $epoch", ".NET SDK $sdk", "$rust ($hostTriple)",
            '', 'SHA-256 of the embedded data files') + $inputs | Set-Content -LiteralPath (Join-Path $Destination 'BUILD-DATA.txt') -Encoding utf8
    }

    Publish-Nma2 $OutputDirectory $common
    & ./scripts/Test-Nma2Package.ps1 -Directory $OutputDirectory -CheckEngine:$Test
    Write-Host "Ready in $OutputDirectory"
    if ($PackageDirectory) {
        $light = "$OutputDirectory-framework-dependent"
        # The .NET 10 SDK requires a self-contained host for single-file compression.
        # Preserve loose native assets in both builds and compress the ZIP instead.
        $options = $common -replace '^-p:SelfContained=true$', '-p:SelfContained=false'
        Restore-Project $application -SelfContained 'false'
        Publish-Nma2 $light $options
        $packages = @{
            Full = $OutputDirectory
            Light = $light
            Version = $version
            Distribution = $PackageDirectory
            Dd2Preview = $Dd2Preview.IsPresent
        }
        if ($SourceRevision) { $packages.SourceRevision = $SourceRevision }
        & ./scripts/New-Nma2Packages.ps1 @packages
        Write-Host "Packages in $PackageDirectory"
    }
} finally {
    Pop-Location
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
}
