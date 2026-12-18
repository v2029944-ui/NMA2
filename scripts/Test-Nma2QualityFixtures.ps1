#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Nma2Quality.ps1')

function Test-Nma2CoverageBoundaries {
    $root = [IO.Directory]::CreateTempSubdirectory('nma2-coverage-')
    $summary = $env:GITHUB_STEP_SUMMARY
    try {
        $env:GITHUB_STEP_SUMMARY = $null
        $coverage = $root.CreateSubdirectory('coverage')
        $file = Join-Path $coverage.FullName 'Cobertura.xml'
        $included = 'src/NexusMods.Feature/Example.cs'
        foreach ($covered in 0,69,70,100) {
            $entries = 1..100 | ForEach-Object { '<line number="{0}" hits="{1}"/>' -f $_, [int]($_ -le $covered) }
            $classes = @(
                '<class filename="/_/{0}"><lines>{1}</lines></class>' -f $included,($entries -join '')
                '<class filename="D:\a\src\NexusMods.Feature\Example.cs"><lines><line number="100" hits="0"/></lines></class>'
                '<class filename="/_/src/NexusMods.Other/Example.cs"><lines><line number="70" hits="1"/></lines></class>'
            )
            $document = '<coverage><packages><package><classes>{0}</classes></package></packages></coverage>' -f ($classes -join '')
            [IO.File]::WriteAllText($file, $document)
            $result = Test-Nma2Coverage -Directory $root.FullName -AddedFiles @($included)
            $row = Import-Csv (Join-Path $root.FullName 'new-files.csv')
            if ($result -ne ($covered -ge 70) -or $row.Lines -ne 100 -or $row.Covered -ne $covered) {
                throw "Incorrect line merging or coverage decision for $covered/100"
            }
        }
        [IO.File]::WriteAllText($file, '<coverage/>')
        $rejected = $false
        try { $null = Test-Nma2Coverage -Directory $root.FullName -AddedFiles @($included) }
        catch { $rejected = $_.Exception.Message.StartsWith('No instrumented') }
        if (!$rejected) { throw 'Empty coverage must fail.' }
    }
    finally {
        $env:GITHUB_STEP_SUMMARY = $summary
        foreach ($path in 'coverage/Cobertura.xml','new-files.csv') {
            $temporary = Join-Path $root.FullName $path
            if (Test-Path -LiteralPath $temporary) { [IO.File]::Delete($temporary) }
        }
        if ($coverage) { $coverage.Delete() }
        $root.Delete()
    }
}
Test-Nma2CoverageBoundaries
