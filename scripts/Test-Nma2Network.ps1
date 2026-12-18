#Requires -Version 7.2
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path -LiteralPath "$PSScriptRoot/..").Path
$policy = Get-Content -LiteralPath "$root/data/NetworkHosts.json" -Raw | ConvertFrom-Json -AsHashtable
$approved = $policy.services + $policy.stores + $policy.links + $policy.markup
# This is a review gate for new URL literals, not a runtime firewall. Browser links,
# design-time samples and XAML namespaces are kept separate from API endpoints.
$pattern = [regex]'(?i)https?://([a-z0-9._-]+)'
$files = & git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard -- src native/nma2-engine/src data/BuildInputs.props
if ($LASTEXITCODE -or !$files) { throw 'Network review requires a Git checkout.' }
$count = 0
$unknown = foreach ($relative in $files) {
    if ($relative -notmatch '\.(cs|rs|axaml|props)$') { continue }
    $file = Join-Path $root $relative
    if (!(Test-Path -LiteralPath $file -PathType Leaf)) { continue }
    $source = [IO.File]::ReadAllText($file)
    if (!$source.Contains('http', [StringComparison]::OrdinalIgnoreCase)) { continue }
    $source = $source -replace '(?m)^[ \t]*(?://|\*).*$', ''
    foreach ($literal in $pattern.Matches($source)) {
        $domain = $literal.Groups[1].Value.ToLowerInvariant()
        $count++
        if ($domain -in $approved) { continue }
        if ([IO.Path]::GetFileName($file) -in $policy.examples[$domain]) { continue }
        "$relative ($domain)"
    }
}
if (!$count) { throw 'No URLs found in source inventory.' }
if ($unknown) {
    $unknown | Sort-Object -Unique | Write-Host
    throw 'Review the new hosts and their purpose before extending data/NetworkHosts.json.'
}
Write-Host "Checked $count URL literals against the network inventory."
