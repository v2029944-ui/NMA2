#Requires -Version 7.2
# Build inputs are validated before replacing the last good copy in obj.
function Test-Nma2DataFile([string] $File, [string] $Name, [string] $Expected) {
    if (![IO.File]::Exists($File)) { throw "Missing input $Name" }
    $hash = (Get-FileHash -LiteralPath $File -Algorithm SHA256).Hash
    if ($Expected -and $hash -cne $Expected) {
        throw "SHA-256 mismatch for $Name. Expected $Expected, got $hash. Check the source and data/BuildInputs.props."
    }
    if ($Name -eq 'games.json') {
        $json = [Text.Json.JsonDocument]::Parse([IO.File]::ReadAllText($File))
        try {
            if (!$json.RootElement.GetArrayLength()) { throw "Empty $Name" }
        } finally { $json.Dispose() }
    } else {
        $database = [IO.Compression.ZipFile]::OpenRead($File)
        try {
            if (!$database.GetEntry('CURRENT') -or !($database.Entries.Name -like '*.sst')) {
                throw "Invalid game file database in $Name"
            }
        } finally { $database.Dispose() }
    }
    return $hash
}

function Get-Nma2BuildData([string] $Project, [string] $Name, [string] $SourceUrl, [string] $Expected,
                           [string] $DataDirectory, [bool] $Offline) {
    if ($Expected -cnotmatch '^[A-F0-9]{64}$') { throw "Missing SHA-256 pin for $Name" }
    $directory = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot "../src/$Project/obj"))
    $file = Join-Path $directory $Name
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    $source = if ($DataDirectory) { Join-Path $DataDirectory $Name } else { $file }
    if ($source -ne $file -or ![IO.File]::Exists($file)) {
        $staging = "$file.$([guid]::NewGuid().ToString('N')).tmp"
        try {
            if ($DataDirectory) {
                Copy-Item -LiteralPath $source -Destination $staging
            } elseif ($Offline) {
                throw "Missing $Name. Supply a copy with -DataDirectory."
            } else {
                Invoke-WebRequest -Uri $SourceUrl -OutFile $staging -MaximumRetryCount 2 -TimeoutSec 240
            }
            $null = Test-Nma2DataFile $staging $Name $Expected
            [IO.File]::Move($staging, $file, $true)
        } finally {
            if ([IO.File]::Exists($staging)) { [IO.File]::Delete($staging) }
        }
    }
    return "$(Test-Nma2DataFile $file $Name $Expected)  $Name"
}

function Update-Nma2DataPins([string] $DataDirectory, [string] $Manifest) {
    if (!$DataDirectory) { throw '-AllowDataUpdate requires a reviewed local -DataDirectory.' }
    $pins = [xml][IO.File]::ReadAllText($Manifest)
    $data = $pins.Project.PropertyGroup
    $data.GamesJsonSha256 = Test-Nma2DataFile (Join-Path $DataDirectory 'games.json') 'games.json' ''
    $data.HashesDatabaseSha256 = Test-Nma2DataFile (Join-Path $DataDirectory 'games_hashes_db.zip') 'games_hashes_db.zip' ''
    $pins.Save($Manifest)
    Write-Host 'Review data/BuildInputs.props, including source URLs, before committing the change.'
}
