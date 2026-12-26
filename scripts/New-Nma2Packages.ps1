#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Full,
    [Parameter(Mandatory)] [string] $Light,
    [Parameter(Mandatory)] [string] $Distribution,
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+$')] [string] $Version,
    [ValidatePattern('^[a-f0-9]{40}$')] [string] $SourceRevision,
    [string] $Symbols = (Join-Path $PSScriptRoot '../src/NexusMods.App/bin/Release/net10.0/win-x64'),
    [switch] $Dd2Preview,
    [switch] $RequireSignature
)

$ErrorActionPreference = 'Stop'
$Full = (Resolve-Path -LiteralPath $Full).Path
$Light = (Resolve-Path -LiteralPath $Light).Path
$Symbols = (Resolve-Path -LiteralPath $Symbols).Path
$Distribution = [IO.Path]::GetFullPath($Distribution, $PWD.Path)
if ((Test-Path -LiteralPath $Distribution) -and (Get-ChildItem -Force -LiteralPath $Distribution)) {
    throw "Distribution directory must be empty ($Distribution)"
}

# A portable PDB with the expected name can be stale. Match the CodeView identifier AND
# timestamp embedded in the DLL, then inspect the actual Source Link record in the PDB.
function Test-Nma2Symbols([string] $Assembly, [string] $Symbol) {
    $pe = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($Assembly))
    $pdb = $null
    try {
        $pdb = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream([IO.File]::OpenRead($Symbol))
        $reader = $pdb.GetMetadataReader()
        $id = [Reflection.Metadata.BlobContentId]::new($reader.DebugMetadataHeader.Id)
        $entry = $pe.ReadDebugDirectory() | Where-Object Type -eq 'CodeView'
        if (!$entry -or $pe.ReadCodeViewDebugDirectoryData($entry).Guid -ne $id.Guid -or $entry.Stamp -ne $id.Stamp) {
            throw "Symbols do not match $Assembly"
        }
        $codeView = $pe.ReadCodeViewDebugDirectoryData($entry)
        $localPath = '^(?:[a-zA-Z]:|\\|/(?!_/))'
        if ($codeView.Path -match $localPath) { throw "Local symbol path in $Assembly" }
        foreach ($document in $reader.Documents) {
            if ($reader.GetString($reader.GetDocument($document).Name) -match $localPath) {
                throw "Local document path in $Symbol"
            }
        }
        if (!$SourceRevision) { return }
        foreach ($handle in $reader.CustomDebugInformation) {
            $info = $reader.GetCustomDebugInformation($handle)
            if ($reader.GetGuid($info.Kind) -ne 'cc110556-a091-4d38-9fec-25ab9a351a6a') { continue }
            $map = [Text.Encoding]::UTF8.GetString($reader.GetBlobBytes($info.Value)) | ConvertFrom-Json -AsHashtable
            if ($map.documents.Keys | Where-Object { $_ -match '^[A-Za-z]:|^\\\\' }) {
                throw "Local source paths found in $Symbol"
            }
            if ($map.documents.Values | Where-Object { $_ -match "^https://raw\.githubusercontent\.com/[^/]+/[^/]+/$SourceRevision/\*" }) {
                return
            }
        }
        throw "Source Link for $SourceRevision not found in $Symbol"
    } finally {
        if ($pdb) { $pdb.Dispose() }
        $pe.Dispose()
    }
}

