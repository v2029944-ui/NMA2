using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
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
        IEnumerable<(string Game, int Profiles, int Checkpoints)> games, Exception? failure = null)
    {
        ArgumentNullException.ThrowIfNull(version);
        ArgumentNullException.ThrowIfNull(drivers);
        ArgumentNullException.ThrowIfNull(games);
        var text = new StringBuilder()
            .AppendLine(CultureInfo.InvariantCulture, $"NMA2 {version.ToString(version.Build < 0 ? 2 : 3)}")
            .AppendLine(CultureInfo.InvariantCulture, $"{RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}")
            .AppendLine(CultureInfo.InvariantCulture, $".NET {Environment.Version}")
            .AppendLine("GPU driver " + string.Join(", ", drivers.Distinct().DefaultIfEmpty().Select(v => v?.ToString() ?? "n/a")));
        foreach (var (game, profiles, checkpoints) in games)
            text.AppendLine(CultureInfo.InvariantCulture, $"{SafeGameName(game)}  profiles {profiles}  checkpoints {checkpoints}");
        if (failure is not null)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"Exception {failure.GetType().Name}");
            foreach (var frame in new StackTrace(failure, false).GetFrames().Take(32))
            {
                var method = frame.GetMethod();
                if (method?.DeclaringType?.Namespace?.StartsWith("NexusMods.", StringComparison.Ordinal) == true)
                    text.AppendLine(CultureInfo.InvariantCulture, $"  {method.DeclaringType.Name}.{method.Name} + {frame.GetILOffset()}");
            }
        }
        return LogPrivacy.Redact(text.ToString());
    }

    private static string SafeGameName(string name) => name.Length is > 0 and <= 64 &&
        name.All(c => char.IsLetterOrDigit(c) || " .-:()'".Contains(c, StringComparison.Ordinal)) ? name : "Game";

    public static void Write(Stream destination, string summary, Stream? log, Stream? build)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(summary);
        using var archive = new ZipArchive(destination, ZipArchiveMode.Create, leaveOpen: true);
        using (var writer = OpenEntry("summary.txt")) writer.Write(LogPrivacy.Redact(summary));
        using (var writer = OpenEntry("BUILD-DATA.txt"))
        {
            if (build is { CanSeek: true, Length: <= 16384 })
            {
                using var reader = new StreamReader(build, leaveOpen: true);
                while (reader.ReadLine() is { } line)
                {
                    var hash = InputHash().Match(line);
                    if (hash.Success)
                        writer.WriteLine($"{Groups(hash.Groups["hash"].Value)}  {hash.Groups["file"].Value}");
                    else if (BuildLine().IsMatch(line))
                    {
                        if (line.StartsWith("Source ", StringComparison.Ordinal)) line = "Source " + Groups(line[7..]);
                        if (line.StartsWith("rustc ", StringComparison.Ordinal)) line = string.Join(' ', line.Split(' ').Take(2));
                        writer.WriteLine(LogPrivacy.Redact(line));
                    }
                }
            }
        }

        using (var writer = OpenEntry("events.log"))
        {
            if (log == null || !log.CanSeek) return;
            var count = (int)Math.Min(log.Length, MaxLogBytes);
            log.Seek(-count, SeekOrigin.End);
            var bytes = new byte[count];
            var read = log.ReadAtLeast(bytes, count, throwOnEndOfStream: false);
            using var reader = new StringReader(Encoding.UTF8.GetString(bytes, 0, read));
            while (reader.ReadLine() is { } line)
            {
                var header = EntryHeader().Match(line);
                if (!header.Success) continue;
                var name = header.Groups["component"].Value;
                var component = name.Split('.', 3) switch
                {
                    ["NexusMods", "App", ..] => "App",
                    ["NexusMods", "Networking", ..] => "Networking",
                    ["NexusMods", "DataModel", ..] => "DataModel",
                    ["NexusMods", "Collections", ..] => "Collections",
                    ["NexusMods", "Games", ..] => "Games",
                    _ => "Other",
                };
                writer.WriteLine($"{header.Groups["time"].Value} [{header.Groups["level"].Value}] {component}");
            }
        }

        StreamWriter OpenEntry(string name) => new(archive.CreateEntry(name, CompressionLevel.Fastest).Open());
        static string Groups(string hex) => string.Join(' ', hex.Chunk(16).Select(group => new string(group)));
    }
}
