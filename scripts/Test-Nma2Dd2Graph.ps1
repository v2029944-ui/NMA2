#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Directory,
    [Parameter(Mandatory)] [ValidateSet('win-x64','linux-x64')] [string] $Runtime,
    [Parameter(Mandatory)] [ValidateSet('Default','DD2')] [string] $Mode
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Directory).ProviderPath
$deps = [IO.File]::ReadAllText((Join-Path $root 'NMA2.deps.json')) | ConvertFrom-Json -AsHashtable
$target = $deps.runtimeTarget.name
if (!$target -or !$target.EndsWith("/$Runtime", [StringComparison]::Ordinal) -or
    !$deps.targets[$target] -or !$deps.libraries) { throw "Missing application graph for $Runtime." }
$graph = $deps.targets[$target]
$files = @(Get-ChildItem -LiteralPath $root -File -Recurse -Force | Where-Object { $_.Extension -ieq '.dll' })

function Get-ProjectKey([string] $Assembly) {
    $dll = "$Assembly.dll"
    $keys = @($graph.Keys | Where-Object { $graph[$_]['runtime'] -and $graph[$_].runtime.Keys -ccontains $dll })
    $matchesOnDisk = @($files | Where-Object { $_.Name -ieq $dll })
    if ($keys.Count -ne 1 -or $deps.libraries[$keys[0]].type -cne 'project' -or
        $matchesOnDisk.Count -ne 1 -or $matchesOnDisk[0].Name -cne $dll -or
        $matchesOnDisk[0].DirectoryName -cne $root -or
        [Reflection.AssemblyName]::GetAssemblyName($matchesOnDisk[0].FullName).Name -cne $Assembly) {
        throw "Missing, ambiguous or invalid project assembly $dll in $Mode."
    }
    return $keys[0]
}

$app = Get-ProjectKey 'NMA2'
$dd2 = 'NexusMods.Games.DragonsDogma2'
$engine = 'NexusMods.Games.REEngine'
# Read metadata only. A renamed or nested copy must not evade the default-build check.
$modules = @{}
foreach ($file in $files) {
    $pe = [Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($file.FullName))
    try {
        if (!$pe.HasMetadata) { continue }
        $reader = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        if (!$reader.IsAssembly) { continue }
        $definition = $reader.GetAssemblyDefinition()
        $name = $reader.GetString($definition.Name)
        $references = @{}
        foreach ($handle in $reader.AssemblyReferences) {
            $reference = $reader.GetAssemblyReference($handle)
            $id = $reader.GetString($reference.Name)
            if ($id -notin $dd2,$engine) { continue }
            if ($Mode -eq 'Default') { throw "Unexpected managed reference to $id in $name." }
            $references.Add($id, $reference.Version)
        }
        if ($name -notin 'NMA2',$dd2,$engine) { continue }
        if ($file.Name -cne "$name.dll" -or $file.DirectoryName -cne $root -or
            ($Mode -eq 'Default' -and $name -cne 'NMA2')) { throw "Unexpected managed assembly $name in $Mode." }
        $machine = $pe.PEHeaders.CoffHeader.Machine
        $flags = $pe.PEHeaders.CorHeader.Flags
        $anyCpu = $machine -eq 'I386' -and ($flags -band [Reflection.PortableExecutable.CorFlags]::ILOnly) -and
            !($flags -band [Reflection.PortableExecutable.CorFlags]::Requires32Bit)
        if (!$anyCpu -and $machine -ne 'Amd64') { throw "Unexpected machine for $name on $Runtime." }
        $modules.Add($name, @{Version = $definition.Version; References = $references})
    } finally { $pe.Dispose() }
}
if ($Mode -eq 'DD2' -and ($modules.Count -ne 3 -or
    $modules.NMA2.References[$dd2] -ne $modules[$dd2].Version -or
    $modules[$dd2].References[$engine] -ne $modules[$engine].Version)) {
    throw 'The application metadata does not reference the expected versions of both project assemblies.'
}

if ($Mode -eq 'Default') {
    # Limit the check to the two opt-in projects. Unrelated community manifests are valid.
    foreach ($name in $dd2,$engine) {
        if ($files.Name -icontains "$name.dll" -or $deps.libraries.Keys -ilike "$name/*" -or $graph.Keys -ilike "$name/*") {
            throw "Unexpected $name in the default build."
        }
        foreach ($node in $graph.Values) {
            if (($node['dependencies'] -and $node.dependencies.Keys -icontains $name) -or
                ($node['runtime'] -and $node.runtime.Keys -icontains "$name.dll")) {
                throw "Unexpected reference to $name in the default build."
            }
        }
    }
} else {
    $manifest = Get-ProjectKey $dd2
    $shared = Get-ProjectKey $engine
    if (!$graph[$app].dependencies[$dd2] -or !$graph[$manifest].dependencies[$engine] -or
        "$dd2/$($graph[$app].dependencies[$dd2])" -cne $manifest -or
        "$engine/$($graph[$manifest].dependencies[$engine])" -cne $shared) {
        throw 'Expected direct project dependencies NMA2 -> DD2 -> RE Engine.'
    }
}
Write-Host "Verified the $Mode project graph and assemblies for $Runtime."
