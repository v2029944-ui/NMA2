using System.Diagnostics;
using Avalonia;
using Avalonia.ReactiveUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.App.UI;
using NexusMods.App.UI.Converters;
using NexusMods.Sdk;
using Projektanker.Icons.Avalonia;
using Projektanker.Icons.Avalonia.MaterialDesign;
using R3;
using ReactiveUI;
using Splat;

namespace NexusMods.App;

// ReSharper disable once ClassNeverInstantiated.Global
public class Startup
{
    private static bool _hasBeenSetup = false;
#pragma warning disable CS0028 // Disables warning about not being a valid entry point
    
    /// <summary>
    /// Main entry point for the application, the application loop will only exit when the token is cancelled.
    /// </summary>
    public static void Main(IServiceProvider provider, string[] args)
    {
        if (_hasBeenSetup)
            throw new InvalidOperationException("Startup has already been called!");
        
        _hasBeenSetup = true;
        var logger = provider.GetRequiredService<ILogger<Startup>>();
        logger.LogInformation("Version: {Version} Commit: {CommitHash} Build Date: {BuildDate}", ApplicationConstants.Version, ApplicationConstants.CommitHash, ApplicationConstants.BuildDate);

        var builder = BuildAvaloniaApp(provider);
        
        // NOTE(erri120): DI is lazy by default and these services
        // do additional initialization inside their constructors.

        try
        {
            builder.StartWithClassicDesktopLifetime(args);
        }
        catch (Exception e)
        {
            if (Debugger.IsAttached) Debugger.Break();
            logger.LogCritical(e, "Exception crashed the application!");
            throw;
        }
    }
#pragma warning restore CS0028

    public static AppBuilder BuildAvaloniaApp(IServiceProvider serviceProvider)
    {
        var logger = serviceProvider.GetRequiredService<ILogger<Startup>>();
        ReactiveUiExtensions.DefaultLogger = logger;
        IconProvider.Current.Register<MaterialDesignIconProvider>();

        var app = AppBuilder
            .Configure(serviceProvider.GetRequiredService<App>)
            .UsePlatformDetect()
            .With(new X11PlatformOptions
            {
                // NOTE(erri120): Prevents DBus exceptions for tooltips.
                // For details see https://github.com/Nexus-Mods/NexusMods.App/issues/2799
                UseDBusMenu = false,
            })
            .With(new SkiaOptions
            {
                // NOTE(insomnious): Opacity doesn't work on SVGs without this SkiaOptions set. It's needed for when we want to disable\fade SVG icons.
                // For details see https://github.com/AvaloniaUI/Avalonia/pull/9964
                UseOpacitySaveLayer = true,
            })
            .LogToTrace()
            .UseR3(unhandledExceptionHandler: exception =>
            {
                LogMessages.R3UnhandledException(logger, exception);
            })
            .UseReactiveUI();

        Locator.CurrentMutable.UnregisterCurrent(typeof(IViewLocator));
        Locator.CurrentMutable.Register(serviceProvider.GetRequiredService<InjectedViewLocator>, typeof(IViewLocator));
        
        Locator.CurrentMutable.RegisterConstant<IBindingTypeConverter>(new SizeToStringTypeConverter());

        return app;
    }
}
