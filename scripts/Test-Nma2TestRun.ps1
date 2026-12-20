#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Report,
    [Parameter(Mandatory)] [string] $Filter
)

$ErrorActionPreference = 'Stop'
$run = ([xml][IO.File]::ReadAllText($Report)).TestRun
$counts = $run.ResultSummary.Counters
$results = @($run.Results.UnitTestResult)
if ($run.ResultSummary.outcome -ne 'Completed' -or !$counts -or [int]$counts.total -lt 1 -or
    [int]$counts.total -ne $results.Count -or [int]$counts.passed -ne $results.Count -or
    [int]$counts.executed -ne $results.Count) {
    throw "Missing or incomplete test results: $Report"
}
$names = foreach ($result in $results) {
    if ($result.outcome -ne 'Passed' -or [string]::IsNullOrWhiteSpace($result.testName)) {
        throw "Unsuccessful or unnamed case in $Report"
    }
    $result.testName
}
foreach ($clause in ($Filter -split '\|')) {
    $selection = ($clause -split '&')[0]
    if ($selection -notmatch '^FullyQualifiedName~(.+)$') { throw "Unsupported test selection: $selection" }
    $fragment = $Matches[1]
    if (!($names -match [regex]::Escape($fragment))) { throw "No test results for $fragment in $Report" }
}

if ($Filter.Contains('SynchronizerRuleTests')) {
    $root = "$PSScriptRoot/.."
    $snapshot = [IO.File]::ReadAllText("$root/tests/NexusMods.DataModel.Tests/SynchronizerRuleTests.RulesAreAsExpected.verified.txt").ReplaceLineEndings().Trim()
    $enum = [IO.File]::ReadAllText("$root/src/NexusMods.Abstractions.Loadouts.Synchronizers/Rules/SignatureShorthand.cs").ReplaceLineEndings().Trim()
    if (!$enum.EndsWith($snapshot, [StringComparison]::Ordinal)) { throw 'SignatureShorthand no longer matches the verified rules' }
    $expected = @([regex]::Matches($snapshot, '(?m)^\s*(\w+) = 0x[0-9a-fA-F]+,') | ForEach-Object { $_.Groups[1].Value })
    $actual = @($names | Where-Object { $_ -cmatch '\.SynchronizerRuleTests\.ActionSanityChecks\(' } | ForEach-Object {
        if ($_ -cnotmatch 'EnumShorthand: "(\w+)"') { throw "Unrecognized rule case: $_" }
        $Matches[1]
    })
    if ($expected.Count -lt 206 -or $actual.Count -ne $expected.Count -or
        @($names -cmatch '\.SynchronizerRuleTests\.RulesAreAsExpected$').Count -ne 1 -or
        (Compare-Object $expected $actual -CaseSensitive)) { throw 'Missing or unexpected synchronization rules' }
}
[ordered]@{ filter = $Filter; executed = $results.Count; tests = @($names | Sort-Object -CaseSensitive) } |
    ConvertTo-Json -Depth 3 | Set-Content -LiteralPath "$Report.inventory.json" -Encoding utf8NoBOM
