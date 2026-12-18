using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using NexusMods.MnemonicDB.SourceGenerator;

// MnemonicDB 0.28.2 includes a hash of AdditionalText.Path in generated document
// names. Run the same generator with project-relative paths for portable builds.
internal static class SqlSources
{
    public static void Generate(string manifest, string output)
    {
        var compilation = CSharpCompilation.Create("Queries");
        foreach (var input in File.ReadLines(manifest))
        {
            var relative = Path.GetRelativePath(Environment.CurrentDirectory, input).Replace('\\', '/');
            if (Path.IsPathRooted(relative) || relative.StartsWith("../", StringComparison.Ordinal) ||
                !relative.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Expected a query in the project directory: {input}");

            var driver = CSharpGeneratorDriver.Create(
                generators: [new AmbientSqlSourceGenerator().AsSourceGenerator()],
                additionalTexts: [new Query(relative)]);
            var result = driver.RunGenerators(compilation).GetRunResult();
            if (result.Diagnostics.Length != 0)
                throw new InvalidDataException(string.Join(Environment.NewLine, result.Diagnostics));

            var source = result.GeneratedTrees.Single().GetText();
            var content = source.ToString();
            var file = Path.Combine(output, relative + ".g.cs");
            if (File.Exists(file) && File.ReadAllText(file) == content) continue;

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content, source.Encoding ?? Encoding.UTF8);
        }
    }

    private sealed class Query(string path) : AdditionalText
    {
        public override string Path => path;

        public override SourceText GetText(CancellationToken cancellationToken = default) =>
            SourceText.From(File.ReadAllText(path), Encoding.UTF8);
    }
}
