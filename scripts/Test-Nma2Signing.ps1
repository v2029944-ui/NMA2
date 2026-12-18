#Requires -Version 7.4
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$revision = '1' * 40
$root = [IO.Directory]::CreateTempSubdirectory('nma2-signature-test-')
try {
    $candidate = $root.CreateSubdirectory('candidate').FullName
    $payload = $root.CreateSubdirectory('payload').FullName
    $binaries = $root.CreateSubdirectory('binaries').FullName
    $destination = Join-Path $root.FullName 'output'
    $metadata = @('NMA2 1.2.3 win-x64', "Source $revision")
    $metadata | Set-Content -LiteralPath "$candidate/BUILD-DATA.txt"
    $metadata | Set-Content -LiteralPath "$payload/BUILD-DATA.txt"
    $null = [IO.Directory]::CreateDirectory("$binaries/ci")
    'Unsigned test file' | Set-Content -LiteralPath "$binaries/ci/NMA2.exe"
    foreach ($suffix in 'win-x64-selfcontained', 'win-x64-framework-dependent', 'symbols') {
        [IO.Compression.ZipFile]::CreateFromDirectory($payload, "$candidate/NMA2-1.2.3-$suffix.zip")
    }
    $checksums = Get-ChildItem -LiteralPath $candidate -File | ForEach-Object {
        "$((Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant())  $($_.Name)"
    }
    $checksums | Set-Content -LiteralPath "$candidate/SHA256SUMS"

    function Test-Nma2SigningRejection([string] $Message, [string] $Commit = $revision) {
        $stage = Join-Path $root.FullName ([Guid]::NewGuid().ToString('N'))
        try {
            & "$PSScriptRoot/New-Nma2SignedPackages.ps1" -Candidate $candidate -Binaries $binaries `
                -Tag v1.2.3 -SourceRevision $Commit -Publisher 'Test Publisher' -Stage $stage -Distribution $destination
        } catch {
            if ($_.Exception.Message -cne $Message) { throw }
            if (Test-Path -LiteralPath $destination) { throw 'Invalid inputs produced a distribution.' }
            return
        }
        throw "Release check accepted invalid inputs. Expected '$Message'"
    }

    Test-Nma2SigningRejection 'Missing or invalid timestamped signature from the expected publisher on ci/NMA2.exe'
    Test-Nma2SigningRejection 'Candidate does not match the clean release revision.' ('2' * 40)
    @('NMA2 1.2.4 win-x64', "Source $revision") | Set-Content -LiteralPath "$candidate/BUILD-DATA.txt"
    Test-Nma2SigningRejection 'Candidate checksum mismatch for BUILD-DATA.txt'
    $hash = (Get-FileHash -LiteralPath "$candidate/BUILD-DATA.txt").Hash.ToLowerInvariant()
    $checksums -replace '^.+  BUILD-DATA\.txt$', "$hash  BUILD-DATA.txt" | Set-Content -LiteralPath "$candidate/SHA256SUMS"
    Test-Nma2SigningRejection 'Candidate does not match the clean release revision.'
    'incomplete' | Set-Content -LiteralPath "$candidate/SHA256SUMS"
    Test-Nma2SigningRejection 'Unexpected number of candidate files.'
    Write-Host 'Checked five release rejection cases. No signing credentials used.'
} finally {
    if ($root.Parent.FullName -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        $root.Name.StartsWith('nma2-signature-test-')) {
        # Keep the original DirectoryInfo. The PowerShell provider may fail to
        # resolve a localized Windows user name when TEMP uses a short path.
        $root.Delete($true)
    }
}
