using NexusMods.Sdk.Localization;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Settings;

namespace NexusMods.CrossPlatform;

/// <summary>
/// Settings related to logging in the Nexus Mods App. 
/// </summary>
public record LoggingSettings : ISettings
{
    /// <summary>
    /// Gets the path to the current log file for the main process.
    /// </summary>
    public ConfigurablePath MainProcessLogFilePath { get; init; }

    /// <summary>
    /// Gets the template path to the archive log file for the main process.
    /// </summary>
    /// <remarks>
    /// For details, see https://nlog-project.org/documentation/v5.0.0/html/P_NLog_Targets_FileTarget_ArchiveFileName.htm
    /// </remarks>
    public ConfigurablePath MainProcessArchiveFilePath { get; init; }

    /// <summary>
    /// Gets the path to the current log file for the slim process.
    /// </summary>
    public ConfigurablePath SlimProcessLogFilePath { get; init; }

    /// <summary>
    /// Gets the path to the current log file for the slim process.
    /// </summary>
    public ConfigurablePath SlimProcessArchiveFilePath { get; init; }

    /// <summary>
    /// Number of previous log files to store.
    /// </summary>
    public int MaxArchivedFiles { get; init; } = 10;

    /// <summary>
    /// Gets the minimum logging level.
    /// </summary>
    public LogLevel MinimumLevel { get; [UsedImplicitly] set; } = LogLevel.Warning;

    /// <summary>
    /// When enabled, logs will be written to the console as well as the log file.
    /// </summary>
    public bool LogToConsole { get; [UsedImplicitly] set; } = ApplicationConstants.IsDebug;

    /// <summary>
    /// Gets the retention span for process logs.
    /// </summary>
    public TimeSpan ProcessLogRetentionSpan { get; } = TimeSpan.FromDays(7);

    /// <summary>
    /// When enabled, shows an exception modal to the user on every observed exception.
    /// </summary>
    public bool ShowExceptions { get; [UsedImplicitly] set; } = true;

    /// <inheritdoc/>
    public static ISettingsBuilder Configure(ISettingsBuilder settingsBuilder)
    {
        return settingsBuilder
            .ConfigureDefault(serviceProvider => CreateDefault(serviceProvider.GetRequiredService<IFileSystem>().OS))
            .ConfigureBackend(StorageBackendOptions.Use(StorageBackends.Json))
            .ConfigureProperty(
                x => x.MinimumLevel,
                new PropertyOptions<LoggingSettings, LogLevel>
                {
                    Section = Sections.General,
                    DisplayNameFactory = static () => UiText.LogLevel,
                    DescriptionFactory = _ => UiText.LogLevelHelp,
                    RequiresRestart = true,
                },
                SingleValueMultipleChoiceContainerOptions.Create(
                    valueComparer: EqualityComparer<LogLevel>.Default,
                    allowedValues:
                    [
                        LogLevel.Error,
                        LogLevel.Warning,
                        LogLevel.Information,
                        LogLevel.Debug,
                        LogLevel.Trace,
                    ],
                    valueToDisplayString: static logLevel => logLevel switch
                    {
                        LogLevel.Trace => UiText.LogTraceLevel,
                        LogLevel.Debug => UiText.LogDebugLevel,
                        LogLevel.Information => UiText.LogInfoLevel,
                        LogLevel.Warning => UiText.LogWarningLevel,
                        LogLevel.Error => UiText.LogErrorLevel,
                        _ => logLevel.ToString(),
                    }
                )
            )
            .ConfigureProperty(
                x => x.LogToConsole,
                new PropertyOptions<LoggingSettings, bool>
                {
                    Section = Sections.DeveloperTools,
                    DisplayNameFactory = static () => UiText.ConsoleLog,
                    DescriptionFactory = _ => UiText.ConsoleLogHelp,
                    RequiresRestart = true,
                },
                new BooleanContainerOptions()
            )
            .ConfigureProperty(
                x => x.ShowExceptions,
                new PropertyOptions<LoggingSettings, bool>
                {
                    Section = Sections.DeveloperTools,
                    DisplayNameFactory = static () => UiText.ShowExceptions,
                    DescriptionFactory = _ => UiText.ShowExceptionsHelp,
                    RequiresRestart = true,
                },
                new BooleanContainerOptions()
            );
    }

    public static AbsolutePath GetLogBaseFolder(IOSInformation os, IFileSystem fs)
    {
        var baseKnownPath = BaseKnownPath(os);
        var baseDirectoryName = GetBaseDirectoryName(os);
        return fs.GetKnownPath(baseKnownPath).Combine(baseDirectoryName);
    }

    public static LoggingSettings CreateDefault(IOSInformation os)
    {
        var baseKnownPath = BaseKnownPath(os);
        var baseDirectoryName = GetBaseDirectoryName(os);

        return new LoggingSettings
        {
            MainProcessLogFilePath = new ConfigurablePath(baseKnownPath, $"{baseDirectoryName}/nexusmods.app.main.current.log"),
            MainProcessArchiveFilePath = new ConfigurablePath(baseKnownPath, $"{baseDirectoryName}/nexusmods.app.main.{{##}}.log"),
            SlimProcessLogFilePath = new ConfigurablePath(baseKnownPath, $"{baseDirectoryName}/nexusmods.app.slim.current.log"),
            SlimProcessArchiveFilePath = new ConfigurablePath(baseKnownPath, $"{baseDirectoryName}/nexusmods.app.slim.{{##}}.log"),
        };
    }
    
    // NOTE: OSX ".App" is apparently special, using _ instead of . to prevent weirdness
    private static string GetBaseDirectoryName(IOSInformation os) => "NMA2/Logs";

    private static KnownPath BaseKnownPath(IOSInformation os)
    {
        var baseKnownPath = NexusMods.Sdk.NmaPaths.SelectBase(os.MatchPlatform(
            onWindows: () => KnownPath.LocalApplicationDataDirectory,
            onLinux: () => KnownPath.XDG_STATE_HOME,
            onOSX: () => KnownPath.LocalApplicationDataDirectory
        ));
        return baseKnownPath;
    }
}
