#Requires -Version 7.2
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$source = Join-Path $PSScriptRoot '../src'
$catalogs = @(Get-Item "$source/NexusMods.Localization/Resources/UiText.resx") +
            @(Get-ChildItem "$source/*/Resources/Language.resx" -File)
$cultures = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($culture in 'de','fr','it','pl','pt-BR','ru','tr-TR','uk') { [void]$cultures.Add($culture) }

function Read-Nma2Labels([string] $Path) {
    $document = [xml][IO.File]::ReadAllText($Path)
    $result = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($node in $document.SelectNodes('/root/data')) {
        $key = $node.GetAttribute('name')
        $label = $node.SelectSingleNode('value').InnerText
        if ([string]::IsNullOrWhiteSpace($key) -or [string]::IsNullOrWhiteSpace($label)) {
            throw "Empty resource in $Path ($key)"
        }
        $result.Add($key, $label)
    }
    if (!$result.Count) { throw "No labels in $Path" }
    return $result
}

function Get-Nma2Placeholders([string] $Text) {
    # Positional format items retain the exact format and count. Diagnostic prose can
    # refer to the same named parameter several times, in any order.
    $found = [Collections.Generic.List[string]]::new()
    $named = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $pattern = '\{[^{}]+\}'
    if ([regex]::Replace($Text, $pattern, '') -match '[{}]') { throw "Unpaired braces in $Text" }
    foreach ($match in [regex]::Matches($Text, $pattern)) {
        if ([char]::IsDigit($match.Value[1]) -or $named.Add($match.Value)) { $found.Add($match.Value) }
    }
    $found.Sort([StringComparer]::Ordinal)
    return $found -join ' '
}

foreach ($file in $catalogs) {
    $prefix = $file.BaseName + '.'
    foreach ($translation in Get-ChildItem -LiteralPath $file.DirectoryName -File -Filter "$prefix*.resx") {
        [void]$cultures.Add($translation.BaseName.Substring($prefix.Length))
    }
}

$verified = 0
foreach ($file in $catalogs) {
    $neutral = Read-Nma2Labels $file.FullName
    $patterns = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($key in $neutral.Keys) { $patterns.Add($key, (Get-Nma2Placeholders $neutral[$key])) }
    foreach ($culture in $cultures) {
        $path = Join-Path $file.DirectoryName "$($file.BaseName).$culture.resx"
        $labels = Read-Nma2Labels $path
        $unchanged = [Collections.Generic.List[string]]::new()
        foreach ($key in $neutral.Keys) {
            if (!$labels.ContainsKey($key)) { throw "Missing $key in $path" }
            $label = $labels[$key]
            if (![string]::Equals((Get-Nma2Placeholders $label), $patterns[$key], [StringComparison]::Ordinal)) {
                throw "Placeholder mismatch in $path ($key)"
            }
            foreach ($link in [regex]::Matches($neutral[$key], '\]\(https?://[^)]+\)')) {
                if (!$label.Contains($link.Value, [StringComparison]::Ordinal)) { throw "Missing link in $path ($key)" }
            }
            if ([string]::Equals($label, $neutral[$key], [StringComparison]::Ordinal) -and $label -cmatch '[A-Za-z]') {
                $unchanged.Add($key)
            }
        }
        if ($labels.Count -ne $neutral.Count) { throw "Unexpected keys in $path" }
        if ($unchanged.Count) {
            Write-Warning "$($file.BaseName) $culture matches English. Review these keys, including names and units: $($unchanged -join ', ')"
        }
        $verified += $labels.Count
    }
}
Write-Host "Verified $verified translations in $($cultures.Count) languages and $($catalogs.Count) catalogs."
