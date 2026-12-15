using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NexusMods.App.UI.Workbench;

public sealed record ModIdentity(string Id, string Name, string Version);
public sealed record ArchiveSummary(int Files, long Bytes, string Fingerprint, ModIdentity[] Mods);
public sealed record ReviewTotals(int Errors, int Conflicts, int Dependencies, int Duplicates)
{
    [JsonIgnore] public int Count => Errors + Conflicts + Dependencies + Duplicates;
}
public sealed record Finding(string Kind, string Code, string Path, int[] Sources, string Detail);
public sealed record ReviewReport(int Version, ArchiveSummary[] Packages, ReviewTotals Totals, Finding[] Findings)
{
    [JsonIgnore]
    public bool CanImport => Totals.Errors == 0 && Packages.Length is > 0 and <= ArchiveReview.MaxCount &&
                             Packages.All(p => p is { Files: > 0, Fingerprint.Length: 64 });

    public async Task ExportAsync(IReadOnlyList<string> paths, Stream output, CancellationToken token)
    {
        // Intentionally omit source directories, user name, account, game path and profile.
        if (paths.Count != Packages.Length) throw new ArgumentException(nameof(paths));
        await JsonSerializer.SerializeAsync(output, new
        {
            version = Version,
            archives = paths.Select((p, i) => new { name = System.IO.Path.GetFileName(p), summary = Packages[i] }),
            totals = Totals,
            findings = Findings,
            truncated = Totals.Count > Findings.Length,
        }, ArchiveReview.Json, token);
    }
}

public static class ArchiveReview
{
    public const int MaxCount = 128;
    public const int Protocol = 1;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public static string Engine => Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "nma2-engine.exe" : "nma2-engine");

    public static bool Supports(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".zip" or ".7z";

    private static async Task ReadProgressAsync(StreamReader reader, int count, IProgress<int>? progress)
    {
        const string prefix = "progress ";
        while (await reader.ReadLineAsync().ConfigureAwait(false) is { } line)
        {
            if (line.StartsWith(prefix, StringComparison.Ordinal) &&
                int.TryParse(line.AsSpan(prefix.Length), out var index) && index >= 0 && index <= count)
                progress?.Report(index);
        }
    }

    public static async Task<ReviewReport> ScanAsync(IReadOnlyList<string> files, CancellationToken token,
        IProgress<int>? progress = null)
    {
        if (files.Count is < 1 or > MaxCount) throw new ArgumentOutOfRangeException(nameof(files));
        token.ThrowIfCancellationRequested();
        if (!File.Exists(Engine)) throw new FileNotFoundException("nma2-engine");

        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(Engine)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false),
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = AppContext.BaseDirectory,
            }
        };

        // Prevent the worker from seeing an archive change between listing, read and hashing.
        using var locks = await Task.Run(() => InputFiles.Open(files, token), token).ConfigureAwait(false);
        if (!process.Start()) throw new IOException("Could not start nma2-engine");
        var diagnostics = ReadProgressAsync(process.StandardError, files.Count, progress);
        try
        {
            var request = JsonSerializer.Serialize(new { version = Protocol, paths = files }, Json);
            await process.StandardInput.WriteAsync(request.AsMemory(), token).ConfigureAwait(false);
            process.StandardInput.Close();
            var report = await JsonSerializer.DeserializeAsync<ReviewReport>(
                process.StandardOutput.BaseStream, Json, token).ConfigureAwait(false);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            if (process.ExitCode != 0 || report == null || report.Version != Protocol ||
                report.Packages.Length != files.Count || report.Findings.Length > 4000 ||
                report.Findings.Any(item => item.Sources.Length == 0 || item.Sources.Any(i => i < 0 || i >= files.Count)))
                throw new InvalidDataException("Invalid nma2-engine response");
            return report;
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(); }
                catch (InvalidOperationException) { /* Native process exited between the check and Kill. */ }
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
            await diagnostics.ConfigureAwait(false);
        }
    }

    /// <summary>Recheck every input before writing anything. Keep read handles open during installation.</summary>
    public static async Task<IDisposable> LockVerifiedAsync(IReadOnlyList<string> files, ReviewReport report, CancellationToken token)
    {
        if (!report.CanImport || files.Count != report.Packages.Length)
            throw new InvalidDataException("A complete review is required");
        var locks = await Task.Run(() => InputFiles.Open(files, token), token).ConfigureAwait(false);
        try
        {
            for (var i = 0; i < files.Count; i++)
            {
                var hash = await SHA256.HashDataAsync(locks.Streams[i], token).ConfigureAwait(false);
                if (!Convert.ToHexString(hash).Equals(report.Packages[i].Fingerprint, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Archive changed since scan");
            }
            return locks;
        }
        catch
        {
            locks.Dispose();
            throw;
        }
    }

    private sealed class InputFiles : IDisposable
    {
        public List<FileStream> Streams { get; } = [];

        public static InputFiles Open(IReadOnlyList<string> paths, CancellationToken token)
        {
            var inputs = new InputFiles();
            try
            {
                foreach (var path in paths)
                {
                    token.ThrowIfCancellationRequested();
                    if (!Path.IsPathFullyQualified(path) || !Supports(path))
                        throw new InvalidDataException("Expected a ZIP or 7z archive");
                    inputs.Streams.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072,
                        FileOptions.Asynchronous | FileOptions.SequentialScan));
                }
                return inputs;
            }
            catch
            {
                inputs.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            foreach (var stream in Streams) stream.Dispose();
        }
    }
}
