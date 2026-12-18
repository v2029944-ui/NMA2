#Requires -Version 7.0
[CmdletBinding()]
param([switch] $UpdateAccessors)

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../src'
$catalogs = @(Get-ChildItem "$source/*/Resources/Language.resx") +
            @(Get-Item "$source/NexusMods.Localization/Resources/UiText.resx")

function Read-Strings([string] $Path) {
    $strings = [System.Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $document = [xml] (Get-Content -Raw -LiteralPath $Path -Encoding utf8)
    foreach ($node in $document.SelectNodes('/root/data')) {
        $key = $node.GetAttribute('name')
        $value = $node.SelectSingleNode('value').InnerText
        if ([string]::IsNullOrWhiteSpace($key) -or [string]::IsNullOrWhiteSpace($value)) {
            throw "Empty string at $Path ($key)"
        }
        $strings.Add($key, $value)
    }
    return $strings
}

function Get-Placeholders([string] $Text) {
    return (([regex]::Matches($Text, '\{[^{}]+\}').Value | Sort-Object -CaseSensitive -Unique) -join ' ')
}

$count = 0
foreach ($file in $catalogs) {
    $ruFile = Join-Path $file.DirectoryName ($file.BaseName + '.ru.resx')
    $neutral = Read-Strings $file.FullName
    $russian = Read-Strings $ruFile
    if (!$neutral.Count -or $neutral.Count -ne $russian.Count) {
        throw "Check missing and extra Russian keys in $ruFile"
    }

    foreach ($key in $neutral.Keys) {
        if (!$russian.ContainsKey($key)) { throw "Missing $ruFile ($key)" }
        if ((Get-Placeholders $neutral[$key]) -cne (Get-Placeholders $russian[$key])) {
            throw "Placeholder mismatch in $ruFile ($key)"
        }
        if ($neutral[$key] -ceq $russian[$key] -and $neutral[$key] -cmatch '[a-zA-Z]' -and
            $neutral[$key] -cnotin @('Nexus Mods', 'GitHub', 'Discord')) {
            throw "Review unchanged text in $ruFile ($key)"
        }
    }
    $count += $neutral.Count
    if ($file.BaseName -ne 'UiText') { continue }

    $accessorsPath = Join-Path $file.DirectoryName 'UiText.cs'
    $original = [IO.File]::ReadAllText($accessorsPath).Replace("`r", '')
    $start = $original.IndexOf('    public static string ', [StringComparison]::Ordinal)
    if ($start -lt 1) { throw 'Missing UiText header' }
    $keys = [string[]] $neutral.Keys
    [array]::Sort($keys, [StringComparer]::Ordinal)
    $accessors = foreach ($key in $keys) {
        if ($key -cnotmatch '^[A-Z][a-zA-Z0-9_]*$') { throw "Not a suitable C# property name ($key)" }
        "    public static string $key => Get(nameof($key));"
    }
    $expected = $original.Substring(0, $start) + ($accessors -join "`n") + "`n}`n"
    if ($original -cne $expected) {
        if (!$UpdateAccessors) { throw 'Run ./scripts/Test-Nma2Resources.ps1 -UpdateAccessors' }
        [IO.File]::WriteAllText($accessorsPath, $expected, [Text.UTF8Encoding]::new($false))
    }
}
Write-Host "Verified $count Russian strings in $($catalogs.Count) catalogs."
