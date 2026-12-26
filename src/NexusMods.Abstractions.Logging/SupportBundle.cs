using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace NexusMods.Abstractions.Logging;

/// <summary>Local diagnostic export. The destination is selected explicitly by the user.</summary>
public static partial class SupportBundle
{
    public const int MaxLogBytes = 5 * 1024 * 1024;

    // Raw messages, URLs, paths, exception data and account/profile names must never enter the export.
    // Keep the timing and component of each event. Unknown categories get a fixed label.
    [GeneratedRegex(@"^(?<time>[\d:.]{1,24}) \[(?<level>TRACE|DEBUG|INFO|WARN|ERROR|FATAL)\] \((?<component>[^)]+)\)", RegexOptions.NonBacktracking)]
    private static partial Regex EntryHeader();

    [GeneratedRegex(@"^(?<hash>[A-Fa-f0-9]{64})  (?<file>games\.json|games_hashes_db\.zip)$", RegexOptions.NonBacktracking)]
    private static partial Regex InputHash();

    [GeneratedRegex(@"^(?:NMA2 [0-9.]+ (?:win|linux)-x64|\.NET SDK [0-9.]+|rustc [0-9.]+(?: .*)?|Source [\da-fA-F]{7,40})$", RegexOptions.NonBacktracking)]
    private static partial Regex BuildLine();

    public static string Describe(Version version, IEnumerable<Version> drivers,
        IEnumerable<(string Game, int Profiles, int Checkpoints)> games, Exception? failure = null) =>
        Capture(version, drivers, games, failure, null, null).Summary(new SupportSections());

    public static SupportReport Capture(Version version, IEnumerable<Version> drivers,
        IEnumerable<(string Game, int Profiles, int Checkpoints)> games, Exception? failure, Stream? log, Stream? build)
        => Capture(version, drivers, games, failure, log, build, archiveCheck: null);

    public static SupportReport Capture(Version version, IEnumerable<Version> drivers,
        IEnumerable<(string Game, int Profiles, int Checkpoints)> games, Exception? failure, Stream? log, Stream? build,
        ArchiveCheckDiagnostics? archiveCheck)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(drivers);
        ArgumentNullException.ThrowIfNull(games);
        var snapshot = archiveCheck?.Latest;
        var system = new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"NMA2 {version.ToString(version.Build < 0 ? 2 : 3)}")
            .AppendLine(CultureInfo.InvariantCulture, $"{RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}")
            .AppendLine(CultureInfo.InvariantCulture, $".NET {Environment.Version}");
        var versions = string.Join(", ", drivers.Distinct());
        var driver = versions.Length == 0 ? "" : $"GPU driver {versions}{Environment.NewLine}";
        var profiles = new StringBuilder();
        foreach (var (game, count, checkpoints) in games)
            profiles.AppendLine(CultureInfo.InvariantCulture, $"{SafeGameName(game)}  profiles {count}  checkpoints {checkpoints}");
        var error = new StringBuilder();
        if (failure is not null)
        {
            error.AppendLine(CultureInfo.InvariantCulture, $"Exception {failure.GetType().Name}");
            foreach (var frame in new StackTrace(failure, false).GetFrames().Take(32))
            {
                var method = frame.GetMethod();
                if (method?.DeclaringType?.Namespace?.StartsWith("NexusMods.", StringComparison.Ordinal) == true)
                    error.AppendLine(CultureInfo.InvariantCulture, $"  {method.DeclaringType.Name}.{method.Name} + {frame.GetILOffset()}");
            }
        }
        return new SupportReport(system.ToString(), driver, profiles.ToString(), error.ToString(),
            ReadBuild(build), ReadEvents(log), snapshot);
    }

    private static string SafeGameName(string name) => name.Length is > 0 and <= 64 &&
        name.All(c => char.IsLetterOrDigit(c) || " .-:()'".Contains(c, StringComparison.Ordinal)) ? name : "Game";

    public static void Write(Stream destination, string summary, Stream? log, Stream? build)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(summary);
        new SupportReport(summary, "", "", "", ReadBuild(build), ReadEvents(log)).Write(destination, new SupportSections());
    }

    private static string ReadBuild(Stream? build)
    {
        if (build is not { CanSeek: true, Length: <= 16384 }) return "";
        var text = new StringBuilder();
        using var reader = new StreamReader(build, leaveOpen: true);
        while (reader.ReadLine() is { } line)
        {
            var hash = InputHash().Match(line);
            if (hash.Success)
                text.AppendLine(CultureInfo.InvariantCulture, $"{Groups(hash.Groups["hash"].Value)}  {hash.Groups["file"].Value}");
            else if (BuildLine().IsMatch(line))
            {
                if (line.StartsWith("Source ", StringComparison.Ordinal)) line = "Source " + Groups(line[7..]);
                if (line.StartsWith("rustc ", StringComparison.Ordinal)) line = string.Join(' ', line.Split(' ').Take(2));
                text.AppendLine(LogPrivacy.Redact(line));
            }
        }
        return text.ToString();

        static string Groups(string hex) => string.Join(' ', hex.Chunk(16).Select(group => new string(group)));
    }

    private static string ReadEvents(Stream? log)
    {
        if (log == null || !log.CanSeek) return "";
        var count = (int)Math.Min(log.Length, MaxLogBytes);
        log.Seek(-count, SeekOrigin.End);
        var bytes = new byte[count];
        var read = log.ReadAtLeast(bytes, count, throwOnEndOfStream: false);
        using var reader = new StringReader(Encoding.UTF8.GetString(bytes, 0, read));
        var text = new StringBuilder();
        while (reader.ReadLine() is { } line)
        {
            var header = EntryHeader().Match(line);
            if (!header.Success) continue;
            var name = header.Groups["component"].Value;
            // Archive facts have their own consent switch and never come from free-form log text.
            if (string.Equals(name, ArchiveCheckDiagnostics.LoggerName, StringComparison.Ordinal)) continue;
            var component = name.Split('.', 3) switch
            {
                ["NexusMods", "App", ..] => "App",
                ["NexusMods", "Networking", ..] => "Networking",
                ["NexusMods", "DataModel", ..] => "DataModel",
                ["NexusMods", "Collections", ..] => "Collections",
                ["NexusMods", "Games", ..] => "Games",
                _ => "Other",
            };
            text.AppendLine(CultureInfo.InvariantCulture, $"{header.Groups["time"].Value} [{header.Groups["level"].Value}] {component}");
        }
        return text.ToString();
    }
}
