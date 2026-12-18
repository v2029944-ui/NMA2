#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Directory,
    [switch] $CheckEngine
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Directory).Path
foreach ($name in @(
    'NMA2.exe', 'NMA2.dll', 'NMA2.deps.json', 'NMA2.runtimeconfig.json', 'coreclr.dll',
    'nma2-engine.exe', 'nma2_match.dll', 'NMA2-Portable.cmd', 'BUILD-DATA.txt', 'README-ru.txt', 'OAuth-ru.txt', 'NMA2.svg',
    'NexusMods.Localization.dll', 'ru/NexusMods.Localization.resources.dll',
    'ru/NexusMods.Games.FOMOD.UI.resources.dll', 'ru/NexusMods.Games.AdvancedInstaller.UI.resources.dll',
    'runtimes/win-x64/native/7z.exe', 'runtimes/win-x64/native/7z.dll', 'runtimes/win-x64/native/License.txt',
    'LICENSE.md', 'THIRD-PARTY-NOTICES.txt', 'licenses/SMAPI.txt'
)) {
    $path = Join-Path $root $name
    if (![IO.File]::Exists($path) -or (Get-Item -LiteralPath $path).Length -eq 0) {
        throw "Missing or empty file in package ($name)"
    }
}

$dependencies = [IO.File]::ReadAllText((Join-Path $root 'NMA2.deps.json')) | ConvertFrom-Json -AsHashtable
$disallowed = 'telemetry|applicationinsights|sentry|matomo|mixpanel|analytics|datadog'
foreach ($key in $dependencies.libraries.Keys) {
    if ($key -match $disallowed) { throw "Review analytics dependency $key" }
}
if (Test-Path -LiteralPath (Join-Path $root 'NMA2')) { throw 'Portable data directory found in package' }
foreach ($file in (Get-ChildItem -LiteralPath $root -Recurse -Force -File)) {
    if ($file.Name -in @('OAuth.client','Updates.json','Nexus.dpapi') -or
        $file.Extension -in @('.resume','.part','.pdb','.trx','.log','.dmp','.sync') -or
        $file.Name -eq 'uninstall-helper.ps1' -or ($file.Extension -eq '.dll' -and $file.Name -match $disallowed)) {
        throw "Unexpected file in package ($($file.Name))"
    }
}
& "$PSScriptRoot/Test-Nma2CatalogAssembly.ps1" -Directory $root -IncludeInstallers
Write-Host 'Verified package layout, Russian resources and dependency inventory.'
if (!$CheckEngine) { return }

# Run only the newly built worker. No game search, profile, network or account is required.
$fixture = Join-Path $PSScriptRoot "../artifacts/tests/Проверка ZIP $([guid]::NewGuid().ToString('N'))"
[IO.Directory]::CreateDirectory($fixture) | Out-Null
$paths = @()
foreach ($variant in @('Весна','Осень')) {
    $path = Join-Path $fixture "$variant.zip"
    $paths += $path
    $archive = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($pair in @{ 'data/Город.txt' = $variant; 'docs/readme.txt' = 'NMA2' }.GetEnumerator()) {
            $entry = $archive.CreateEntry($pair.Key)
            $stream = $entry.Open()
            try { $stream.Write([Text.Encoding]::UTF8.GetBytes($pair.Value)) }
            finally { $stream.Dispose() }
        }
    } finally { $archive.Dispose() }
}

$worker = [Diagnostics.Process]::new()
try {
    $worker.StartInfo.FileName = Join-Path $root 'nma2-engine.exe'
    $worker.StartInfo.WorkingDirectory = $root
    $worker.StartInfo.CreateNoWindow = $true
    $worker.StartInfo.UseShellExecute = $false
    $worker.StartInfo.RedirectStandardInput = $true
    $worker.StartInfo.RedirectStandardOutput = $true
    $worker.StartInfo.RedirectStandardError = $true
    $worker.StartInfo.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
    $worker.StartInfo.StandardOutputEncoding = [Text.Encoding]::UTF8
    if (!$worker.Start()) { throw 'Worker did not start' }
    $output = $worker.StandardOutput.ReadToEndAsync()
    $diagnostics = $worker.StandardError.ReadToEndAsync()
    $worker.StandardInput.Write((@{ version = 1; paths = $paths } | ConvertTo-Json -Compress))
    $worker.StandardInput.Close()
    if (!$worker.WaitForExit(30000)) { $worker.Kill(); throw 'Worker timed out' }
    if ($worker.ExitCode -ne 0) { throw "Worker failed ($($worker.ExitCode))" }
    $report = $output.Result | ConvertFrom-Json
    if ($report.version -ne 1 -or $report.packages.Count -ne 2 -or
        $report.totals.errors -ne 0 -or $report.totals.conflicts -ne 1 -or
        $report.totals.duplicates -ne 1 -or $report.totals.dependencies -ne 0 -or
        $report.findings.path -notcontains 'data/Город.txt' -or $diagnostics.Result -notmatch 'progress 2' -or
        $output.Result.Contains('Проверка ZIP') -or $diagnostics.Result.Contains('Проверка ZIP')) {
        throw 'Unexpected archive analysis from the packaged worker'
    }
    for ($i = 0; $i -lt $paths.Count; $i++) {
        if ($report.packages[$i].fingerprint -ne (Get-FileHash -LiteralPath $paths[$i] -Algorithm SHA256).Hash) {
            throw "Fingerprint mismatch for test case $i"
        }
    }
} finally { $worker.Dispose() }
Write-Host 'Verified ZIP fingerprints, Cyrillic paths, a conflict and a duplicate with the packaged worker.'
