#Requires -Version 7.2
[CmdletBinding()]
param(
    [switch] $Test,
    [switch] $SkipWindowsProtection,
    [switch] $Offline,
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

function Get-BuildData([string] $Project, [string] $Name, [string] $SourceUrl) {
    $directory = Join-Path $PSScriptRoot "src/$Project/obj"
    $file = Join-Path $directory $Name
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    if ($DataDirectory) {
        $source = Join-Path $DataDirectory $Name
        if (![IO.File]::Exists($source)) { throw "Missing input $source" }
        if ([IO.Path]::GetFullPath($source) -ne $file) { Copy-Item -LiteralPath $source -Destination $file }
    }
    if (![IO.File]::Exists($file)) {
        if ($Offline) { throw "Missing $Name. Supply a copy with -DataDirectory." }
        $download = "$file.$([guid]::NewGuid().ToString('N')).tmp"
        try {
            Invoke-WebRequest -Uri $SourceUrl -OutFile $download -MaximumRetryCount 2 -TimeoutSec 240
            [IO.File]::Move($download, $file)
        } finally {
            if ([IO.File]::Exists($download)) { [IO.File]::Delete($download) }
        }
    }

    if ($Name -eq 'games.json') {
        $json = [Text.Json.JsonDocument]::Parse([IO.File]::ReadAllText($file))
        try {
            if (!$json.RootElement.GetArrayLength()) { throw "Empty $Name" }
        } finally { $json.Dispose() }
    } else {
        $database = [IO.Compression.ZipFile]::OpenRead($file)
        try {
            if (!$database.GetEntry('CURRENT') -or !($database.Entries.Name -like '*.sst')) {
                throw "Invalid game file database in $Name"
            }
        } finally { $database.Dispose() }
    }
    return "$((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash)  $Name"
}

function Restore-Project([string] $Project) {
    $options = @('restore', $Project, '-r', 'win-x64', '-p:SelfContained=true', '-p:Configuration=Release',
        '-v:quiet', "-m:$Jobs", '--source', $nugetSource)
    Invoke-Checked 'dotnet' $options
}

function Test-Project([string] $Project, [string] $Filter, [string] $Suffix = "") {
    $suite = [IO.Path]::GetFileNameWithoutExtension($Project) + $Suffix
    Restore-Project $Project
    $options = @('test', $Project, '--filter', $Filter, '--results-directory', $testResults,
        '--logger', "trx;LogFileName=$suite.trx") + $common
    Invoke-Checked 'dotnet' $options
    $trx = [xml][IO.File]::ReadAllText((Join-Path $testResults "$suite.trx"))
    $total = $trx.TestRun.ResultSummary.Counters
    if ([int]$total.passed -eq 0 -or [int]$total.passed -ne [int]$total.total) {
        throw "Incomplete tests for $suite"
    }
}

$OutputDirectory = [IO.Path]::GetFullPath($OutputDirectory, $PWD.Path)
if ($DataDirectory) { $DataDirectory = (Resolve-Path -LiteralPath $DataDirectory).Path }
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
    if ($SourceRevision) { $common += "-p:SourceRevisionId=$SourceRevision" }

    & ./scripts/Test-Nma2Resources.ps1
    $inputs = @(
        Get-BuildData 'NexusMods.Networking.NexusWebApi' 'games.json' 'https://data.nexusmods.com/file/nexus-data/games.json'
        Get-BuildData 'NexusMods.Games.FileHashes' 'games_hashes_db.zip' 'https://github.com/Nexus-Mods/game-hashes/releases/latest/download/game_hashes_db.zip'
    )
    if ($Test) {
        Invoke-Checked 'cargo' @('fmt','--manifest-path',$manifest,'--all','--','--check')
        Invoke-Checked 'cargo' (@('test') + $cargoArgs)
        Invoke-Checked 'cargo' (@('clippy','--all-targets') + $cargoArgs + @('--','-D','warnings'))
    }
    Invoke-Checked 'cargo' (@('build','--release') + $cargoArgs)

    $application = 'src/NexusMods.App/NexusMods.App.csproj'
    if ($Test) {
        $testResults = Join-Path $PSScriptRoot "artifacts/tests/$([guid]::NewGuid().ToString('N').Substring(0,12))"
        $env:VSTEST_ARTIFACTS_DIRECTORY = $testResults
        Test-Project 'tests/NexusMods.UI.Tests/NexusMods.UI.Tests.csproj' 'FullyQualifiedName~NmaWindowTests|FullyQualifiedName~ArchiveReviewTests|FullyQualifiedName~ManagerUsabilityTests|FullyQualifiedName~GameSupportTests'
        Test-Project 'tests/NexusMods.UI.Tests/NexusMods.UI.Tests.csproj' 'FullyQualifiedName~NmaImport' '-NmaImport'
        $uiTests = 'tests/NexusMods.UI.Tests/NexusMods.UI.Tests.csproj'
        Test-Project $uiTests 'FullyQualifiedName~VersionCatalogTests|FullyQualifiedName~ModArtworkTests|FullyQualifiedName~UpdateBatchTests|FullyQualifiedName~UpdateHistoryTests|FullyQualifiedName~FomodChoiceTests|FullyQualifiedName~UpdatePersistenceTests|FullyQualifiedName~UpdateQueueTests|FullyQualifiedName~NexusUpdateFlowTests' '-Versions'
        $accounts = 'FullyQualifiedName~NexusAccountTests'
        if ($SkipWindowsProtection) {
            Write-Warning 'Run SavedCredentialsRoundTripOnlyThroughWindowsProtection separately in a user session with DPAPI.'
            $accounts += '&FullyQualifiedName!~SavedCredentialsRoundTripOnlyThroughWindowsProtection'
        }
        Test-Project $uiTests $accounts '-Accounts'
        Test-Project 'tests/Networking/NexusMods.Networking.NexusWebApi.Tests/NexusMods.Networking.NexusWebApi.Tests.csproj' 'FullyQualifiedName~OAuthTests|FullyQualifiedName~NXMModUrlTests|FullyQualifiedName~IgnoreModUpdateFilterTests|FullyQualifiedName~FileUidTests|FullyQualifiedName~ModUidTests|FullyQualifiedName~LocalMappingCacheTests'
        Test-Project 'tests/NexusMods.DataModel.Tests/NexusMods.DataModel.Tests.csproj' 'FullyQualifiedName~LocalGameBaselineTests|FullyQualifiedName~CheckpointTests'
        Test-Project 'tests/NexusMods.DataModel.SchemaVersions.Tests/NexusMods.DataModel.SchemaVersions.Tests.csproj' 'FullyQualifiedName~NexusMods.DataModel.SchemaVersions.Tests'
        Test-Project 'tests/NexusMods.DataModel.Synchronizer.Tests/NexusMods.DataModel.Synchronizer.Tests.csproj' 'FullyQualifiedName~NexusMods.DataModel.Synchronizer.Tests'
        Test-Project 'tests/Games/NexusMods.Games.Larian.Tests/NexusMods.Games.Larian.Tests.csproj' 'FullyQualifiedName~NexusMods.Games.Larian.Tests'
        Test-Project 'tests/Games/NexusMods.Games.RedEngine.Tests/NexusMods.Games.RedEngine.Tests.csproj' 'FullyQualifiedName~NexusMods.Games.RedEngine.Tests'
        Test-Project 'tests/Games/NexusMods.Games.StardewValley.Tests/NexusMods.Games.StardewValley.Tests.csproj' 'FullyQualifiedName~LocalArchiveTests|FullyQualifiedName~StardewValleySynchronizerTests'
        Test-Project 'tests/Networking/NexusMods.Networking.HttpDownloader.Tests/NexusMods.Networking.HttpDownloader.Tests.csproj' 'FullyQualifiedName~DownloadIntegrityTests'
        Test-Project 'tests/Networking/NexusMods.Networking.ModUpdates.Tests/NexusMods.Networking.ModUpdates.Tests.csproj' 'FullyQualifiedName~GetNewerFilesSelectorTests|FullyQualifiedName~FuzzySearchTests|FullyQualifiedName~NativeUpdateMatcherTests'
        $backend = 'tests/NexusMods.Backend.Tests/NexusMods.Backend.Tests.csproj'
        Restore-Project $backend
        Invoke-Checked 'dotnet' (@('build', $backend) + $common)
        Push-Location -LiteralPath 'tests/NexusMods.Backend.Tests/bin/Release/net10.0/win-x64'
        try {
            foreach ($filter in @('/*/*/AtomicSettingsTests/*','/*/NexusMods.Backend.Tests.FileExtractor/*/*')) {
                Invoke-Checked './NexusMods.Backend.Tests.exe' @('--treenode-filter', $filter)
            }
        } finally { Pop-Location }
    }

    Restore-Project $application
    # Avoid embedding the developer's local source path in shipped assemblies.
    $pathMap = "$PSScriptRoot=/_/nma2"
    $publish = @('publish',$application,'-o',$OutputDirectory,'-p:CopyOutputSymbolsToPublishDirectory=false',
        '-p:DebugType=None', '-p:PublishDocumentationFiles=false', "-p:PathMap=$pathMap") + $common
    Invoke-Checked 'dotnet' $publish
    foreach ($file in @('LICENSE.md','docs/nma2/README-ru.txt','docs/nma2/OAuth-ru.txt','src/NexusMods.App.UI/Assets/NMA2.svg','scripts/NMA2-Portable.cmd')) {
        Copy-Item -LiteralPath $file -Destination $OutputDirectory
    }
    if ($OAuthClientId) {
        # Explicit public registration only. Never copy per-user account files into a release.
        [IO.File]::WriteAllText((Join-Path $OutputDirectory 'NMA2.oauth-client.txt'), $OAuthClientId)
    }
    & ./scripts/Write-Nma2Notices.ps1 -Destination $OutputDirectory -HostTriple $hostTriple
    @("NMA2 0.5.2 win-x64", "Source $SourceRevision", ".NET SDK $sdk", "$rust ($hostTriple)",
        '', 'SHA-256 of the embedded data files') + $inputs | Set-Content -LiteralPath (Join-Path $OutputDirectory 'BUILD-DATA.txt') -Encoding utf8
    & ./scripts/Test-Nma2Package.ps1 -Directory $OutputDirectory -CheckEngine:$Test
    Write-Host "Ready in $OutputDirectory"
} finally {
    Pop-Location
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
}
