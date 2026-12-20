#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
$folder = [IO.Directory]::CreateTempSubdirectory('nma2-inventory-')
try {
    $report = Join-Path $folder.FullName 'fixture.trx'
    function Assert-InvalidReport([string] $Body, [string] $Filter, [string] $Reason) {
        [IO.File]::WriteAllText($report, $Body)
        try { & "$PSScriptRoot/Test-Nma2TestRun.ps1" -Report $report -Filter $Filter }
        catch {
            if ($_.Exception.Message.Contains($Reason)) { return }
            throw
        }
        throw "Negative control accepted: $Reason"
    }

    $test = '<UnitTestResult testName="Case.Success" outcome="Passed"/>'
    $sample = '<TestRun><Results>' + $test + '</Results><ResultSummary outcome="Completed"><Counters passed="1" total="1" executed="1"/></ResultSummary></TestRun>'
    $filter = 'FullyQualifiedName~Case'
    Assert-InvalidReport ($sample.Replace($test,'').Replace('"1"','"0"')) $filter 'incomplete test results'
    Assert-InvalidReport ($sample.Replace('Completed','Aborted')) $filter 'incomplete test results'
    Assert-InvalidReport ($sample.Replace('Passed','NotExecuted')) $filter 'Unsuccessful or unnamed'
    Assert-InvalidReport $sample "$filter|FullyQualifiedName~Missing" 'No test results for Missing'
    Assert-InvalidReport ($sample.Replace('Case.Success','Example.SynchronizerRuleTests.RulesAreAsExpected')) 'FullyQualifiedName~SynchronizerRuleTests' 'Missing or unexpected synchronization rules'
    [IO.File]::WriteAllText($report, $sample)
    & "$PSScriptRoot/Test-Nma2TestRun.ps1" -Report $report -Filter $filter
    try { & "$PSScriptRoot/Test-Nma2WindowsInventory.ps1" -Directory $folder.FullName }
    catch {
        if (!$_.Exception.Message.StartsWith('Missing Windows tests:')) { throw }
        Write-Host 'Inventory rejected empty, interrupted, skipped, incomplete and mismatched test results.'
        return
    }
    throw 'An incomplete Windows suite was accepted'
}
finally {
    $folder.Delete($true)
}
