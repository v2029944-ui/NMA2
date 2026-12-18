using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using Mono.Cecil;
using Mono.Cecil.Cil;

if (args is ["--sql", var manifest, var folder])
{
    SqlSources.Generate(manifest, folder);
    return;
}

// XAML and ReactiveUI run after Roslyn and reintroduce absolute paths in the
// CodeView record and XAML sequence points. Work on unsigned build intermediates
// only, before publication, crossgen or signing. Keep the original pair intact.
if (args.Length != 3) throw new ArgumentException("Expected repository, intermediate assembly and reference list.");
var root = Path.GetFullPath(args[0]);
var input = Path.GetFullPath(args[1]);
var relative = Path.GetRelativePath(root, input).Replace('\\', '/');
if (!relative.StartsWith("src/NexusMods.", StringComparison.Ordinal) ||
    !relative.Contains("/obj/", StringComparison.Ordinal) || !relative.EndsWith(".dll", StringComparison.Ordinal))
    throw new ArgumentException("Expected an NMA2 build intermediate.");

using (var pe = new PEReader(File.OpenRead(input)))
{
    var headers = pe.PEHeaders;
    if (headers.CorHeader is not { ManagedNativeHeaderDirectory.Size: 0 } cor ||
        !cor.Flags.HasFlag(CorFlags.ILOnly) || cor.Flags.HasFlag(CorFlags.StrongNameSigned) ||
        headers.PEHeader?.CertificateTableDirectory.Size != 0)
        throw new InvalidDataException("Expected an unsigned IL assembly.");
}

using var resolver = new DefaultAssemblyResolver();
foreach (var directory in File.ReadLines(args[2]).Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.Ordinal))
    resolver.AddSearchDirectory(directory);
resolver.AddSearchDirectory(RuntimeEnvironment.GetRuntimeDirectory());

using var module = ModuleDefinition.ReadModule(input, new ReaderParameters
{
    AssemblyResolver = resolver,
    ReadSymbols = true,
    SymbolReaderProvider = new PortablePdbReaderProvider(),
});
var documents = module.GetTypes().SelectMany(type => type.Methods)
    .SelectMany(method => method.DebugInformation.SequencePoints)
    .Select(point => point.Document).Distinct();
foreach (var document in documents)
{
    if (document.Url.StartsWith("/_/", StringComparison.Ordinal) || !Path.IsPathFullyQualified(document.Url)) continue;
    var path = Path.GetRelativePath(root, document.Url).Replace('\\', '/');
    if (!path.StartsWith("src/", StringComparison.Ordinal))
        throw new InvalidDataException("Unexpected debug document outside the NMA2 source tree.");
    document.Url = "/_/" + path;
}

var destination = Path.Combine(Path.GetDirectoryName(input)!, "portable");
Directory.CreateDirectory(destination);
var output = Path.Combine(destination, Path.GetFileName(input));
// Passing a stream makes Cecil use the file name alone in CodeView.
using var symbolStream = File.Create(Path.ChangeExtension(output, ".pdb"));
module.Write(output, new WriterParameters
{
    DeterministicMvid = true,
    Timestamp = 0,
    WriteSymbols = true,
    SymbolWriterProvider = new PortablePdbWriterProvider(),
    SymbolStream = symbolStream,
});
