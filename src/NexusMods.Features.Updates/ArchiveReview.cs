using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NexusMods.Paths;

namespace NexusMods.Features.Updates;

public static class ArchiveReview
{
    public const int MaxCount = 128;
    public const int Protocol = 1;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    internal static readonly JsonSerializerOptions ExportJson = new(Json) { WriteIndented = true };

    public static string Engine => Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "nma2-engine.exe" : "nma2-engine");

    public static bool EngineAvailable => FileSystem.Shared.FromUnsanitizedFullPath(Engine).FileExists;

    public static bool Supports(string path) =>
        Path.GetExtension(path).ToUpperInvariant() is ".ZIP" or ".7Z";

    public static async Task<ReviewReport> ScanAsync(IReadOnlyList<string> files, CancellationToken token,
        IProgress<int>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count is < 1 or > MaxCount) throw new ArgumentOutOfRangeException(nameof(files));
        token.ThrowIfCancellationRequested();
        if (!EngineAvailable) throw new FileNotFoundException("nma2-engine");

        var inputs = files.ToArray();
        using var locks = await Task.Run(() => InputFiles.Open(inputs, token), token).ConfigureAwait(false);
        using var process = new Process { StartInfo = ReviewWorker.StartInfo(Engine) };
        return await ReviewWorker.RunAsync(process, inputs, progress, ReviewWorker.Deadline, ReviewWorker.ResponseLimit, token)
            .ConfigureAwait(false);
    }

    /// <summary>Recheck every input before writing anything. Keep read handles open during installation.</summary>
    public static async Task<IDisposable> LockVerifiedAsync(IReadOnlyList<string> files, ReviewReport report, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(report);
        if (!report.CanImport || files.Count != report.Packages.Count)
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

    internal sealed class InputFiles : IDisposable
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
