#Requires -Version 7.2
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Nma2Quality.ps1')

function Test-Nma2AnalysisResults {
    $root = [IO.Directory]::CreateTempSubdirectory('nma2-analysis-')
    $project = 'NexusMods.Example'
    $file = "src/$project/Example.cs"
    $report = Join-Path $root.FullName "$project.json"
    $summary = Join-Path $root.FullName 'new-warnings.txt'
    $inputSet = @{
        Directory = $root.FullName
        Projects = @($project)
        Delta = @{ $file = @{ Added = $false; Ranges = @(, @(7, 9)) } }
    }
    $sample = @{
        file = "/_/$file"
        line = 6
        last = 7
        severity = 'Warning'
        rule = 'CA1305'
        message = 'Diagnostic crossing a changed line'
    }
    function Assert-Nma2AnalysisRejected([string] $Contents, [string] $Reason) {
        [IO.File]::WriteAllText($report, $Contents)
        $rejected = $false
        try { Test-Nma2Findings @inputSet }
        catch {
            if (!$_.Exception.Message.StartsWith($Reason)) { throw }
            $rejected = $true
        }
        if (!$rejected) { throw "Accepted invalid report or diagnostic. Expected $Reason" }
    }

    try {
        $found = 'Warnings or errors found'
        Assert-Nma2AnalysisRejected (ConvertTo-Json -InputObject @($sample)) $found
        if ([IO.File]::ReadAllText($summary) -notmatch 'Example.cs\(6\): CA1305') {
            throw 'Missing warning spanning the changed line.'
        }

        foreach ($contents in '[]', '  [  ]  ') {
            [IO.File]::WriteAllText($report, $contents)
            Test-Nma2Findings @inputSet
            if (![IO.File]::Exists($summary) -or [IO.File]::ReadAllBytes($summary).Length -ne 0) {
                throw 'Clean run kept old diagnostics.'
            }
        }

        $sample.last = 6
        [IO.File]::WriteAllText($report, (ConvertTo-Json -InputObject @($sample)))
        Test-Nma2Findings @inputSet
        if ([IO.File]::ReadAllBytes($summary).Length -ne 0) { throw 'Incorrect overlap.' }
        $inputSet.Delta[$file].Added = $true
        Assert-Nma2AnalysisRejected (ConvertTo-Json -InputObject @($sample)) $found

        $sample.file = ''
        foreach ($rule in 'AD0001', 'CS8032', 'CS8034', 'CS0103') {
            $sample.rule = $rule
            $sample.severity = if ($rule -eq 'CS0103') { 'Error' } else { 'Warning' }
            Assert-Nma2AnalysisRejected (ConvertTo-Json -InputObject @($sample)) $found
        }

        foreach ($bad in '', 'null', '{}', '[{}]', '[null]', '[', '[1]', '["sample"]') {
            Assert-Nma2AnalysisRejected $bad 'Invalid analysis report'
        }
        $sample.line = 7
        $sample.last = 6
        Assert-Nma2AnalysisRejected (ConvertTo-Json -InputObject @($sample)) 'Invalid analysis report'
    }
    finally {
        foreach ($path in @($report, $summary)) {
            if ([IO.File]::Exists($path)) { [IO.File]::Delete($path) }
        }
        $root.Delete()
    }
}

Test-Nma2AnalysisResults
Write-Host 'Verified changed-line reporting, replacement of stale findings and rejection of invalid reports.'
