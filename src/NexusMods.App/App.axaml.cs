using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using NexusMods.App.UI.WorkspaceSystem;
using Avalonia.Markup.Xaml;
using JetBrains.Annotations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.App.UI;
using NexusMods.App.UI.Settings;
using NexusMods.App.UI.Windows;
using NexusMods.Sdk.Settings;
using ReactiveUI;
using Splat;
using Splat.Microsoft.Extensions.Logging;

namespace NexusMods.App;

public class App : Application
{
    private readonly IServiceProvider _provider;
    private readonly ISettingsManager _settingsManager;

    [UsedImplicitly]
    public App(IServiceProvider provider)
    {
        _provider = provider;
        _settingsManager = provider.GetRequiredService<ISettingsManager>();
    }

    public App()
    {
        throw new UnreachableException("We don't use the Runtime Loader, so this should never be called.");
    }

    public override void Initialize()
    {
        var culture = _settingsManager.Get<LanguageSettings>().UICulture;
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = culture;
        System.Globalization.CultureInfo.CurrentUICulture = culture;
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var loggerFactory = _provider.GetRequiredService<ILoggerFactory>();
        var logger = loggerFactory.CreateLogger<App>();

        var uiCulture = _settingsManager.Get<LanguageSettings>().UICulture;
        logger.LogInformation("Using UI Culture {Culture}", uiCulture.Name);

        Thread.CurrentThread.CurrentUICulture = uiCulture;

        Locator.CurrentMutable.UnregisterCurrent(typeof(IViewLocator));
        Locator.CurrentMutable.Register(() => _provider.GetRequiredService<InjectedViewLocator>(), typeof(IViewLocator));

        Locator.CurrentMutable.UseMicrosoftExtensionsLoggingWithWrappingFullLogger(loggerFactory);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var reactiveWindow = _provider.GetRequiredService<MainWindow>();
            reactiveWindow.ViewModel = _provider.GetRequiredService<MainWindowViewModel>();
            desktop.MainWindow = reactiveWindow;
            var mode = _provider.GetRequiredService<StartupMode>();
            if (mode.SelfTest)
            {
                reactiveWindow.ShowActivated = false;
                reactiveWindow.ShowInTaskbar = false;
                reactiveWindow.Opacity = 0;
                reactiveWindow.Opened += (_, _) => Dispatcher.UIThread.Post(() =>
                {
                    var workspace = reactiveWindow.FindControl<WorkspaceView>("WorkspaceView");
                    mode.WindowReady = reactiveWindow.IsVisible && workspace is { IsEffectivelyVisible: true } &&
                                       workspace.Bounds.Width > 0 && workspace.Bounds.Height > 0;
                    if (mode.WindowReady)
                        logger.LogInformation("NMA2 main window ready ({Culture})", uiCulture.Name);
                    else
                        logger.LogError("NMA2 failed to lay out the main workspace");
                    reactiveWindow.Close();
                }, DispatcherPriority.Background);
            }
            else
            {
                var closing = false;
                void OnDispatcherFailure(object? sender, DispatcherUnhandledExceptionEventArgs e)
                {
                    if (!reactiveWindow.IsVisible || !SupportDialog.CanReport(e.Exception)) return;
                    e.Handled = true;
                    if (closing)
                    {
                        desktop.Shutdown(1);
                        return;
                    }
                    closing = true;
                    ApplicationLog.LogDispatcherFailure(logger, e.Exception);
                    _ = ReportAndExitAsync(e.Exception);
                }

                async Task ReportAndExitAsync(Exception failure)
                {
                    try
                    {
                        await SupportDialog.ShowFailureAsync(reactiveWindow, _provider, failure, fatal: true).ConfigureAwait(true);
                    }
                    catch (Exception secondary) when (SupportDialog.CanReport(secondary))
                    {
                        ApplicationLog.LogDialogFailure(logger, secondary);
                    }
                    finally
                    {
                        desktop.Shutdown(1);
                    }
                }

                Dispatcher.UIThread.UnhandledException += OnDispatcherFailure;
                desktop.Exit += (_, _) => Dispatcher.UIThread.UnhandledException -= OnDispatcherFailure;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
