#Requires -Version 7.2
# Run in the dedicated CI checkout. Do not reuse restore assets from a packaging job.
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidateSet('win-x64','linux-x64')] [string] $Runtime
)

$ErrorActionPreference = 'Stop'
if (!(($IsWindows -and $Runtime -ceq 'win-x64') -or ($IsLinux -and $Runtime -ceq 'linux-x64')) -or
    [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
    throw "Use a native $Runtime runner."
}
$root = (Resolve-Path -LiteralPath "$PSScriptRoot/..").ProviderPath
. "$PSScriptRoot/BuildInputs.ps1"
$oldRollForward = $env:DOTNET_ROLL_FORWARD
$oldTelemetry = $env:AVALONIA_TELEMETRY_OPTOUT
Push-Location -LiteralPath $root
try {
    # The pinned StrawberryShake generator targets .NET 9, while CI installs SDK 10.
    $env:DOTNET_ROLL_FORWARD = 'Major'
    $env:AVALONIA_TELEMETRY_OPTOUT = '1'
    $app = 'src/NexusMods.App/NexusMods.App.csproj'
    $manifest = (Resolve-Path -LiteralPath 'src/NexusMods.Games.DragonsDogma2/NexusMods.Games.DragonsDogma2.csproj').ProviderPath
    $output = Join-Path $root "src/NexusMods.App/bin/Release/net10.0/$Runtime"
    if (Test-Path -LiteralPath $output) { throw "Expected a fresh checkout, found $output" }
    $sdk = dotnet --version
    if ($LASTEXITCODE -or $sdk -notlike '10.*') { throw "Expected .NET 10, found $sdk." }
    Write-Host "Building the prototype for $Runtime with SDK $sdk."
    $revision = git rev-parse HEAD
    if ($LASTEXITCODE -or !$revision -or ($env:GITHUB_SHA -and $revision -cne $env:GITHUB_SHA)) {
        throw 'The checkout does not match the requested commit.'
    }
    $expected = ([xml][IO.File]::ReadAllText("$root/Directory.Build.props")).SelectSingleNode('/Project/PropertyGroup/Nma2SmapiRevision').InnerText
    git submodule update --init --depth 1 -- extern/SMAPI
    if ($LASTEXITCODE) { throw "SMAPI checkout failed ($LASTEXITCODE)" }
    $smapi = git -C extern/SMAPI rev-parse HEAD
    if ($LASTEXITCODE -or $smapi -cne $expected) { throw "Expected SMAPI $expected, found $smapi." }

    $pins = ([xml][IO.File]::ReadAllText("$root/data/BuildInputs.props")).Project.PropertyGroup
    Get-Nma2BuildData 'NexusMods.Networking.NexusWebApi' 'games.json' $pins.GamesJsonInput $pins.GamesJsonSha256 '' $false
    Get-Nma2BuildData 'NexusMods.Games.FileHashes' 'games_hashes_db.zip' $pins.HashesDatabaseInput $pins.HashesDatabaseSha256 '' $false

    $options = @('-c','Release','--source','https://api.nuget.org/v3/index.json','-m:2','-v:minimal')
    dotnet build tools/Nma2.Symbols/Nma2.Symbols.csproj @options -p:PublishReadyToRun=false
    if ($LASTEXITCODE) { throw "Symbol tool build failed ($LASTEXITCODE)" }
    $symbols = (Resolve-Path -LiteralPath 'tools/Nma2.Symbols/bin/Release/net10.0/Nma2.Symbols.dll').ProviderPath
    if ($IsLinux) {
        $tools = [IO.Directory]::CreateDirectory("$root/artifacts/linux-inputs").FullName
        $extractor = Join-Path $root 'artifacts/dd2-manifest/extractor'
        & "$PSScriptRoot/Get-Nma2LinuxInputs.ps1" -Directory $tools
        python3 -B scripts/package-linux.py $tools $extractor
        if ($LASTEXITCODE) { throw "Linux extractor preparation failed ($LASTEXITCODE)" }
        $options += "-p:Nma2ExtractorDirectory=$extractor"
    }
    # Restore and compile with the same explicit manifest. Never export it as a job-wide property.
    dotnet build $app @options -r $Runtime -p:SelfContained=true -p:Nma2Distribution=Archive "-p:Nma2SymbolTool=$symbols" "-p:Nma2GameManifest=$manifest"
    if ($LASTEXITCODE) { throw "DD2 manifest build failed ($LASTEXITCODE)" }
    & "$PSScriptRoot/Test-Nma2Dd2Graph.ps1" -Directory $output -Runtime $Runtime -Mode DD2
}
finally {
    $env:DOTNET_ROLL_FORWARD = $oldRollForward
    $env:AVALONIA_TELEMETRY_OPTOUT = $oldTelemetry
    Pop-Location
}
