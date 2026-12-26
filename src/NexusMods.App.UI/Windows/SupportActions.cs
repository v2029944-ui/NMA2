using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using NexusMods.Abstractions.Logging;
using NexusMods.Features.Updates;
using NexusMods.CrossPlatform;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.Settings;

namespace NexusMods.App.UI.Windows;

internal sealed class SupportActions(IServiceProvider services, Exception? failure = null,
    Func<IEnumerable<Version>>? drivers = null, NLog.Logger? warnings = null)
{
    private IFileSystem Files => services.GetRequiredService<IFileSystem>();
    private AbsolutePath LogFile => services.GetRequiredService<ISettingsManager>()
        .Get<LoggingSettings>().MainProcessLogFilePath.ToPath(Files);

    internal void OpenLogs() => services.GetRequiredService<IOSInterop>().OpenDirectory(LogFile.Parent);

    internal static async Task CopyAsync(Window owner, SupportReport report, SupportSections sections)
    {
        var clipboard = owner.Clipboard ?? throw new InvalidOperationException();
        var summary = report.Summary(sections);
        await clipboard.SetTextAsync(summary).ConfigureAwait(false);
    }

    internal async Task<bool> ExportAsync(IStorageProvider storage, SupportReport? report = null,
        SupportSections? sections = null)
    {
        using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = UiText.ExportDiagnostics,
            SuggestedFileName = $"NMA2-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType("ZIP") { Patterns = ["*.zip"] }],
        }).ConfigureAwait(true);
        if (file is null) return false;
        using var archive = await Task.Run(() => CreateArchive(report ?? Capture(true), sections ?? new SupportSections())).ConfigureAwait(true);
        if (file.Path is { IsAbsoluteUri: true, IsFile: true } path)
        {
            await Task.Run(() => SaveLocal(path.LocalPath, archive)).ConfigureAwait(false);
            return true;
        }

        // Stream-only providers have no atomic rename. Keep a bounded backup before overwriting.
        var output = await file.OpenWriteAsync().ConfigureAwait(false);
        await using var cleanup = output.ConfigureAwait(false);
        await SaveStreamAsync(output, archive).ConfigureAwait(false);
        return true;
    }

    internal static void SaveLocal(string destination, Stream archive)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        var temporary = Path.Combine(directory, $".nma2-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                archive.CopyTo(output);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, destination, overwrite: true);
            created = false;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }

    internal static async Task SaveStreamAsync(Stream output, Stream archive)
    {
        if (!output.CanSeek || output.Length > 4 * 1024 * 1024 || (output.Length > 0 && !output.CanRead))
            throw new IOException("This provider cannot safely replace the destination.");
        var previous = new byte[checked((int)output.Length)];
        output.Position = 0;
        if (previous.Length != 0) await output.ReadExactlyAsync(previous).ConfigureAwait(false);
        try
        {
            output.Position = 0;
            await archive.CopyToAsync(output).ConfigureAwait(false);
            output.SetLength(output.Position);
            await output.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (SupportDialog.CanReport(error))
        {
            output.Position = 0;
            await output.WriteAsync(previous).ConfigureAwait(false);
            output.SetLength(previous.Length);
            await output.FlushAsync().ConfigureAwait(false);
            throw;
        }
    }

    private static MemoryStream CreateArchive(SupportReport report, SupportSections sections)
    {
        var result = new MemoryStream();
        try
        {
            report.Write(result, sections);
            result.Position = 0;
            return result;
        }
        catch
        {
            result.Dispose();
            throw;
        }
    }

    private static Stream? ReadOptional(Func<AbsolutePath> location)
    {
        try
        {
            return location().Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    internal SupportReport Capture(bool attachments)
    {
        // An unavailable database or GPU driver must not prevent a report during shutdown.
        (string Game, int Profiles, int Checkpoints)[] counts = [];
        try
        {
            counts = new ProfileActions(services).ReadProfiles()
                .GroupBy(profile => profile.Game, StringComparer.Ordinal)
                .Select(group => (group.Key, group.Count(p => !p.IsCheckpoint), group.Count(p => p.IsCheckpoint)))
                .ToArray();
        }
        catch (Exception e) when (SupportDialog.CanReport(e))
        {
            var category = e switch
            {
                UnauthorizedAccessException => nameof(UnauthorizedAccessException),
                IOException => nameof(IOException),
                InvalidOperationException => nameof(InvalidOperationException),
                _ => nameof(Exception),
            };
            (warnings ?? NLog.LogManager.GetCurrentClassLogger()).Warn(System.Globalization.CultureInfo.InvariantCulture,
                "Profile totals unavailable for local diagnostics ({0})", category);
        }

        var version = typeof(SupportActions).Assembly.GetName().Version!;
        using var log = attachments ? ReadOptional(() => LogFile) : null;
        using var build = attachments ? ReadOptional(() => Files.FromUnsanitizedFullPath(AppContext.BaseDirectory).Combine("BUILD-DATA.txt")) : null;
        var versions = drivers?.Invoke() ?? (OperatingSystem.IsWindows() ? ReadDrivers() : []);
        return SupportBundle.Capture(version, versions, counts, failure, log, build, services.GetService<ArchiveCheckDiagnostics>());
    }

    [SupportedOSPlatform("windows")]
    private static List<Version> ReadDrivers()
    {
        var versions = new List<Version>();
        try
        {
            const string displayAdapters = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
            using var adapters = Registry.LocalMachine.OpenSubKey(displayAdapters);
            if (adapters is null) return versions;
            foreach (var name in adapters.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsAsciiDigit)))
            {
                using var entry = adapters.OpenSubKey(name);
                if (Version.TryParse(entry?.GetValue("DriverVersion") as string, out var version))
                    versions.Add(version);
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            // The driver version is optional.
        }
        return versions;
    }
}
