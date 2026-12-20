#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
$fixture = [IO.Directory]::CreateTempSubdirectory('nma2-test-evidence-')
try {
    $manifest = [IO.File]::ReadAllText("$PSScriptRoot/test-cases/linux.json") | ConvertFrom-Json -AsHashtable
    function Write-TestReport([string] $Key, [string[]] $Cases) {
        $rows = foreach ($name in $Cases) {
            '<UnitTestResult testName="' + [Security.SecurityElement]::Escape($name) + '" outcome="Passed"/>'
        }
        $count = $Cases.Count
        $xml = '<TestRun><Results>' + ($rows -join '') + '</Results><ResultSummary outcome="Completed">' +
            ('<Counters total="{0}" passed="{0}" executed="{0}"/></ResultSummary></TestRun>' -f $count)
        $report = Join-Path $fixture.FullName $Key
        [IO.File]::WriteAllText($report, $xml)
        @{filter='FullyQualifiedName~Fixture'; executed=$count; tests=$Cases} |
            ConvertTo-Json | Set-Content -LiteralPath "$report.inventory.json"
    }
    function Assert-EvidenceRejected([string] $Reason) {
        try { & "$PSScriptRoot/Test-Nma2RunManifest.ps1" -Directory $fixture.FullName -Platform linux }
        catch {
            if (!$_.Exception.Message.StartsWith($Reason, [StringComparison]::Ordinal)) { throw }
            return
        }
        throw "Invalid evidence accepted, expected $Reason"
    }

    Assert-EvidenceRejected 'Missing report'
    foreach ($key in $manifest.Keys) { Write-TestReport $key $manifest[$key] }
    & "$PSScriptRoot/Test-Nma2RunManifest.ps1" -Directory $fixture.FullName -Platform linux
    $key = 'NexusMods.UI.Tests.trx'
    $cases = [string[]]$manifest[$key].Clone()
    $cases[0] = 'OtherCase'
    Write-TestReport $key $cases
    Assert-EvidenceRejected 'Missing case'
    $cases[0] = $cases[1]
    Write-TestReport $key $cases
    Assert-EvidenceRejected 'Repeated case'
    Write-TestReport $key $manifest[$key]
    $index = Join-Path $fixture.FullName "$key.inventory.json"
    $record = [IO.File]::ReadAllText($index) | ConvertFrom-Json
    $record.tests[0] = 'OtherCase'
    $record | ConvertTo-Json | Set-Content -LiteralPath $index
    Assert-EvidenceRejected 'TRX and inventory disagree'
    Write-Host 'Rejected missing reports, substitutions, duplicate names and stale inventories.'
}
finally {
    $fixture.Delete($true)
}
