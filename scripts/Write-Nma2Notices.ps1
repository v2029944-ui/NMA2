#Requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string] $Destination, [Parameter(Mandatory)][string] $HostTriple)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$licenses = Join-Path $Destination 'licenses'
[IO.Directory]::CreateDirectory($licenses) | Out-Null
$linux = $HostTriple -ceq 'x86_64-unknown-linux-gnu'
$osName = if ($linux) { 'Linux' } else { 'Windows' }
$runtime = if ($linux) { 'linux-x64' } else { 'win-x64' }
$props = [xml][IO.File]::ReadAllText((Join-Path $root 'Directory.Build.props'))
$version = $props.SelectSingleNode('/Project/PropertyGroup/Version').InnerText
$smapi = $props.SelectSingleNode('/Project/PropertyGroup/Nma2SmapiRevision').InnerText
$notices = [Collections.Generic.List[string]]::new()
$notices.AddRange([string[]]@(
    "NMA2 $version | $osName x64",
    'Independent modification of Nexus Mods App, licensed under GPL-3.0. See LICENSE.md.',
    'Upstream https://github.com/Nexus-Mods/NexusMods.App/tree/48284f38c2d91e53904b41093090fbaa8b5113ed',
    'Skyrim SE thumbnail | Adapted from Skyrim logo.png (Bethesda Software, uploaded by Endry ondrop).',
    'Source https://commons.wikimedia.org/wiki/File:Skyrim_logo.png',
    'White silhouette redrawn on a black background with extra padding. Icon adaptation under CC BY-SA 4.0.',
    'https://creativecommons.org/licenses/by-sa/4.0/ | Game trademarks belong to their respective owners.',
    'SMAPI Toolkit, Pathoschild and contributors, LGPL-3.0. See licenses/SMAPI.txt.',
    "SMAPI source https://github.com/Pathoschild/SMAPI/tree/$smapi",
    "7-Zip 26.06 by Igor Pavlov. See runtimes/$runtime/native/License.txt.",
    '7-Zip source https://github.com/ip7z/7zip/releases/tag/26.06',
    '',
    'The following inventory uses package authors, copyrights, license expressions,',
    'and source links from the resolved package metadata. Distributed notices and',
    'license files, where supplied in the packages, are in the licenses directory.',
    '',
    'NuGet and .NET runtime'
))
Copy-Item -LiteralPath "$root/extern/SMAPI/LICENSE.txt" -Destination "$licenses/SMAPI.txt"
if ($linux) {
    $notices.Add('AppImage runtime (AppImage only). See licenses/AppImage-LICENSE.txt.')
    $notices.Add('Source https://github.com/AppImage/type2-runtime/tree/20251108')
    Copy-Item -LiteralPath "$root/docs/nma2/AppImage-LICENSE.txt" -Destination $licenses
}

function Copy-NoticeFiles([string] $Folder, [string] $Tag, [string] $ExplicitFile) {
    $items = @(Get-ChildItem -LiteralPath $Folder -File | Where-Object {
        $_.Name -match '^(licen[cs]e|notice|copying|copyright|third[-_. ]?party)([-._ ]|$)' -and
        $_.Extension -in @('', '.md', '.txt', '.rst', '.html', '.mit', '.apache')
    })
    if ($ExplicitFile) {
        $path = [IO.Path]::GetFullPath((Join-Path $Folder $ExplicitFile))
        if (!$path.StartsWith($Folder + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw "License outside package $Tag"
        }
        if ([IO.File]::Exists($path)) { $items += Get-Item -LiteralPath $path }
    }
    foreach ($item in ($items | Sort-Object -Property FullName -Unique)) {
        $suffix = if ($item.Extension -in @('.txt', '.md')) { '' } else { '.txt' }
        $outputName = "$Tag-$($item.Name)$suffix"
        Copy-Item -LiteralPath $item.FullName -Destination (Join-Path $licenses $outputName)
    }
}

$assets = Get-Content -LiteralPath "$root/src/NexusMods.App/obj/project.assets.json" -Raw | ConvertFrom-Json -AsHashtable
$deps = Get-Content -LiteralPath "$Destination/NMA2.deps.json" -Raw | ConvertFrom-Json -AsHashtable
foreach ($key in ($deps.libraries.Keys | Sort-Object)) {
    $item = $deps.libraries[$key]
    if ($item.type -notin @('package','runtimepack')) { continue }
    $name, $version = ($key -replace '^runtimepack\.','') -split '/',2
    $relative = "$name/$version".ToLowerInvariant()
    $folder = $null
    foreach ($prefix in $assets.packageFolders.Keys) {
        $candidate = Join-Path $prefix $relative
        if (Test-Path -LiteralPath $candidate -PathType Container) { $folder = $candidate; break }
    }
    if (!$folder) { throw "Missing package metadata for $name $version" }
    $spec = Get-ChildItem -LiteralPath $folder -Filter '*.nuspec' -File | Select-Object -First 1
    $xml = [xml][IO.File]::ReadAllText($spec.FullName)
    $package = $xml.package.metadata
    $node = $package.SelectSingleNode("*[local-name()='license']")
    $file = ''
    $license = $package.licenseUrl
    if ($node) {
        $license = $node.InnerText
        if ($node.GetAttribute('type') -eq 'file') { $file = $license }
    }
    if (!$license) { $license = 'See package and source' }
    $notices.Add("")
    $notices.Add("$name $version | $($package.authors) | $license")
    if ($package.copyright) { $notices.Add([string]$package.copyright) }
    $notices.Add("https://www.nuget.org/packages/$name/$version")
    if ($package.repository.url) { $notices.Add("$($package.repository.url) $($package.repository.commit)".TrimEnd()) }
    Copy-NoticeFiles $folder "nuget-$name-$version" $file
}

$notices.Add("")
$notices.Add("Rust dependencies for $HostTriple")
$data = & cargo metadata --manifest-path "$root/native/nma2-engine/Cargo.toml" --offline --locked --format-version 1 --filter-platform $HostTriple
if ($LASTEXITCODE) { throw 'Cannot retrieve Rust package metadata' }
$metadata = ($data -join '') | ConvertFrom-Json -AsHashtable -Depth 100
foreach ($package in ($metadata.packages | Sort-Object name,version)) {
    if (!$package.source) { continue }
    $notices.Add("")
    $notices.Add("$($package.name) $($package.version) | $($package.license)")
    if ($package.authors) { $notices.Add($package.authors -join ', ') }
    $notices.Add("https://crates.io/crates/$($package.name)/$($package.version)")
    Copy-NoticeFiles (Split-Path -Parent $package.manifest_path) "cargo-$($package.name)-$($package.version)" $package.license_file
}
[IO.File]::WriteAllLines((Join-Path $Destination 'THIRD-PARTY-NOTICES.txt'), [string[]]$notices)
