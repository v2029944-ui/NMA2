#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string] $Directory,
    [switch] $IncludeInstallers
)
$ErrorActionPreference = 'Stop'

$package = (Resolve-Path -LiteralPath $Directory).Path
$keys = Get-Content -LiteralPath "$PSScriptRoot/../data/LocalizationKeys-0.5.2.txt" -Encoding utf8
if (!$keys.Count) { throw 'Missing legacy key inventory' }

function Test-Nma2CompiledCatalog([string] $Project, [string] $Name, [string[]] $PreviousKeys = @()) {
    $folder = Join-Path $PSScriptRoot "../src/$Project/Resources"
    $checked = 0
    foreach ($file in Get-ChildItem -LiteralPath $folder -Filter "$Name*.resx" -File) {
        $culture = $file.BaseName.Substring($Name.Length).TrimStart('.')
        $assemblyName = if ($culture) { "$Project.resources" } else { $Project }
        $relative = if ($culture) { "$culture/$assemblyName.dll" } else { "$assemblyName.dll" }
        $path = Join-Path $package $relative
        $expected = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        $xml = [xml] [IO.File]::ReadAllText($file.FullName)
        foreach ($node in $xml.SelectNodes('/root/data')) {
            $value = $node.SelectSingleNode('value').InnerText
            $expected.Add($node.GetAttribute('name'), $value)
            $note = $node.SelectSingleNode('comment')
            if ($note -and $note.InnerText.StartsWith('Original key: ', [StringComparison]::Ordinal)) {
                $alias = $note.InnerText.Substring('Original key: '.Length).Split([char]10)[0].TrimEnd([char]13)
                $expected.Add($alias, $value)
            }
        }

        # Inspect the actual stream, without the normal ResourceManager parent fallback.
        $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($path))
        if ($assembly.GetName().Name -cne $assemblyName -or $assembly.GetName().CultureName -cne $culture) {
            throw "Unexpected assembly identity in $relative"
        }
        $streamName = "$Project.Resources.$($file.BaseName).resources"
        $stream = $assembly.GetManifestResourceStream($streamName)
        if (!$stream) { throw "Missing $streamName in $relative" }
        $actual = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        try {
            $reader = [Resources.ResourceReader]::new($stream)
            try {
                $rows = $reader.GetEnumerator()
                while ($rows.MoveNext()) {
                    if ($rows.Value -isnot [string]) { throw "Non-string label in $relative ($($rows.Key))" }
                    $actual.Add($rows.Key, $rows.Value)
                }
            } finally { $reader.Dispose() }
        } finally { $stream.Dispose() }

        if (!$actual.Count -or $actual.Count -ne $expected.Count) { throw "Resource count mismatch in $relative" }
        foreach ($pair in $expected.GetEnumerator()) {
            if (!$actual.ContainsKey($pair.Key) -or ![string]::Equals($actual[$pair.Key], $pair.Value, [StringComparison]::Ordinal)) {
                throw "Missing or changed translation in $relative ($($pair.Key))"
            }
        }
        foreach ($key in $PreviousKeys) {
            if (!$actual.ContainsKey($key)) { throw "Missing 0.5.2 resource in $relative ($key)" }
        }
        $checked += $actual.Count
    }
    if (!$checked) { throw "No compiled catalog found for $Project" }
    Write-Host "Verified $checked compiled labels for $Project, including $($PreviousKeys.Count) legacy keys per language."
}

Test-Nma2CompiledCatalog 'NexusMods.Localization' 'UiText' $keys
if ($IncludeInstallers) {
    Test-Nma2CompiledCatalog 'NexusMods.Games.AdvancedInstaller.UI' 'Language'
    Test-Nma2CompiledCatalog 'NexusMods.Games.FOMOD.UI' 'Language'
}
