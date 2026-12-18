#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Candidate,
    [Parameter(Mandatory)] [string] $Binaries,
    [Parameter(Mandatory)] [ValidatePattern('\Av[0-9]+\.[0-9]+\.[0-9]+\z')] [string] $Tag,
    [Parameter(Mandatory)] [ValidatePattern('\A[a-f0-9]{40}\z')] [string] $SourceRevision,
    [Parameter(Mandatory)] [ValidatePattern('\S')] [string] $Publisher,
    [Parameter(Mandatory)] [string] $Stage,
    [Parameter(Mandatory)] [string] $Distribution
)

$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Authenticode verification requires Windows.' }
if (Test-Path -LiteralPath $Stage) { throw 'Use a fresh staging directory.' }
$version = $Tag.Substring(1)
$stem = "NMA2-$version"
$bundles = [ordered]@{
    ci = "$stem-win-x64-selfcontained.zip"
    'ci-framework-dependent' = "$stem-win-x64-framework-dependent.zip"
    symbols = "$stem-symbols.zip"
}

# Both artifacts must belong to this workflow run. Never accept file paths
# from the downloaded manifest or infer the tag from an executable.
$manifest = @(Get-Content -LiteralPath "$Candidate/SHA256SUMS")
if ($manifest.Count -ne ($bundles.Count + 1)) { throw 'Unexpected number of candidate files.' }
foreach ($file in @('BUILD-DATA.txt') + $bundles.Values) {
    $hash = (Get-FileHash -LiteralPath "$Candidate/$file" -Algorithm SHA256).Hash.ToLowerInvariant()
    if ("$hash  $file" -cnotin $manifest) { throw "Candidate checksum mismatch for $file" }
}
$build = Get-Content -LiteralPath "$Candidate/BUILD-DATA.txt"
if ($build[0] -cne "NMA2 $version win-x64" -or $build[1] -cne "Source $SourceRevision") {
    throw 'Candidate does not match the clean release revision.'
}
$metadataHash = (Get-FileHash -LiteralPath "$Candidate/BUILD-DATA.txt" -Algorithm SHA256).Hash
foreach ($folder in $bundles.Keys) {
    $source = Join-Path $Candidate $bundles[$folder]
    $destination = Join-Path $Stage $folder
    [IO.Compression.ZipFile]::ExtractToDirectory($source, $destination)
    if ($folder -eq 'symbols') { continue }
    if ((Get-FileHash -LiteralPath "$destination/BUILD-DATA.txt" -Algorithm SHA256).Hash -ne $metadataHash) {
        throw "Mismatched build metadata in $folder"
    }
    foreach ($name in @('NMA2.exe', 'nma2-engine.exe', 'nma2_match.dll')) {
        $signed = Join-Path $Binaries "$folder/$name"
        $signature = Get-AuthenticodeSignature -LiteralPath $signed
        if ($signature.Status -ne 'Valid' -or $signature.SignatureType -ne 'Authenticode' -or
            !$signature.TimeStamperCertificate -or
            $signature.SignerCertificate.GetNameInfo('SimpleName', $false) -cne $Publisher) {
            throw "Missing or invalid timestamped signature from the expected publisher on $folder/$name"
        }
        Copy-Item -LiteralPath $signed -Destination "$destination/$name"
    }
}
& "$PSScriptRoot/New-Nma2Packages.ps1" -Full "$Stage/ci" -Light "$Stage/ci-framework-dependent" `
    -Symbols "$Stage/symbols" -Version $version -Distribution $Distribution `
    -SourceRevision $SourceRevision -RequireSignature
