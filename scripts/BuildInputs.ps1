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

# Only run on reviewed inputs. Domain lookup uses the first ID per domain, so keep source order.
function Write-Nma2GameSnapshot([string] $Source, [string] $Destination) {
    $json = [Text.Json.JsonDocument]::Parse([IO.File]::ReadAllText($Source))
    try {
        $rows = [Collections.Generic.List[string]]::new()
        $ids = [Collections.Generic.HashSet[uint32]]::new()
        foreach ($entry in $json.RootElement.EnumerateArray()) {
            $fields = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            foreach ($field in $entry.EnumerateObject()) {
                if (!$fields.Add($field.Name)) { throw "Duplicate field: $($field.Name)" }
            }
            $id = $entry.GetProperty('id').GetUInt32()
            $domain = $entry.GetProperty('domain_name').GetString()
            if (!$ids.Add($id) -or !$id -or [string]::IsNullOrWhiteSpace($domain)) {
                throw "Invalid or duplicate game ID or missing domain: $id"
            }
            $quoted = [Text.Json.JsonSerializer]::Serialize($domain, [string])
            $rows.Add('{"id":' + $id.ToString([Globalization.CultureInfo]::InvariantCulture) + ',"domain_name":' + $quoted + '}')
        }
        if (!$rows.Count) { throw 'Empty games.json' }
        [IO.File]::WriteAllText($Destination, "[`n" + ($rows -join ",`n") + "`n]`n", [Text.UTF8Encoding]::new($false))
    } finally { $json.Dispose() }
}

function Get-Nma2BuildData([string] $Project, [string] $Name, [string] $SourceUrl, [string] $Expected,
                           [string] $DataDirectory, [bool] $Offline) {
    if ($Expected -cnotmatch '^[A-F0-9]{64}$') { throw "Missing SHA-256 pin for $Name" }
    $directory = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot "../src/$Project/obj"))
    $file = Join-Path $directory $Name
    [IO.Directory]::CreateDirectory($directory) | Out-Null
    $source = if ($DataDirectory) { Join-Path $DataDirectory $Name } else { $file }
    if ($Name -eq 'games.json') {
        $snapshot = Join-Path $PSScriptRoot '../data/games.json'
        $null = Test-Nma2DataFile $snapshot $Name $Expected
        if ($DataDirectory) {
            # Older offline bundles contain the complete Nexus response. Accept only its pinned bytes.
            $pins = ([xml][IO.File]::ReadAllText("$PSScriptRoot/../data/BuildInputs.props")).Project.PropertyGroup
            $provided = (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash
            if ($provided -cne $Expected -and $provided -cne $pins.GamesJsonSourceSha256) {
                throw "SHA-256 mismatch for $Name in -DataDirectory"
            }
        }
        $source = $snapshot
    }
    if ($source -ne $file -or ![IO.File]::Exists($file)) {
        $staging = "$file.$([guid]::NewGuid().ToString('N')).tmp"
        try {
            if ($source -ne $file) {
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
    $source = Join-Path $DataDirectory 'games.json'
    $data.GamesJsonSourceSha256 = Test-Nma2DataFile $source 'games.json' ''
    $data.HashesDatabaseSha256 = Test-Nma2DataFile (Join-Path $DataDirectory 'games_hashes_db.zip') 'games_hashes_db.zip' ''
    $snapshot = Join-Path (Split-Path -Parent $Manifest) 'games.json'
    $staging = "$snapshot.$([guid]::NewGuid().ToString('N')).tmp"
    try {
        Write-Nma2GameSnapshot $source $staging
        $data.GamesJsonSha256 = Test-Nma2DataFile $staging 'games.json' ''
        [IO.File]::Move($staging, $snapshot, $true)
        $pins.Save($Manifest)
    } finally {
        if ([IO.File]::Exists($staging)) { [IO.File]::Delete($staging) }
    }
    Write-Host 'Review data/BuildInputs.props, including source URLs, before committing the change.'
}
