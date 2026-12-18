#Requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Destination)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath "$PSScriptRoot/..").Path
$target = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Destination)
if ([IO.Path]::GetExtension($target) -ine '.zip') { throw 'Choose a new .zip file' }
& "$PSScriptRoot/Test-Nma2Resources.ps1"
& "$PSScriptRoot/Test-Nma2Translations.ps1"

# Include only the reviewed RESX paths. Do not copy the parent directories or project files.
$catalogs = @(
    'src/NexusMods.Localization/Resources/UiText'
    'src/NexusMods.Games.AdvancedInstaller.UI/Resources/Language'
    'src/NexusMods.Games.FOMOD.UI/Resources/Language'
)
$files = @('docs/nma2/TRANSLATION.md') + @(foreach ($base in $catalogs) {
    "$base.resx"
    foreach ($culture in 'de','fr','it','pl','pt-BR','ru','tr-TR','uk') { "$base.$culture.resx" }
})

$buffer = [IO.MemoryStream]::new()
try {
    $archive = [IO.Compression.ZipArchive]::new($buffer, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        foreach ($name in $files) {
            $file = Get-Item -LiteralPath (Join-Path $root $name)
            if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Unexpected link at $name" }
            $entry = $archive.CreateEntry($name)
            $entry.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
            $stream = $entry.Open()
            try {
                $source = $file.OpenRead()
                try { $source.CopyTo($stream) } finally { $source.Dispose() }
            } finally { $stream.Dispose() }
        }
    } finally { $archive.Dispose() }

    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
    $output = [IO.File]::Open($target, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { $buffer.WriteTo($output) } finally { $output.Dispose() }
} finally { $buffer.Dispose() }
Write-Host "Saved $($files.Count) translation files to $target"
