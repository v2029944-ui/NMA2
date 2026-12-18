#Requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string] $DataDirectory)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'BuildInputs.ps1')
$manifest = Join-Path $PSScriptRoot '../data/BuildInputs.props'
$pins = ([xml][IO.File]::ReadAllText($manifest)).Project.PropertyGroup
foreach ($entry in @(
    @{ Name = 'games.json'; Hash = $pins.GamesJsonSha256 },
    @{ Name = 'games_hashes_db.zip'; Hash = $pins.HashesDatabaseSha256 }
)) {
    $file = Join-Path $DataDirectory $entry.Name
    if ($entry.Hash -cnotmatch '^[A-F0-9]{64}$') { throw "Missing hash for $file" }
    $null = Test-Nma2DataFile $file $entry.Name $entry.Hash
    $copy = [IO.Path]::GetTempFileName()
    try {
        [IO.File]::Copy($file, $copy, $true)
        [IO.File]::AppendAllText($copy, ' ')
        $mismatch = $false
        try { $null = Test-Nma2DataFile $copy $entry.Name $entry.Hash }
        catch {
            if ($_.Exception.Message -notlike 'SHA-256 mismatch*') { throw }
            $mismatch = $true
        }
        if (!$mismatch) { throw "Build accepted a modified $($entry.Name)" }
    } finally { Remove-Item -LiteralPath $copy -Force }
}
Write-Host 'Both original inputs verified. Both modified copies were rejected.'
