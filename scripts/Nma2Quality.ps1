# Shared by the release check and its isolated fixture tests.
function Invoke-Nma2Checked([string] $Command, [string[]] $Options) {
    & $Command @Options | Out-Host
    if ($LASTEXITCODE) { throw "$Command failed ($LASTEXITCODE)" }
}

function Get-Nma2Changes([string] $Commit) {
    $delta = @{}
    $diff = git -c core.quotepath=false diff --find-renames --no-color --no-ext-diff --unified=0 $Commit -- 'src/*.cs'
    if ($LASTEXITCODE) { throw 'Cannot read production changes.' }
    $file = $null
    foreach ($line in $diff) {
        if ($line.StartsWith('diff --git ')) { $file = $null }
        elseif ($line -match '^\+\+\+ b/(src/.+\.cs)\s*$') {
            $file = $Matches[1]
            $delta[$file] = @{ Added = $false; Ranges = [Collections.Generic.List[object]]::new() }
        }
        elseif ($file -and $line -match '^@@ -\d+(,\d+)? \+(\d+)(,(\d+))? @@') {
            $first = [int]$Matches[2]
            $count = if ($Matches[3]) { [int]$Matches[4] } else { 1 }
            if ($count) { $delta[$file].Ranges.Add(@($first, ($first + $count - 1))) }
        }
    }
    $additions = @(git -c core.quotepath=false diff --find-renames --diff-filter=A --name-only $Commit -- 'src/*.cs')
    if ($LASTEXITCODE) { throw 'Cannot identify new production files.' }
    $additions += @(git -c core.quotepath=false ls-files --others --exclude-standard -- 'src/*.cs')
    if ($LASTEXITCODE) { throw 'Cannot identify local production files.' }
    foreach ($file in $additions) { $delta[$file] = @{ Added = $true; Ranges = @() } }
    return $delta
}

function Get-Nma2SourcePath([string] $Path) {
    $name = [Uri]::UnescapeDataString($Path).Replace('\', '/')
    if ($name -match '(?:^|/)(src/NexusMods\.[^/]+/.+\.cs)$') { return $Matches[1] }
}

function Test-Nma2Coverage([string] $Directory, [string[]] $AddedFiles) {
    $file = Join-Path $Directory 'coverage/Cobertura.xml'
    $report = [xml][IO.File]::ReadAllText($file)
    if (!$report.coverage.packages.package) { throw 'No instrumented application code in the merged coverage report.' }
    $lines = @{}
    foreach ($path in $AddedFiles) { $lines[$path] = @{} }
    foreach ($class in $report.SelectNodes('//class[@filename]')) {
        $path = Get-Nma2SourcePath $class.filename
        if (!$path -or !$lines.ContainsKey($path)) { continue }
        foreach ($line in $class.SelectNodes('lines/line')) {
            $lines[$path][$line.number] = $lines[$path][$line.number] -or ([long]$line.hits -gt 0)
        }
    }
    Add-Nma2MissingPoints $lines
    $total = 0
    $covered = 0
    $table = foreach ($path in $AddedFiles) {
        $points = $lines[$path]
        $hits = @($points.Values | Where-Object { $_ }).Count
        $total += $points.Count
        $covered += $hits
        [pscustomobject]@{ File = $path; Lines = $points.Count; Covered = $hits }
    }
    $table | Export-Csv (Join-Path $Directory 'new-files.csv')
    $summary = if ($total) {
        'New C# files — {0:P2} line coverage ({1}/{2})' -f ($covered / $total), $covered, $total
    } else { 'No new executable C# lines.' }
    Write-Host $summary
    if ($env:GITHUB_STEP_SUMMARY) { Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -Value "### $summary" }
    return ($covered * 100 -ge $total * 70)
}

function Add-Nma2MissingPoints([hashtable] $Lines) {
    # Coverlet cannot see assemblies never loaded by a test host. Count their
    # executable source lines as uncovered. Interfaces have no sequence points.
    $missing = @($Lines.Keys | Where-Object { !$Lines[$_].Count })
    foreach ($group in ($missing | Group-Object { $_.Split('/')[1] })) {
        $project = $group.Name
        $name = if ($project -eq 'NexusMods.App') { 'NMA2' } else { $project }
        $dir = Join-Path "src/$project" 'bin/Release'
        $pdb = Get-ChildItem -LiteralPath $dir -File -Filter "$name.pdb" -Recurse |
            Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        if (!$pdb) { throw "No portable symbols for new source files in $project." }
        $provider = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($pdb.OpenRead())
        try {
            $reader = $provider.GetMetadataReader()
            $wanted = @{}
            foreach ($handle in $reader.Documents) {
                $file = Get-Nma2SourcePath $reader.GetString($reader.GetDocument($handle).Name)
                if ($file -and $group.Group -contains $file) { $wanted[$handle] = $file }
            }
            foreach ($method in $reader.MethodDebugInformation) {
                $info = $reader.GetMethodDebugInformation($method)
                if (!$info.Document.IsNil -and !$wanted.ContainsKey($info.Document)) { continue }
                foreach ($point in $info.GetSequencePoints()) {
                    if ($point.IsHidden -or !$wanted.ContainsKey($point.Document)) { continue }
                    $Lines[$wanted[$point.Document]][$point.StartLine] = $false
                }
            }
        }
        finally { $provider.Dispose() }
    }
}

function Test-Nma2Findings([string] $Directory, [hashtable] $Delta, [string[]] $Projects) {
    [string[]] $failures = @(foreach ($project in $Projects) {
        $report = Join-Path $Directory "$project.json"
        if (!(Test-Path -LiteralPath $report)) { throw "No analysis report for $project." }
        try {
            $diagnostics = ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($report)) -AsHashtable -NoEnumerate -ErrorAction Stop
        }
        catch { throw "Invalid analysis report for $project. $($_.Exception.Message)" }
        if ($diagnostics -isnot [array]) { throw "Invalid analysis report for $project. Expected a JSON array." }
        foreach ($item in $diagnostics) {
            if ($item -isnot [Collections.IDictionary] -or !$item.Contains('file') -or
                ($null -ne $item.file -and $item.file -isnot [string]) -or
                $item.line -isnot [long] -or $item.last -isnot [long] -or $item.line -lt 1 -or $item.last -lt $item.line -or
                $item.severity -notin @('Warning','Error') -or $item.rule -isnot [string] -or
                [string]::IsNullOrWhiteSpace($item.rule) -or $item.message -isnot [string]) {
                throw "Invalid analysis report for $project. Malformed diagnostic."
            }
            $file = Get-Nma2SourcePath $item.file
            $message = "{0}({1}): {2} {3}" -f $file,$item.line,$item.rule,$item.message
            # A broken analyzer or project evaluation cannot be treated as clean.
            if ($item.rule -match '^AD\d+|^CS803[24]$' -or ($item.severity -eq 'Error' -and $item.rule -match '^CS\d+')) {
                $message
                continue
            }
            if (!$file -or !$Delta.ContainsKey($file)) { continue }
            $changed = $Delta[$file].Added
            foreach ($range in $Delta[$file].Ranges) {
                if ($item.line -le $range[1] -and $item.last -ge $range[0]) { $changed = $true; break }
            }
            if ($changed) { $message }
        }
    })
    # An empty pipeline never calls Set-Content. Overwrite the summary even on a clean run.
    $summary = Join-Path $Directory 'new-warnings.txt'
    [IO.File]::WriteAllLines($summary, $failures)
    if ($failures) { $failures | Write-Host; throw 'Warnings or errors found on new or changed lines.' }
}

