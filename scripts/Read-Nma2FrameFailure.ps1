#Requires -Version 7.2
# Called synchronously on a failed dotnet test. Never search old runs or echo report data.
param([string] $Directory, [DateTimeOffset] $Started, [DateTimeOffset] $Finished)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Require($Condition) {
    if (!$Condition) { throw 'UNKNOWN' }
}

function Single($Node, [string] $Path) {
    $matches = $Node.SelectNodes($Path, $ns)
    Require ($matches.Count -eq 1)
    return $matches[0]
}

function Get-Interval($Node, $From, $To, $Lower, $Upper) {
    $left = [Xml.XmlConvert]::ToDateTimeOffset($Node.GetAttribute($From))
    $right = [Xml.XmlConvert]::ToDateTimeOffset($Node.GetAttribute($To))
    Require ($Lower -le $left -and $left -le $right -and $right -le $Upper)
    return $left, $right
}

function Check-Symbols($Assembly, $Document, $Method) {
    $pe = $provider = $null
    $binary = [IO.File]::OpenRead($Assembly)
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($binary)
        $symbols = [IO.File]::OpenRead([IO.Path]::ChangeExtension($Assembly, 'pdb'))
        try {
            $provider = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($symbols)
            $pdb = $provider.GetMetadataReader()
            $header = [byte[]]$pdb.DebugMetadataHeader.Id
            $cv = @($pe.ReadDebugDirectory() | Where-Object Type -eq CodeView)
            Require ($cv.Count -eq 1 -and $header.Length -eq 20)
            Require ($pe.ReadCodeViewDebugDirectoryData($cv[0]).Guid -eq [guid]::new([byte[]]$header[0..15]))
            Require ($cv[0].Stamp -eq [BitConverter]::ToUInt32($header, 16))
            $md = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            $found = 0
            foreach ($handle in $md.TypeDefinitions) {
                $type = $md.GetTypeDefinition($handle)
                if ($md.GetString($type.Name) -cne "<<$Method>b__0>d") { continue }
                $outer = $md.GetTypeDefinition($type.GetDeclaringType())
                $owner = $md.GetTypeDefinition($outer.GetDeclaringType())
                Require ($md.GetString($outer.Name) -ceq '<>c__DisplayClass4_0')
                Require ($md.GetString($owner.Name) -ceq 'GameCardPresentationTests' -and
                    $md.GetString($owner.Namespace) -ceq 'NexusMods.UI.Tests')
                foreach ($fn in $type.GetMethods()) {
                    if ($md.GetString($md.GetMethodDefinition($fn).Name) -cne 'MoveNext') { continue }
                    $info = $pdb.GetMethodDebugInformation($fn)
                    $doc = $pdb.GetDocument($info.Document)
                    Require ($pdb.GetString($doc.Name).Replace('\','/') -ceq $Document)
                    Require ($pdb.GetGuid($doc.HashAlgorithm) -eq [guid]'8829d00f-11b8-4213-878b-770e8597ac16')
                    Require ([Convert]::ToHexString($pdb.GetBlobBytes($doc.Hash)) -ceq $sourceHash)
                    $points = @($info.GetSequencePoints() | Where-Object StartLine -in 79,83)
                    Require ($points.Count -eq 2 -and $points[0].StartLine -eq 79 -and $points[1].StartLine -eq 83)
                    Require ($points[0].EndLine -eq 79 -and $points[1].EndLine -eq 83 -and $points[0].Offset -lt $points[1].Offset)
                    $found++
                }
            }
            Require ($found -eq 1)
        } finally {
            if ($provider) { $provider.Dispose() }
            $symbols.Dispose()
        }
    } finally {
        if ($pe) { $pe.Dispose() }
        $binary.Dispose()
    }
}

try {
    $repo = Split-Path $PSScriptRoot
    $parent = Join-Path $repo 'artifacts/tests'
    Require ((Split-Path $Directory) -ceq $parent -and (Split-Path $Directory -Leaf) -cmatch '\A[0-9a-f]{12}\z')
    $name = 'NexusMods.UI.Tests.trx'
    $path = Join-Path $Directory $name
    foreach ($dir in @((Join-Path $repo 'artifacts'), $parent, $Directory)) {
        try { $attributes = [IO.File]::GetAttributes($dir) }
        catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] { return 'NO_REPORT' }
        Require (($attributes -band [IO.FileAttributes]::Directory) -and !($attributes -band [IO.FileAttributes]::ReparsePoint))
    }
    $reports = @([IO.Directory]::EnumerateFiles($Directory, '*.trx'))
    if (!$reports.Count) { return 'NO_REPORT' }
    Require ($reports.Count -eq 1 -and $reports[0] -ceq $path)
    $file = Get-Item -LiteralPath $path -Force
    Require (!$file.LinkType -and !($file.Attributes -band [IO.FileAttributes]::ReparsePoint))
    $stream = [IO.File]::Open($path, 'Open', 'Read', 'None')
    try {
        $size = $stream.Length
        Require ($size -gt 0 -and $size -le 16MB -and $file.Length -eq $size)
        $bytes = [IO.BinaryReader]::new($stream).ReadBytes([int]$size)
        Require ($bytes.Length -eq $size -and $stream.Length -eq $size)
    } finally { $stream.Dispose() }

    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = 'Prohibit'
    $settings.XmlResolver = $null
    $settings.MaxCharactersInDocument = 16MB
    $reader = [Xml.XmlReader]::Create([IO.MemoryStream]::new($bytes, $false), $settings)
    $xml = [Xml.XmlDocument]::new()
    $xml.XmlResolver = $null
    try { $xml.Load($reader) } finally { $reader.Dispose() }
    $ns = [Xml.XmlNamespaceManager]::new($xml.NameTable)
    $ns.AddNamespace('t','http://microsoft.com/schemas/VisualStudio/TeamTest/2010')
    $run = Single $xml '/t:TestRun'
    $runStart, $runEnd = Get-Interval (Single $run 't:Times') 'start' 'finish' $Started $Finished
    $summary = Single $run 't:ResultSummary'
    Require ($summary.GetAttribute('outcome') -ceq 'Failed')
    $counts = Single $summary 't:Counters'
    $cases = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'test-cases/windows.json')) | ConvertFrom-Json
    $expected = [Collections.Generic.HashSet[string]]::new([string[]]$cases.$name, [StringComparer]::Ordinal)
    $total = $expected.Count
    Require ($total -gt 0 -and $total -eq $cases.$name.Count)
    Require ($counts.total -ceq "$total" -and $counts.executed -ceq "$total" -and $counts.failed -ceq '1' -and
        $counts.passed -ceq "$($total - 1)")
    foreach ($attr in $counts.Attributes) {
        if ($attr.LocalName -cnotin 'total','executed','passed','failed') { Require ($attr.Value -ceq '0') }
    }
    $rows = (Single $run 't:Results').SelectNodes('*')
    $entries = (Single $run 't:TestEntries').SelectNodes('*')
    Require ($rows.Count -eq $total -and $entries.Count -eq $total)
    $links = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $entries) {
        Require ($entry.LocalName -ceq 'TestEntry' -and $entry.NamespaceURI -ceq $run.NamespaceURI)
        $links.Add($entry.GetAttribute('executionId'), $entry.GetAttribute('testId'))
    }
    $failed = $null
    foreach ($row in $rows) {
        Require ($row.LocalName -ceq 'UnitTestResult' -and $row.NamespaceURI -ceq $run.NamespaceURI)
        Require ($expected.Remove($row.GetAttribute('testName')))
        $execution = $row.GetAttribute('executionId')
        Require ($links[$execution] -ceq $row.GetAttribute('testId') -and $links.Remove($execution))
        if ($row.GetAttribute('outcome') -ceq 'Passed') { continue }
        Require (!$failed -and $row.GetAttribute('outcome') -ceq 'Failed')
        $failed = $row
    }
    Require ($failed -and !$links.Count -and !$expected.Count)
    $class = 'NexusMods.UI.Tests.GameCardPresentationTests'
    $method = 'DetectedGameKeepsTheNextRowStableAcrossActivation'
    $target = "$class.$method(percent: 150, light: False)"
    Require ($failed.GetAttribute('testName') -ceq $target)
    $null = Get-Interval $failed 'startTime' 'endTime' $runStart $runEnd
    $id = $failed.GetAttribute('testId')
    $execution = $failed.GetAttribute('executionId')
    foreach ($value in @($id, $execution)) {
        $guid = [guid]::Empty
        Require ([guid]::TryParseExact($value, 'D', [ref]$guid) -and $guid -ne [guid]::Empty)
        Require ([string]::Equals($value, $guid.ToString('D'), [StringComparison]::Ordinal))
    }
    Require ($run.SelectNodes("t:Results/t:UnitTestResult[@testId='$id']", $ns).Count -eq 1)
    $defs = Single $run 't:TestDefinitions'
    $unit = Single $defs "t:UnitTest[@id='$id' or @name='$target']"
    Require ($unit.GetAttribute('id') -ceq $id -and $unit.GetAttribute('name') -ceq $target)
    $owned = Single $unit 't:Execution'
    Require ($owned.GetAttribute('id') -ceq $execution)
    $unique = Single $defs ".//t:UnitTest/t:Execution[translate(@id,'ABCDEF','abcdef')='$execution']"
    Require ([object]::ReferenceEquals($owned, $unique))
    $test = Single $unit 't:TestMethod'
    Require ($test.GetAttribute('className') -ceq $class -and $test.GetAttribute('name') -ceq $method)
    $assembly = Join-Path $repo 'tests/NexusMods.UI.Tests/bin/Release/net10.0/win-x64/NexusMods.UI.Tests.dll'
    Require ($test.GetAttribute('codeBase') -ieq $assembly -and $unit.GetAttribute('storage') -ieq $assembly)

    $errorInfo = Single (Single $failed 't:Output') 't:ErrorInfo'
    Require ($run.SelectNodes('.//t:ErrorInfo', $ns).Count -eq 1)
    $message = Single $errorInfo 't:Message'
    $stack = Single $errorInfo 't:StackTrace'
    Require (!$message.SelectNodes('*').Count -and !$stack.SelectNodes('*').Count)
    Require ($message.InnerText -ceq 'Assert.NotNull() Failure: Value is null')
    $frame = "$class.<>c__DisplayClass4_0.<<$method>b__0>d.MoveNext()"
    $lines = $stack.InnerText -split '\r?\n'
    Require (@($lines | Where-Object { $_.Contains($frame) }).Count -eq 1)
    Require ($lines[0] -cmatch ('\A\s*at ' + [regex]::Escape($frame) + ' in (.+):line (79|83)\z'))
    $document = $Matches[1].Replace('\','/')
    $line = $Matches[2]
    $relative = 'tests/NexusMods.UI.Tests/GameCardPresentationTests.cs'
    $source = Join-Path $repo $relative
    Require ($document -ceq "/_/$relative" -or $document -ceq $source.Replace('\','/') -or
        ($document -cmatch '\A[A-Za-z]:/' -and $document.EndsWith("/$relative", [StringComparison]::Ordinal)))
    $sourceHash = '1228BCA9A37144C6C19F97E0ECFEA08B4591C3180BC88BAD66F6EC3C269A201A'
    Require ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -ceq $sourceHash)
    Check-Symbols $assembly $document $method
    if ($line -ceq '79') { return 'GAME_CARD_FIRST_FRAME_NULL' }
    if ($line -ceq '83') { return 'GAME_CARD_SECOND_FRAME_NULL' }
    return 'UNKNOWN'
} catch { return 'UNKNOWN' }
