using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reactive;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Logging;
using NexusMods.Abstractions.Serialization;
using NexusMods.Sdk.Settings;
using NexusMods.Sdk.Library;
using NexusMods.App.Commandline;
using NexusMods.App.UI;
using NexusMods.App.UI.Settings;
using NexusMods.Backend;
using NexusMods.Backend.Games.Locators;
using NexusMods.CrossPlatform;
using NexusMods.DataModel;
using NexusMods.DataModel.SchemaVersions;
using NexusMods.Paths;
using NexusMods.ProxyConsole;
using NexusMods.Sdk;
using NexusMods.SingleProcess;
using NexusMods.SingleProcess.Exceptions;
using NLog.Extensions.Logging;
using NLog.Targets;
using ReactiveUI;
using Spectre.Console;

namespace NexusMods.App;

public class Program
{
    private static ILogger<Program> _logger = default!;

    [STAThread]
    public static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        // This code will not work properly if it comes after anything that uses the console. So we need to do this first.
        if (OperatingSystem.IsWindows())
            ConsoleHelper.EnsureConsole();

        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            NLog.LogManager.GetLogger("NexusMods.App.Program").Fatal(e.ExceptionObject as Exception, CultureInfo.InvariantCulture, "Unhandled application failure");
            NLog.LogManager.Flush(TimeSpan.FromSeconds(2));
        };
        TaskScheduler.UnobservedTaskException += static (sender, e) =>
        {
            if (_logger is { } logger)
                LogMessages.UnobservedTaskException(logger, e.Exception, sender, sender?.GetType());
            else
                NLog.LogManager.GetLogger("NexusMods.App.Program").Error(e.Exception, CultureInfo.InvariantCulture, "Unobserved background task failure");
            e.SetObserved();
        };

        if (args is ["--library", ..])
        {
            try
            {
                var summary = args switch
                {
                    [_, "verify", var source] => LibraryBackup.Run("verify", source),
                    [_, "backup" or "restore", var source, var target] => LibraryBackup.Run(args[1], source, target),
                    [_, "match", var source, var folder] => LibraryBackup.Run(args[1], source, archiveFolder: folder),
                    [_, "pack" or "restore-with-archives", var source, var target, var folder] => LibraryBackup.Run(args[1], source, target, folder),
                    _ => throw new ArgumentException("Usage: --library backup <DataModel> <new snapshot> | verify <snapshot> | restore <snapshot> <new DataModel> | match <snapshot> <NX folder> | pack <snapshot> <new snapshot> <NX folder> | restore-with-archives <snapshot> <new DataModel> <NX folder>", nameof(args)),
                };
                Console.WriteLine(summary);
                return 0;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                                       or NmaImportException or ArgumentException or InvalidOperationException
                                       or System.Text.Json.JsonException or NotSupportedException or OverflowException)
            {
                Console.Error.WriteLine(ex.Message);
                return 2;
            }
        }

        var startupMode = StartupMode.Parse(args);
        if (startupMode.SelfTest)
        {
            // Never open an existing profile or its settings during a packaging test.
            if (Directory.Exists(Path.Combine(AppContext.BaseDirectory, "NMA2")))
            {
                Console.Error.WriteLine("Run --self-test in a fresh copy of NMA2.");
                return 2;
            }
            if (OperatingSystem.IsLinux() && ApplicationConstants.InstallationMethod == InstallationMethod.AppImage)
                return RunAppImageSelfTest(startupMode);

            Environment.SetEnvironmentVariable("NMA2_PORTABLE", "1");
        }
        else if (OperatingSystem.IsLinux() && NmaPaths.IsPortable && ApplicationConstants.InstallationMethod == InstallationMethod.AppImage)
        {
            Console.Error.WriteLine("An AppImage cannot store portable data. Use the extracted ZIP or unset NMA2_PORTABLE.");
            return 2;
        }

        return Run(startupMode);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static int RunAppImageSelfTest(StartupMode startupMode)
    {
        // AppImage mounts the executable directory read-only. Isolate all settings,
        // account markers, databases and the CLI sync file before creating either host.
        var home = Directory.CreateTempSubdirectory("nma2-self-test-");
        try
        {
            Environment.SetEnvironmentVariable("NMA2_PORTABLE", null);
            Environment.SetEnvironmentVariable("HOME", home.FullName);
            Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", home.CreateSubdirectory(".config").FullName);
            Environment.SetEnvironmentVariable("XDG_CACHE_HOME", home.CreateSubdirectory(".cache").FullName);
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", home.CreateSubdirectory(".local/share").FullName);
            Environment.SetEnvironmentVariable("XDG_STATE_HOME", home.CreateSubdirectory(".local/state").FullName);
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", Directory.CreateDirectory(Path.Combine(home.FullName, "run"),
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName);

            // Fail closed if an early filesystem initialization cached the user's paths.
            var fs = FileSystem.Shared;
            KnownPath[] paths = [KnownPath.XDG_DATA_HOME, KnownPath.XDG_STATE_HOME, KnownPath.XDG_RUNTIME_DIR, KnownPath.LocalApplicationDataDirectory];
            if (paths.Any(path => !fs.GetKnownPath(path).ToString().StartsWith(home.FullName + "/", StringComparison.Ordinal)))
            {
                Console.Error.WriteLine("Could not isolate the AppImage self-test profile.");
                return 2;
            }

            return Run(startupMode);
        }
        finally
        {
            home.Delete(recursive: true);
        }
    }

    private static int Run(StartupMode startupMode)
    {
        MainThreadData.SetMainThread();

        using var host = CreateApplicationHost(startupMode);
        try
        {
            StartServices(host, startupMode);
        }
        catch (Exception ex) when (DatabaseFailure(ex) is { } failure)
        {
            LogMessages.DatabaseOpenFailed(_logger, ex);
            Console.Error.WriteLine(failure.Message);
            return 2;
        }
        return RunApplication(host, startupMode);
    }

    // Wait() can wrap the failure in an AggregateException. Keep the translated
    // database message instead of showing a native error containing local paths.
    private static Exception? DatabaseFailure(Exception error)
    {
        for (Exception? cause = error; cause != null; cause = cause.InnerException)
        {
            if (cause is InvalidDataException or NmaImportException) return cause;
            if (cause is AggregateException { InnerExceptions.Count: > 1 }) return null;
        }
        return null;
    }

    private static IHost CreateApplicationHost(StartupMode startupMode)
    {
        LoggingSettings loggingSettings;
        ExperimentalSettings experimentalSettings;
        GameLocatorSettings gameLocatorSettings;
        using (var settingsHost = BuildSettingsHost())
        {
            var settingsManager = settingsHost.Services.GetRequiredService<ISettingsManager>();
            var culture = settingsManager.Get<LanguageSettings>().UICulture;
            System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
            System.Globalization.CultureInfo.CurrentUICulture = culture;
            loggingSettings = settingsManager.Get<LoggingSettings>();
            if (startupMode.SelfTest) loggingSettings = loggingSettings with { MinimumLevel = LogLevel.Information };
            experimentalSettings = settingsManager.Get<ExperimentalSettings>();
            gameLocatorSettings = settingsManager.Get<GameLocatorSettings>();
        }

        return BuildHost(startupMode, loggingSettings, experimentalSettings, gameLocatorSettings);
    }

    private static void StartServices(IHost host, StartupMode startupMode)
    {
        var services = host.Services;
        _logger = services.GetRequiredService<ILogger<Program>>();

        // Okay to do wait here, as we are in the main process thread.
        host.StartAsync().Wait(timeout: TimeSpan.FromMinutes(5));

        if (startupMode.RunAsMain)
        {
            var dataModelSettings = services.GetRequiredService<ISettingsManager>().Get<DataModelSettings>();
            var fileSystem = services.GetRequiredService<IFileSystem>();
            var osInterop = services.GetRequiredService<IOSInterop>();

            var modelExists = dataModelSettings.MnemonicDBPath.ToPath(fileSystem).DirectoryExists();

            _ = Task.Run(async () =>
            {
                try
                {
                    var archiveLocation = dataModelSettings.ArchiveLocations[0].ToPath(fileSystem);
                    var mount = await osInterop.GetFileSystemMount(archiveLocation);
                    if (mount is not null) _logger.LogInformation("Archives are stored at {Path} on mount {Mount}", archiveLocation, mount);
                    else _logger.LogWarning("Failed to find file system mount for {Path}", archiveLocation);
                }
                catch (Exception e)
                {
                    _logger.LogWarning(e, "Failed to get file system mounts");
                }
            });

            // This will startup the MnemonicDb connection
            var migration = services.GetRequiredService<MigrationService>();
            if (modelExists)
            {
                // Run the migrations
                migration.MigrateAll().Wait();
            }
            else
            {
                // Otherwise, perform the initial setup
                migration.InitialSetup().Wait();
            }
        }

        // Start the CLI server if we are the main process.
        var cliServer = services.GetService<CliServer>();
        cliServer?.StartCliServerAsync().Wait(timeout: TimeSpan.FromSeconds(5));

        LogMessages.RuntimeInformation(_logger, RuntimeInformation.OSDescription, RuntimeInformation.FrameworkDescription, ApplicationConstants.InstallationMethod);

        RxApp.DefaultExceptionHandler = Observer.Create<Exception>(ex =>
        {
            LogMessages.UnobservedReactiveThrownException(_logger, ex);
        });
    }

    private static int RunApplication(IHost host, StartupMode startupMode)
    {
        var services = host.Services;
        try
        {
            if (startupMode.RunAsMain)
            {
                LogMessages.StartingProcess(_logger, Environment.ProcessPath, Environment.ProcessId, []);

                if (startupMode.ShowUI)
                {
                    var task = RunCliTaskAsMain(services, startupMode);
                    var exitCode = Startup.Main(services, []);
                    if (exitCode != 0) return exitCode;
                    if (startupMode.SelfTest && !startupMode.WindowReady) return 1;
                    return task.Result;
                }
                else
                {
                    var task = RunCliTaskAsMain(services, startupMode);
                    return task.Result;
                }
            }
            else
            {
                var task = RunCliTaskRemotely(services, startupMode);
                return task.Result;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception");
            return 1;
        }
        finally
        {
            // Wait for 15 seconds for the host to stop, otherwise kill the process
            if (!host.StopAsync().Wait(timeout: TimeSpan.FromSeconds(15)))
                Environment.Exit(1);
        }
    }


    private static async Task<int> RunCliTaskRemotely(IServiceProvider services, StartupMode startupMode)
    {
        var client = services.GetRequiredService<CliClient>();
        var syncFile = services.GetRequiredService<SyncFile>();
        try
        {
            await client.ExecuteCommand(startupMode.Args, AnsiConsole.Console);
            return 0;
        }
        catch (NoMainProcessStarted)
        {
            var interop = services.GetRequiredService<IOSInterop>();
            var ownExe = interop.GetRunningExecutablePath(out _);
            _logger.LogInformation("No main process started, starting {OwnExe}", ownExe);
            var processInfo = new ProcessStartInfo
            {
                FileName = ownExe.ToString(),
                Arguments = "",
                UseShellExecute = true,
            };
            var process = Process.Start(processInfo);
            if (process is null)
            {
                _logger.LogError("Failed to start main process {OwnExe}", ownExe);
                return 1;
            }
            else
            {
                _logger.LogInformation("Started main process {OwnExe} with id {ProcessId}", ownExe, process.Id);
            }

            var st = Stopwatch.StartNew();
            while (!syncFile.IsMainRunning)
            {
                await Task.Delay(100);
                if (st.Elapsed > TimeSpan.FromSeconds(60))
                {
                    _logger.LogError("Main process {OwnExe} did not start", ownExe);
                    return 1;
                }
            }

            await client.ExecuteCommand(startupMode.Args, AnsiConsole.Console);
            return 0;
        }
    }

    /// <summary>
    /// Runs the CLI task in this process. 
    /// </summary>
    private static Task<int> RunCliTaskAsMain(IServiceProvider provider, StartupMode startupMode)
    {
        if (!startupMode.ExecuteCli)
            return Task.FromResult(0);
        var configurator = provider.GetRequiredService<CommandLineConfigurator>();
        _logger.LogInformation("Starting with Spectre.Cli");
        return configurator.RunAsync(startupMode.Args, new SpectreRenderer(AnsiConsole.Console), CancellationToken.None);
    }

    private static IHost BuildSettingsHost()
    {
        var host = new HostBuilder()
            .ConfigureServices(services => services
                .AddSingleton(FileSystem.Shared)
                .AddSettingsManager()
                .AddSerializationAbstractions()
                .AddStorageBackend<JsonStorageBackend>()
                .AddSettings<LanguageSettings>()
                .AddSettings<LoggingSettings>()
                .AddSettings<ExperimentalSettings>()
                .AddSettings<GameLocatorSettings>()
            )
            .ConfigureLogging((_, builder) => builder
                .ClearProviders()
                .AddSimpleConsole()
                .SetMinimumLevel(LogLevel.Warning)
            )
            .Build();

        return host;
    }

    /// <summary>
    /// Constructs the host for the application, if <paramref name="slimMode"/> is true, the host will not register
    /// most of the services, and will only register what is required to proxy the app to the main process.
    /// <paramref name="isAvaloniaDesigner"/> should be set to true when constructing the host for the Avalonia Designer
    /// and will use the in memory database 
    /// </summary>
    private static IHost BuildHost(
        StartupMode startupMode,
        LoggingSettings loggingSettings,
        ExperimentalSettings experimentalSettings,
        GameLocatorSettings? gameLocatorSettings = null)
    {
        var observableTarget = new ObservableLoggingTarget();
        var host = new HostBuilder().ConfigureServices(services =>
        {
            var s = services.AddApp(
                addStandardGameLocators: !startupMode.SelfTest,
                startupMode: startupMode,
                experimentalSettings: experimentalSettings,
                gameLocatorSettings: gameLocatorSettings).Validate();

            if (loggingSettings.ShowExceptions)
                s.AddSingleton<IObservableExceptionSource, ObservableLoggingTarget>(_ => observableTarget);

            if (startupMode.IsAvaloniaDesigner)
            {
                s.OverrideSettingsForTests<DataModelSettings>(settings => settings with { UseInMemoryDataModel = true, });
            }
        })
        .ConfigureLogging((_, builder) => AddLogging(observableTarget, builder, loggingSettings, startupMode))
        .Build();

        return ApplicationConstants.IsDebug ? new DebuggingHost(host) : host;
    }

    private static void AddLogging(ObservableLoggingTarget observableLoggingTarget, ILoggingBuilder loggingBuilder, LoggingSettings settings, StartupMode startupMode)
    {
        var fs = FileSystem.Shared;
        var config = new NLog.Config.LoggingConfiguration();

        const string defaultLayout = "${processtime} [${level:uppercase=true}] (${logger}) ${message:withexception=true}";
        const string defaultHeader = "############ NMA2 log file - ${longdate} ############";

        FileTarget fileTarget;
        if (startupMode.RunAsMain)
        {
            fileTarget = new FileTarget("file")
            {
                FileName = settings.MainProcessLogFilePath.ToPath(fs).GetFullPath(),
                ArchiveFileName = settings.MainProcessArchiveFilePath.ToPath(fs).GetFullPath(),
            };
        }
        else
        {
            fileTarget = new FileTarget("file")
            {
                FileName = settings.SlimProcessLogFilePath.ToPath(fs).GetFullPath(),
                ArchiveFileName = settings.SlimProcessArchiveFilePath.ToPath(fs).GetFullPath(),
            };
        }

        fileTarget.ArchiveOldFileOnStartup = true;
        fileTarget.MaxArchiveFiles = settings.MaxArchivedFiles;
        fileTarget.MaxArchiveDays = (int)settings.ProcessLogRetentionSpan.TotalDays;
        fileTarget.Layout = LogPrivacy.LayoutFor(defaultLayout);
        fileTarget.Header = defaultHeader;

        if (settings.LogToConsole)
        {
            var layout = LogPrivacy.LayoutFor("${processtime} [${level:uppercase=true}] ${message:withexception=true}");
            ConsoleTarget? console = new("console");
            try
            {
                console.Layout = layout;
                config.AddRuleForAllLevels(console);
                console = null; // Owned by NLog once the rule has been registered.
            }
            finally { console?.Dispose(); }
        }

        config.AddRuleForAllLevels(fileTarget);
        config.AddRuleForAllLevels(observableLoggingTarget);


        // NOTE(erri120): RemoveLoggerFactoryFilter prevents
        // the global minimum level to take effect.
        // https://github.com/Nexus-Mods/NexusMods.App/issues/250
        var options = new NLogProviderOptions
        {
            RemoveLoggerFactoryFilter = false,
        };

        var frameworkLevel = settings.MinimumLevel >= LogLevel.Warning ? settings.MinimumLevel : LogLevel.Warning;
        loggingBuilder.AddFilter("Microsoft", frameworkLevel);
        loggingBuilder.AddFilter("System", frameworkLevel);
        loggingBuilder.AddFilter("Avalonia.ReactiveUI", frameworkLevel);

        loggingBuilder.ClearProviders();
        loggingBuilder.SetMinimumLevel(settings.MinimumLevel);
        loggingBuilder.AddNLog(config, options);
    }

    /// <summary>
    /// Don't Delete this method. It's used by the Avalonia Designer.
    /// </summary>
    // ReSharper disable once UnusedMember.Local
    // ReSharper disable once UnusedMember.Global
    public static AppBuilder BuildAvaloniaApp()
    {
        var startupMode = new StartupMode()
        {
            RunAsMain = true,
            ShowUI = false,
            ExecuteCli = false,
            IsAvaloniaDesigner = true,
            Args = [],
            OriginalArgs = [],
        };

        var host = BuildHost(startupMode,
            LoggingSettings.CreateDefault(OSInformation.Shared),
            experimentalSettings: new ExperimentalSettings()
        );

        host.StartAsync().GetAwaiter().GetResult();

        DesignerUtils.Activate(host.Services);

        return Startup.BuildAvaloniaApp(host.Services);
    }
}