function Test-Nma2Analysis([string] $Directory, [hashtable] $Delta, [int] $Jobs, [switch] $Offline) {
    $app = 'src/NexusMods.App/NexusMods.App.csproj'
    $inspector = 'tools/Nma2.Analysis/Nma2.Analysis.csproj'
    $source = if ($Offline) { $env:NUGET_PACKAGES } else { 'https://api.nuget.org/v3/index.json' }
    $restore = @('--source',$source,'-p:Configuration=Release','-v:q',"-m:$Jobs")
    Invoke-Nma2Checked dotnet (@('restore',$inspector) + $restore)
    Invoke-Nma2Checked dotnet @('build',$inspector,'-c','Release','--no-restore','-v:q',"-m:$Jobs")
    $projects = @($Delta.Keys | ForEach-Object { $_.Split('/')[1] } | Sort-Object -Unique)
    # The opt-in DD2 manifest references RE Engine. Neither is in the default application graph.
    $dd2 = 'src/NexusMods.Games.DragonsDogma2/NexusMods.Games.DragonsDogma2.csproj'
    $includeDd2 = $projects -contains 'NexusMods.Games.DragonsDogma2' -or $projects -contains 'NexusMods.Games.REEngine'
    $paths = @($projects | ForEach-Object { "src/$_/$_.csproj" })
    $reports = New-Item -ItemType Directory -Force -Path (Join-Path $Directory 'analysis')
    $generated = Join-Path $PWD 'src/NexusMods.App.UI/obj/nma2-quality'
    if ($projects -contains 'NexusMods.App.UI') {
        $view = 'src/NexusMods.App.UI/NexusMods.App.UI.csproj'
        $folder = Join-Path $generated ([guid]::NewGuid().ToString('N'))
        $build = @('build',$view,'--no-dependencies','--no-incremental','--no-restore','-c','Release',
            '-p:EmitCompilerGeneratedFiles=true',"-p:CompilerGeneratedFilesOutputPath=$folder","-m:$Jobs",'-v:q')
        if ($Offline) { $build += @('-p:UsedAvaloniaProducts=','-p:Nma2Offline=true') }
        Invoke-Nma2Checked dotnet $build
        $generated = $folder
    }
    try {
        Invoke-Nma2Checked dotnet (@('restore',$app,'-p:Nma2Analysis=true','-p:SelfContained=true','-r','win-x64') + $restore)
        if ($includeDd2) {
            Invoke-Nma2Checked dotnet (@('restore',$dd2,'-p:Nma2Analysis=true','-p:SelfContained=true','-r','win-x64') + $restore)
        }
        Invoke-Nma2Checked dotnet (@('tools/Nma2.Analysis/bin/Release/net10.0/Nma2.Analysis.dll',$reports.FullName,$generated) + $paths)
        Test-Nma2Findings -Directory $reports.FullName -Delta $Delta -Projects $projects
    }
    finally {
        # Return the assets graph to the normal build including the .NET compiler checks.
        try {
            if ($includeDd2) {
                Invoke-Nma2Checked dotnet (@('restore',$dd2,'-p:SelfContained=true','-r','win-x64') + $restore)
            }
        }
        finally {
            Invoke-Nma2Checked dotnet (@('restore',$app,'-p:SelfContained=true','-r','win-x64') + $restore)
        }
    }
}
