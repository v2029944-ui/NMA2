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

internal sealed class SupportActions(IServiceProvider services, Exception? failure = null)
{
    private IFileSystem Files => services.GetRequiredService<IFileSystem>();
    private AbsolutePath LogFile => services.GetRequiredService<ISettingsManager>()
        .Get<LoggingSettings>().MainProcessLogFilePath.ToPath(Files);

    internal void OpenLogs() => services.GetRequiredService<IOSInterop>().OpenDirectory(LogFile.Parent);

    internal async Task CopyAsync(Window owner)
    {
        var clipboard = owner.Clipboard ?? throw new InvalidOperationException();
        var summary = await Task.Run(Describe).ConfigureAwait(true);
        await clipboard.SetTextAsync(summary).ConfigureAwait(false);
    }

    internal async Task<bool> ExportAsync(IStorageProvider storage)
    {
        using var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = UiText.ExportDiagnostics,
            SuggestedFileName = $"NMA2-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType("ZIP") { Patterns = ["*.zip"] }],
        }).ConfigureAwait(true);
        if (file is null) return false;
        using var archive = await Task.Run(CreateArchive).ConfigureAwait(true);
        var output = await file.OpenWriteAsync().ConfigureAwait(false);
        await using var cleanup = output.ConfigureAwait(false);
        if (output.CanSeek) output.SetLength(0);
        await archive.CopyToAsync(output).ConfigureAwait(false);
        return true;
    }

    private MemoryStream CreateArchive()
    {
        var result = new MemoryStream();
        try
        {
            using var log = ReadOptional(() => LogFile);
            using var build = ReadOptional(() => Files.FromUnsanitizedFullPath(AppContext.BaseDirectory).Combine("BUILD-DATA.txt"));
            SupportBundle.Write(result, Describe(), log, build);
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

    private string Describe()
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
            NLog.LogManager.GetCurrentClassLogger().Warn(e, System.Globalization.CultureInfo.InvariantCulture, "Profile totals unavailable for local diagnostics");
        }

        var version = typeof(SupportActions).Assembly.GetName().Version!;
        return SupportBundle.Describe(version, OperatingSystem.IsWindows() ? ReadDrivers() : [], counts, failure);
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