file class DebuggingHost : IHost
{
    private readonly IHost _inner;
    private readonly ILogger _logger;

    public DebuggingHost(IHost inner)
    {
        _inner = inner;
        _logger = inner.Services.GetRequiredService<ILogger<DebuggingHost>>();
    }

    public Task StartAsync(CancellationToken cancellationToken) => _inner.StartAsync(cancellationToken);
    public Task StopAsync(CancellationToken cancellationToken) => _inner.StopAsync(cancellationToken);
    public IServiceProvider Services => _inner.Services;

    [SuppressMessage("ReSharper", "LocalizableElement")]
    public void Dispose()
    {
        // NOTE(erri120): I'm doing reflection and you can't stop me.
        if (_inner.Services is not ServiceProvider services) throw new NotSupportedException();

        var rootPropertyInfo = services.GetType().GetProperty(name: "Root", BindingFlags.Instance | BindingFlags.NonPublic);
        if (rootPropertyInfo is null) throw new NotSupportedException();

        var root = rootPropertyInfo.GetMethod?.Invoke(services, parameters: null);
        if (root is not IServiceScope scope) throw new NotSupportedException();
        if (scope.GetType().Name != "ServiceProviderEngineScope") throw new NotSupportedException();

        var fieldInfo = scope.GetType().GetField("_disposables", BindingFlags.NonPublic | BindingFlags.Instance);
        if (fieldInfo is null) throw new NotSupportedException();

        var fieldValue = fieldInfo.GetValue(scope);
        if (fieldValue is not List<object> tempList) throw new NotSupportedException();

        var disposableServices = tempList.ToArray();
        Log("Disposing `{0}` services", disposableServices.Length);

        Reloaded.Memory.Utilities.Box<bool> didDispose = false;

        _ = Task.Run(async () =>
        {
            var delay = TimeSpan.FromSeconds(5);
            await Task.Delay(delay);

            // ReSharper disable once AccessToModifiedClosure
            bool isDisposed = didDispose;
            if (isDisposed) return;

            Log("Failed to dispose `{0}` services withing `{1}` seconds", disposableServices.Length, delay.TotalSeconds);
            foreach (var disposableService in disposableServices)
            {
                var disposableType = disposableService switch
                {
                    IDisposable => "sync",
                    IAsyncDisposable => "async",
                    _ => throw new NotSupportedException(),
                };

                Log("Type={0} HashCode={1} DisposableType={2}", disposableService.GetType(), disposableService.GetHashCode(), disposableType);
            }

            // NOTE(erri120): If you landed here, that means the app is probably stuck shutting down.
            // Use this opportunity to further debug the issue. You can see all the services that need
            // disposing by inspecting the variables above and checking the logs.
            if (Debugger.IsAttached) Debugger.Break();
            // if (ApplicationConstants.IsCI) Environment.Exit(exitCode: 1);
        });

        _inner.Dispose();
        didDispose = true;
    }

    private void Log(string format, params object?[] arguments)
    {
        _logger.LogDebug(format, arguments);
        if (ApplicationConstants.IsCI) Console.WriteLine(format, arguments);
    }
}
