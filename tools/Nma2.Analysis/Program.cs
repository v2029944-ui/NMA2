using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.MSBuild;

// Evaluate the analyzers on the original compilations. Keep diagnostics on unchanged
// sources visible without breaking API names in the imported application.
if (args.Length < 3) throw new ArgumentException("Supply the report directory, generated source directory and projects.");
var options = new Dictionary<string, string>
{
    ["Configuration"] = "Release",
    ["Nma2Analysis"] = "true",
    ["Nma2Offline"] = "true",
    ["UsedAvaloniaProducts"] = "",
};
foreach (var argument in args.Skip(2))
{
    using var workspace = MSBuildWorkspace.Create(options);
    workspace.LoadMetadataForReferencedProjects = true;
    var project = await workspace.OpenProjectAsync(Path.GetFullPath(argument));
    foreach (var issue in workspace.Diagnostics)
    {
        if (issue.Kind == WorkspaceDiagnosticKind.Failure) throw new InvalidOperationException(issue.Message);
        Console.Error.WriteLine(issue);
    }
    var compilation = await project.GetCompilationAsync() ?? throw new InvalidOperationException(project.Name);
    Console.WriteLine($"{project.Name} ({project.OutputFilePath}): {project.AdditionalDocuments.Count()} additional files, {compilation.SyntaxTrees.Count()} trees.");
    if (project.Name == "NexusMods.App.UI")
    {
        // The designer and the real build can supply different XAML sets. Analyze the
        // exact partial classes emitted by the release compiler alongside their views.
        var directory = Path.Combine(args[1], "Avalonia.Generators");
        var paths = Directory.GetFiles(directory, "*.g.cs", SearchOption.AllDirectories);
        if (paths.Length == 0) throw new InvalidDataException("Missing generated Avalonia sources.");
        var generated = compilation.SyntaxTrees.Where(tree => tree.FilePath.Replace('\\', '/')
            .Contains("Avalonia.Generators/", StringComparison.Ordinal)).ToArray();
        var trees = paths.Select(path => CSharpSyntaxTree.ParseText(
            File.ReadAllText(path), (CSharpParseOptions?)project.ParseOptions, path, System.Text.Encoding.UTF8));
        compilation = compilation.RemoveSyntaxTrees(generated).AddSyntaxTrees(trees);
        Console.WriteLine($"Loaded {paths.Length} compiled XAML partials in place of {generated.Length} designer versions.");
    }
    var analyzers = project.AnalyzerReferences.SelectMany(reference => reference.GetAnalyzers(LanguageNames.CSharp))
        .DistinctBy(analyzer => analyzer.GetType()).ToImmutableArray();
    var names = analyzers.Select(a => a.GetType().Assembly.GetName().Name).ToHashSet();
    foreach (var name in new[] { "Meziantou.Analyzer", "Roslynator.CSharp.Analyzers", "Microsoft.VisualStudio.Threading.Analyzers", "Microsoft.CodeAnalysis.NetAnalyzers" })
        if (!names.Contains(name)) throw new InvalidOperationException($"Missing {name} in {project.Name}. Loaded {string.Join(", ", names)}");
    var run = compilation.WithAnalyzers(analyzers, project.AnalyzerOptions);
    var findings = (await run.GetAllDiagnosticsAsync())
        .Where(d => d.Severity is DiagnosticSeverity.Warning or DiagnosticSeverity.Error)
        .DistinctBy(d => (d.Id, d.Severity, d.Location, d.GetMessage(CultureInfo.InvariantCulture)))
        .OrderBy(d => d.Location.SourceTree?.FilePath, StringComparer.Ordinal)
        .ThenBy(d => d.Location.SourceSpan.Start).ThenBy(d => d.Id, StringComparer.Ordinal)
        .Select(d => new
        {
            file = d.Location.SourceTree?.FilePath,
            line = d.Location.GetLineSpan().StartLinePosition.Line + 1,
            last = d.Location.GetLineSpan().EndLinePosition.Line + 1,
            rule = d.Id,
            severity = d.Severity.ToString(),
            message = d.GetMessage(CultureInfo.InvariantCulture),
        }).ToArray();
    Console.WriteLine($"{project.Name}: {analyzers.Length} analyzers, {findings.Length} diagnostics");
    var report = Path.Combine(args[0], $"{project.Name}.json");
    await File.WriteAllTextAsync(report, JsonSerializer.Serialize(findings));
}
