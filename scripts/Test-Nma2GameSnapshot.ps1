#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/BuildInputs.ps1"
$data = "$PSScriptRoot/../data"
$pins = ([xml][IO.File]::ReadAllText("$data/BuildInputs.props")).Project.PropertyGroup
$temp = [IO.Directory]::CreateTempSubdirectory('nma2-games-')
try {
    $source = Join-Path $temp.FullName 'games.json'
    $out = Join-Path $temp.FullName 'snapshot.json'
    $null = Test-Nma2DataFile "$data/games.json" 'games.json' $pins.GamesJsonSha256
    Write-Nma2GameSnapshot "$data/games.json" $out
    $null = Test-Nma2DataFile $out 'games.json' $pins.GamesJsonSha256

    $fixture = '[{"id":3,"domain_name":"A","downloads":42},{"id":1,"domain_name":"A"},{"id":2,"domain_name":"a"}]'
    [IO.File]::WriteAllText($source, $fixture)
    Write-Nma2GameSnapshot $source $out
    $expected = "[`n" + '{"id":3,"domain_name":"A"},' + "`n" + '{"id":1,"domain_name":"A"},' + "`n" + '{"id":2,"domain_name":"a"}' + "`n]`n"
    if ([IO.File]::ReadAllText($out) -cne $expected) { throw 'Game lookup order, domain or whitespace changed.' }
    foreach ($invalid in '[]', '[{"id":1}]', '[{"id":1,"domain_name":" "}]',
             '[{"id":1,"id":2,"domain_name":"X"}]', '[{"id":1,"domain_name":"X"},{"id":1,"domain_name":"Y"}]') {
        [IO.File]::WriteAllText($source, $invalid)
        try { Write-Nma2GameSnapshot $source $out } catch { continue }
        throw "Invalid game snapshot accepted: $invalid"
    }
} finally {
    $temp.Delete($true)
}
Write-Host 'Game snapshot content, stable order, canonical bytes and invalid inputs verified.'
