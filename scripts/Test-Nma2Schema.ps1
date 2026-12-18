#Requires -Version 7.2
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path -LiteralPath "$PSScriptRoot/..").Path
$folder = "$root/src/NexusMods.DataModel.SchemaVersions/Migrations"
$contract = "$root/tests/NexusMods.DataModel.SchemaVersions.Tests/Schema.verified.md"
# The schema suite generates the actual fingerprint from the database and compares it
# with this snapshot. A separate pin prevents silently accepting a new snapshot in CI.
if (![IO.File]::ReadAllText($contract).Contains('Fingerprint: 0x28BA148FEF08A1BB')) {
    throw 'Schema fingerprint changed. Review the migration and snapshot together.'
}

$history = Get-Content -LiteralPath "$root/data/Migrations.sha256"
$number = 0
foreach ($line in $history) {
    if ($line -cnotmatch '^([0-9a-f]{64})  _(\d{4})_(\w+)\.cs$' -or [int]$Matches[2] -ne ++$number) {
        throw "Malformed or out of order migration pin ($line)"
    }
    $file = "_$($Matches[2])_$($Matches[3]).cs"
    $hash = $Matches[1]
    # Ignore only checkout EOL/BOM differences.
    $text = [IO.File]::ReadAllText((Join-Path $folder $file)).Replace([string][char]13 + [char]10, [string][char]10)
    $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($text)))
    if ($actual -ne $hash) { throw "Applied migration $file changed. Add a new migration instead." }
}
if ($number -lt 9 -or @(Get-ChildItem -LiteralPath $folder -File -Filter '_*.cs').Count -ne $number) {
    throw 'Every versioned migration needs an immutable history entry.'
}
Write-Host "Verified $number migrations and the schema fingerprint."
