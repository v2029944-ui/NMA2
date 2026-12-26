#Requires -Version 7.2
# Read the packaged metadata only. The caller captures stdout in memory.
param([Parameter(Mandatory)] [string] $Archive)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

function Read-Symbols([IO.Compression.ZipArchiveEntry] $Entry) {
    # Deflated ZIP entries cannot seek. MetadataReaderProvider needs a seekable stream.
    $stream = [IO.MemoryStream]::new()
    try {
        if ($Entry.Length -lt 1 -or $Entry.Length -gt 128MB) { throw 'Invalid symbol size' }
        $inputStream = $Entry.Open()
        try {
            $buffer = [byte[]]::new(65536)
            while (($count = $inputStream.Read($buffer, 0, $buffer.Length)) -gt 0) {
                if ($stream.Length + $count -gt $Entry.Length) { throw 'Oversized PDB' }
                $stream.Write($buffer, 0, $count)
            }
            if ($stream.Length -ne $Entry.Length) { throw 'Truncated PDB' }
        } finally { $inputStream.Dispose() }
        $stream.Position = 0
        $pdb = [Reflection.Metadata.MetadataReaderProvider]::FromPortablePdbStream($stream)
        try {
            $reader = $pdb.GetMetadataReader()
            $id = [Reflection.Metadata.BlobContentId]::new($reader.DebugMetadataHeader.Id)
            $links = @()
            $sources = @{}
            foreach ($handle in $reader.CustomDebugInformation) {
                $info = $reader.GetCustomDebugInformation($handle)
                switch ($reader.GetGuid($info.Kind).ToString()) {
                    'cc110556-a091-4d38-9fec-25ab9a351a6a' {
                        if ($info.Parent.Kind -ne 'ModuleDefinition') { throw 'Unexpected Source Link owner' }
                        $links += [Convert]::ToBase64String($reader.GetBlobBytes($info.Value))
                    }
                    '0e8a571b-6926-466e-b4ad-8ab04611f5fe' {
                        if ($info.Parent.Kind -ne 'Document') { throw 'Unexpected source owner' }
                        $row = [Reflection.Metadata.Ecma335.MetadataTokens]::GetRowNumber($info.Parent)
                        $sources.Add($row, [Convert]::ToBase64String($reader.GetBlobBytes($info.Value)))
                    }
                }
            }
            if ($links.Count -ne 1) { throw 'Expected exactly one Source Link record' }
            $row = 0
            $documents = foreach ($handle in $reader.Documents) {
                $row++
                $doc = $reader.GetDocument($handle)
                [ordered]@{
                    name = $reader.GetString($doc.Name)
                    algorithm = $reader.GetGuid($doc.HashAlgorithm).ToString()
                    checksum = [Convert]::ToHexString($reader.GetBlobBytes($doc.Hash)).ToLowerInvariant()
                    embedded = $sources[$row]
                }
                $sources.Remove($row)
            }
            if ($sources.Count) { throw 'Unmatched embedded source' }
            [ordered]@{
                symbol = $Entry.FullName
                id = $id.Guid.ToString()
                stamp = $id.Stamp
                link = $links[0]
                documents = @($documents)
            }
        } finally {
            $pdb.Dispose()
        }
    } finally {
        $stream.Dispose()
    }
}

function Test-Assembly([string] $Path, $Symbol) {
    $stream = [IO.File]::OpenRead($Path)
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            $records = @($pe.ReadDebugDirectory() | Where-Object Type -eq 'CodeView')
            if ($records.Count -ne 1 -or $records[0].Stamp -ne $Symbol.stamp -or
                $pe.ReadCodeViewDebugDirectoryData($records[0]).Guid.ToString() -cne $Symbol.id) {
                throw 'Assembly and portable PDB differ'
            }
        } finally {
            $pe.Dispose()
        }
    } finally {
        $stream.Dispose()
    }
}

try {
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        foreach ($entry in $zip.Entries) {
            if ($entry.FullName -cnotmatch '^(NMA2|NexusMods\.[A-Za-z0-9_.-]+)\.pdb$') {
                throw 'Unexpected symbol entry'
            }
            $symbol = Read-Symbols $entry
            $file = [IO.Path]::ChangeExtension($entry.FullName, '.dll')
            foreach ($folder in 'artifacts/ci', 'artifacts/ci-framework-dependent') {
                Test-Assembly (Join-Path $folder $file) $symbol
            }
            [Console]::WriteLine(($symbol | ConvertTo-Json -Compress -Depth 5))
        }
    } finally {
        $zip.Dispose()
    }
} catch {
    [Console]::Error.WriteLine("Cannot read Windows symbols at line $($_.InvocationInfo.ScriptLineNumber)")
    exit 1
}