function Write-Nma2Archive([string] $Name, [string] $Base, [IO.FileInfo[]] $Files) {
    $output = Join-Path $Distribution $Name
    $zip = [IO.Compression.ZipFile]::Open($output, [IO.Compression.ZipArchiveMode]::Create)
    try {
        [string[]] $paths = $Files | ForEach-Object { [IO.Path]::GetRelativePath($Base, $_.FullName).Replace('\','/') }
        [Array]::Sort($paths, [StringComparer]::Ordinal)
        foreach ($path in $paths) {
            if ($path.StartsWith('../') -or [IO.Path]::IsPathRooted($path)) { throw "Invalid entry $path" }
            $entry = $zip.CreateEntry($path, [IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
            $source = [IO.File]::OpenRead((Join-Path $Base $path))
            try {
                $stream = $entry.Open()
                try { $source.CopyTo($stream) } finally { $stream.Dispose() }
            } finally { $source.Dispose() }
        }
    } finally { $zip.Dispose() }
}

& "$PSScriptRoot/Test-Nma2Package.ps1" -Directory $Full -CheckEngine
& "$PSScriptRoot/Test-Nma2CatalogAssembly.ps1" -Directory $Light -IncludeInstallers
$runtime = (Get-Content -Raw -LiteralPath "$Light/NMA2.runtimeconfig.json" | ConvertFrom-Json).runtimeOptions
$frameworks = @($runtime.framework) + @($runtime.frameworks)
if ('Microsoft.NETCore.App' -notin $frameworks.name -or (Test-Path -LiteralPath "$Light/coreclr.dll")) {
    throw 'The smaller package must use the installed .NET runtime.'
}
$standalone = (Get-Content -Raw -LiteralPath "$Full/NMA2.runtimeconfig.json" | ConvertFrom-Json).runtimeOptions
if ($runtime.configProperties.'NMA2.FrameworkDependent' -isnot [bool] -or
    !$runtime.configProperties.'NMA2.FrameworkDependent' -or $standalone.configProperties.'NMA2.FrameworkDependent') {
    throw 'The two archives must select their own update package in NMA2.runtimeconfig.json.'
}
# Require all non-runtime content in both builds. Only SDK runtime files and generated
# .NET host metadata may differ. In particular no native library or display resource may be lost.
$fullDeps = Get-Content -Raw -LiteralPath "$Full/NMA2.deps.json" | ConvertFrom-Json -AsHashtable
$runtimeFiles = @{}
foreach ($target in $fullDeps.targets.Values) {
    foreach ($key in $target.Keys) {
        if ($fullDeps.libraries[$key].type -ne 'runtimepack') { continue }
        foreach ($kind in @('runtime','native','resources')) {
            foreach ($file in $target[$key][$kind].Keys) { $runtimeFiles[[IO.Path]::GetFileName($file)] = $true }
        }
    }
}

$fullFiles = Get-ChildItem -File -Force -Recurse -LiteralPath $Full
$lightFiles = Get-ChildItem -File -Force -Recurse -LiteralPath $Light
foreach ($file in $lightFiles) {
    $relative = [IO.Path]::GetRelativePath($Light, $file.FullName)
    if (!$file.Length -or !(Test-Path -LiteralPath (Join-Path $Full $relative) -PathType Leaf)) {
        throw "Unexpected file in light package ($relative)"
    }
}
foreach ($file in $fullFiles) {
    $relative = [IO.Path]::GetRelativePath($Full, $file.FullName)
    if ($runtimeFiles.ContainsKey($file.Name) -or $relative.StartsWith('licenses\nuget-Microsoft.NETCore.App.Runtime.')) { continue }
    if (!(Test-Path -LiteralPath (Join-Path $Light $relative) -PathType Leaf)) {
        throw "Missing file in light package ($relative)"
    }
}
if ($RequireSignature) {
    foreach ($folder in @($Full, $Light)) {
        foreach ($file in @('NMA2.exe','nma2-engine.exe','nma2_match.dll')) {
            if ((Get-AuthenticodeSignature -LiteralPath "$folder/$file").Status -ne 'Valid') {
                throw "No valid Authenticode signature on $folder/$file"
            }
        }
    }
}

$matching = foreach ($project in $fullDeps.libraries.Keys) {
    if ($fullDeps.libraries[$project].type -ne 'project') { continue }
    foreach ($target in $fullDeps.targets.Values) {
        foreach ($name in $target[$project].runtime.Keys) {
            if ($name -notmatch '^(NMA2|NexusMods\..+)\.dll$') { continue }
            $symbol = Get-Item -LiteralPath (Join-Path $Symbols ([IO.Path]::ChangeExtension($name, '.pdb')))
            Test-Nma2Symbols (Join-Path $Full $name) $symbol.FullName
            Test-Nma2Symbols (Join-Path $Light $name) $symbol.FullName
            $symbol
        }
    }
}
if ('NMA2.pdb' -notin $matching.Name -or 'NexusMods.App.UI.pdb' -notin $matching.Name) {
    throw 'Missing application debug symbols.'
}
[IO.Directory]::CreateDirectory($Distribution) | Out-Null
$stem = "NMA2-$Version"
if ($Dd2Preview) { $stem += '-dd2-preview' }
Write-Nma2Archive "$stem-win-x64-selfcontained.zip" $Full $fullFiles
Write-Nma2Archive "$stem-win-x64-framework-dependent.zip" $Light $lightFiles
Write-Nma2Archive "$stem-symbols.zip" $Symbols $matching
Copy-Item -LiteralPath "$Full/BUILD-DATA.txt" -Destination $Distribution
$lines = Get-ChildItem -File -LiteralPath $Distribution | Sort-Object Name | ForEach-Object {
    "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)"
}
[IO.File]::WriteAllLines((Join-Path $Distribution 'SHA256SUMS'), [string[]]$lines)
Write-Host "Checked $($matching.Count) portable symbol files against both packages."
