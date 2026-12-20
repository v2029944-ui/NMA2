#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Directory,
    [Parameter(Mandatory)] [ValidateSet('windows','linux')] [string] $Platform
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Directory).ProviderPath
$platformKey = $Platform.ToLowerInvariant()
$path = Join-Path $PSScriptRoot "test-cases/$platformKey.json"
$baseline = [IO.File]::ReadAllText($path) | ConvertFrom-Json -AsHashtable
$required = if ($platformKey -eq 'windows') { 982 } else { 399 }
$names = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
$observed = [ordered]@{}
$expected = 0

function Get-BackendNames($Run, $Results) {
    $methods = @{}
    foreach ($test in $Run.TestDefinitions.UnitTest) {
        $method = $test.TestMethod
        if (!$test.id -or !$method.className -or !$method.name) { throw 'Incomplete TUnit definition' }
        $prefix = [IO.Path]::GetDirectoryName($method.codeBase).Replace('\','/') + '/Resources/'
        # Only remove the path to this build's own test fixtures. Keep every argument.
        $label = $method.name.Replace($prefix, 'Resources/', [StringComparison]::Ordinal)
        $methods.Add($test.id, @($method.name, "$($method.className).$label"))
    }
    foreach ($result in $Results) {
        $item = $methods[$result.testId]
        if (!$item -or $item[0] -cne $result.testName) { throw 'Unmatched TUnit result' }
        $item[1]
    }
}

$files = @(Get-ChildItem -LiteralPath $root -Filter '*.trx' -File)
if ($platformKey -eq 'windows') {
    $files += @(Get-ChildItem -LiteralPath (Join-Path $root 'tunit') -Filter '*.trx' -File)
}
foreach ($file in $files) {
    $key = [IO.Path]::GetRelativePath($root, $file.FullName).Replace('\','/')
    $run = ([xml][IO.File]::ReadAllText($file.FullName)).TestRun
    $counts = $run.ResultSummary.Counters
    $results = @($run.Results.UnitTestResult)
    if (!$counts -or $run.ResultSummary.outcome -cne 'Completed' -or
        [int]$counts.total -lt 1 -or [int]$counts.total -ne $results.Count -or
        [int]$counts.executed -ne $results.Count -or [int]$counts.passed -ne $results.Count) {
        throw "Incomplete execution in $key"
    }
    foreach ($case in $results) {
        if ($case.outcome -cne 'Passed' -or [string]::IsNullOrWhiteSpace($case.testName)) {
            throw "Non-passing or unnamed case in $key"
        }
    }

    $suite = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    if ($key.StartsWith('tunit/', [StringComparison]::Ordinal)) {
        $cases = @(Get-BackendNames $run $results)
    } else {
        $cases = @($results | ForEach-Object { $_.testName })
        $index = [IO.File]::ReadAllText($file.FullName + '.inventory.json') | ConvertFrom-Json
        if (!$index.filter -or $index.executed -ne $cases.Count -or $index.tests.Count -ne $cases.Count) {
            throw "Missing or inconsistent inventory for $key"
        }
    }
    foreach ($test in $cases) {
        if (!$suite.Add($test) -or !$names.Add($test)) { throw "Repeated case in $key, $test" }
    }
    if ($suite.Count -ne $results.Count) { throw "Unmatched cases in $key" }
    if (!$key.StartsWith('tunit/', [StringComparison]::Ordinal) -and !$suite.SetEquals([string[]]$index.tests)) {
        throw "TRX and inventory disagree for $key"
    }
    $observed.Add($key, $suite)
}

foreach ($key in $baseline.Keys) {
    if (!$observed.Contains($key)) { throw "Missing report $key" }
    $requiredCases = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($case in $baseline[$key]) {
        if (!$requiredCases.Add($case)) { throw "Repeated baseline case in $key" }
        if (!$observed[$key].Contains($case)) { throw "Missing case in $key, $case" }
    }
    $expected += $requiredCases.Count
}
if ($expected -lt $required) { throw "Incomplete $platformKey baseline ($expected of $required)" }
Write-Host "Compared $expected named cases with $($names.Count) passing results from $($files.Count) reports on $platformKey."
