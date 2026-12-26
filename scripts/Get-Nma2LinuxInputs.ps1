#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Directory,
    [switch] $Offline
)

$ErrorActionPreference = 'Stop'
$tools = (Resolve-Path -LiteralPath $Directory).ProviderPath
$inputs = Get-Content -LiteralPath "$PSScriptRoot/../data/LinuxInputs.json" -Raw | ConvertFrom-Json -AsHashtable
foreach ($item in $inputs.Values) {
    $file = Join-Path $tools $item.name
    if (Test-Path -LiteralPath $file) {
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $item.sha256) { throw "Invalid digest: $file" }
        continue
    }
    if ($Offline) { throw "Missing Linux input: $file" }
    $partial = "$file.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        Invoke-WebRequest -Uri $item.url -OutFile $partial -MaximumRetryCount 2 -TimeoutSec 300
        if ((Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $item.sha256) { throw "Invalid digest: $file" }
        [IO.File]::Move($partial, $file)
    } finally {
        if ([IO.File]::Exists($partial)) { [IO.File]::Delete($partial) }
    }
}
