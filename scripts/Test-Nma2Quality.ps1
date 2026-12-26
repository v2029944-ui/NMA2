#Requires -Version 7.2
[CmdletBinding()]
param(
    [string] $Base,
    [string] $ResultsDirectory,
    [string] $ReportGenerator,
    [string] $CiBuildLog,
    [ValidateRange(1,16)][int] $Jobs = 2,
    [switch] $Offline
)

$ErrorActionPreference = 'Stop'
Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    . ./scripts/Nma2Quality.ps1
    if (!$Base -or $Base -match '^0+$') { $Base = 'HEAD^' }
    $commit = git rev-parse --verify --end-of-options "$Base^{commit}"
    if ($LASTEXITCODE -or !$commit) { throw 'Cannot resolve the quality comparison commit.' }
    $output = [IO.Path]::GetFullPath('artifacts/quality', $PWD.Path)
    [IO.Directory]::CreateDirectory($output) | Out-Null
    $delta = Get-Nma2Changes $commit
    Write-Host "Checking $($delta.Count) production C# files since $commit."

    if (!$ResultsDirectory) {
        $testsRoot = [IO.Path]::GetFullPath('artifacts/tests', $PWD.Path)
        $marker = Join-Path $testsRoot 'latest-coverage.txt'
        if (!(Test-Path -LiteralPath $marker)) { throw 'Build with -Test -Coverage first.' }
        $run = (Get-Content -LiteralPath $marker -Raw).Trim()
        if ($run -notmatch '^[a-f0-9]{12}$') { throw 'Invalid coverage run ID.' }
        $ResultsDirectory = Join-Path $testsRoot $run
    }
    if ($CiBuildLog) {
        if (![IO.Path]::IsPathFullyQualified($ResultsDirectory)) { throw 'Expected an absolute CI results path.' }
        $json = @(python -B -X utf8 scripts/ci_evidence.py select $ResultsDirectory $CiBuildLog)
        if ($LASTEXITCODE -or $json.Count -ne 1) { throw 'Invalid coverage evidence.' }
        $selected = @(ConvertFrom-Json -InputObject $json[0])
        if ($selected.Count -ne 18) { throw 'Cannot verify all 18 coverage groups.' }
        $reports = @($selected | ForEach-Object { Get-Item -LiteralPath $_ })
    } else {
        $reports = @(Get-ChildItem -LiteralPath $ResultsDirectory -Filter 'coverage.cobertura.xml' -File -Recurse)
    }
    if (!$reports.Count) { throw 'No Coverlet results found for the selected run.' }
    if (!$ReportGenerator) {
        $toolDir = Join-Path 'artifacts' 'reportgenerator-5.6.3'
        $ReportGenerator = Join-Path $toolDir $(if ($IsWindows) { 'reportgenerator.exe' } else { 'reportgenerator' })
        if (!(Test-Path -LiteralPath $ReportGenerator)) {
            $install = @('tool','install','dotnet-reportgenerator-globaltool','--tool-path',$toolDir,'--version','5.6.3')
            if ($Offline) { $install += @('--source',$env:NUGET_PACKAGES) }
            Invoke-Nma2Checked dotnet $install
        }
    }
    Invoke-Nma2Checked $ReportGenerator @("-reports:$($reports.FullName -join ';')","-targetdir:$output/coverage",
        '-reporttypes:Html;Cobertura;MarkdownSummaryGithub','-verbosity:Warning')
    $newFiles = @($delta.Keys | Where-Object { $delta[$_].Added } | Sort-Object)
    $passed = Test-Nma2Coverage -Directory $output -AddedFiles $newFiles

    if ($delta.Count) {
        # Verify the files in place. No formatting or source changes happen in CI.
        $paths = @($delta.Keys | Sort-Object)
        for ($i = 0; $i -lt $paths.Count; $i += 100) {
            $part = $paths[$i..([Math]::Min($paths.Count - 1, $i + 99))]
            $format = @('format','whitespace','--folder','.','--verify-no-changes','--include') + $part
            Invoke-Nma2Checked dotnet $format
        }
        Test-Nma2Analysis -Directory $output -Delta $delta -Jobs $Jobs -Offline:$Offline
    }
    if (!$passed) { throw 'New production files require at least 70% line coverage.' }
}
finally { Pop-Location }
