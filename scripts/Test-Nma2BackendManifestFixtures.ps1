#Requires -Version 7.2
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$folder = [IO.Directory]::CreateTempSubdirectory('nma2-backend-evidence-')
try {
    $backend = $folder.CreateSubdirectory('tunit')
    $report = Join-Path $backend.FullName 'backend-1.trx'
    function Assert-BackendFailure([string] $ExpectedMessage, [string] $Identifier, [string] $Method, [string] $Displayed) {
        $xml = @"
<TestRun>
  <TestDefinitions>
    <UnitTest id="case-1">
      <TestMethod className="Samples" name="$Method" codeBase="fixture/backend.dll"/>
    </UnitTest>
  </TestDefinitions>
  <Results><UnitTestResult testId="$Identifier" testName="$Displayed" outcome="Passed"/></Results>
  <ResultSummary outcome="Completed"><Counters total="1" passed="1" executed="1"/></ResultSummary>
</TestRun>
"@
        [IO.File]::WriteAllText($report, $xml)
        try {
            & "$PSScriptRoot/Test-Nma2RunManifest.ps1" -Directory $folder.FullName -Platform windows
        } catch {
            if ($_.Exception.Message -cnotlike $ExpectedMessage) { throw }
            return
        }
        throw 'Backend evidence was accepted unexpectedly.'
    }

    # A well-paired record must get past linkage and reach the missing-suite check.
    Assert-BackendFailure 'Missing report *' 'case-1' 'Check(1)' 'Check(1)'
    Assert-BackendFailure 'Unmatched TUnit result' 'other-id' 'Check(1)' 'Check(1)'
    Assert-BackendFailure 'Unmatched TUnit result' 'case-1' 'Check(1)' 'check(1)'
    Assert-BackendFailure 'Unmatched TUnit result' 'case-1' 'Check(1)' 'Check(2)'
    Assert-BackendFailure 'Incomplete TUnit definition' 'case-1' '' 'Check(1)'
    Write-Host 'Verified TUnit evidence pairing, definition, case and argument failures.'
} finally {
    if ($report) { [IO.File]::Delete($report) }
    if ($backend) { $backend.Delete() }
    $folder.Delete()
}
