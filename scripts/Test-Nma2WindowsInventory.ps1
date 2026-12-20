#Requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)] [string] $Directory)

$ErrorActionPreference = 'Stop'
# Historical VSTest inventory before adding the rule matrix. Match display
# names including theory arguments, preserving case and Unicode composition.
$baseline = [IO.File]::ReadAllLines("$PSScriptRoot/windows-vstest-baseline.txt")
if ($baseline.Length -lt 714) { throw 'Incomplete Windows VSTest baseline' }
$observed = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($file in Get-ChildItem -LiteralPath $Directory -Filter '*.trx.inventory.json' -File) {
    $suite = [IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json
    foreach ($name in $suite.tests) {
        if (!$observed.Add($name)) { throw "Duplicate VSTest result: $name" }
    }
}
$missing = @($baseline | Where-Object { !$observed.Contains($_) })
if ($missing.Count) { throw "Missing Windows tests: $($missing -join ', ')" }
Write-Host "Verified all $($baseline.Length) historical Windows cases in $($observed.Count) VSTest results."
