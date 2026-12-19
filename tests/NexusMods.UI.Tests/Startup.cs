using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NexusMods.App;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Backend;
using NexusMods.DataModel;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Settings;
using NexusMods.StandardGameLocators.TestHelpers;
using NexusMods.UI.Tests.Framework;
using Xunit.DependencyInjection.Logging;

namespace NexusMods.UI.Tests;

public class Startup
{
    public void ConfigureServices(IServiceCollection services)
    {
        AddTestServices(services, $"NexusMods.UI.Tests.Tests-{Guid.NewGuid()}", inMemory: true, GameStore.ManuallyAdded)
            .AddSingleton<AvaloniaApp>()
            .AddLogging(builder => builder.AddXunitOutput().SetMinimumLevel(LogLevel.Debug))
            .Validate();
    }

    internal static IServiceCollection AddTestServices(IServiceCollection services, string baseDirectory, bool inMemory,
        GameStore store)
    {
        const KnownPath baseKnownPath = KnownPath.EntryDirectory;

        var path = FileSystem.Shared.GetKnownPath(KnownPath.EntryDirectory).Combine("temp").Combine(Guid.NewGuid().ToString());
        path.CreateDirectory();

        return services.AddUniversalGameLocator<Cyberpunk2077Game>(new Version("1.61"), stores: [store])
                .AddApp(addStandardGameLocators: false, startupMode: new StartupMode()
                {
                    ShowUI = false,
                    ExecuteCli = false,
                    RunAsMain = true,
                })
                .OverrideSettingsForTests<DataModelSettings>(settings => settings with
                {
                    UseInMemoryDataModel = inMemory,
                    MnemonicDBPath = new ConfigurablePath(baseKnownPath, $"{baseDirectory}/MnemonicDB.rocksdb"),
                    ArchiveLocations = [
                        new ConfigurablePath(baseKnownPath, $"{baseDirectory}/Archives"),
                    ],
                })
                // A UI test never uses the real account, browser or update preferences.
                .AddSingleton(s => new ModArtwork(s, path.Combine("TestCovers").ToString(),
                    new HttpClient(s.GetRequiredService<NexusAccountTests.FixtureHandler>(), disposeHandler: false)))
                // Only the update service uses the test clock. UI timers keep running in real time.
                .AddSingleton(new FakeTimeProvider(DateTimeOffset.UtcNow))
                .AddSingleton(s => ActivatorUtilities.CreateInstance<ModUpdateService>(s, s.GetRequiredService<FakeTimeProvider>()))
                .AddSingleton<NexusAccountTests.FixtureHandler>()
                .AddSingleton(s => new NexusServiceClient(s.GetRequiredService<NexusAccountTests.FixtureHandler>()))
                .AddSingleton<IAccountStore>(new NexusAccountTests.TestVault())
                .AddSingleton<NexusUpdateFlowTests.Browser>()
                .AddSingleton(s => new OAuth(s.GetRequiredService<NexusMods.Sdk.Jobs.IJobMonitor>(),
                    s.GetRequiredService<ILogger<OAuth>>(), s.GetRequiredService<NexusServiceClient>(),
                    s.GetRequiredService<IIDGenerator>(), s.GetRequiredService<NexusUpdateFlowTests.Browser>(),
                    path.Combine("TestAccount").ToString()))
                .AddSingleton<FomodChoiceTests.Wizard>()
                .AddTransient<NexusMods.Abstractions.GuidedInstallers.IGuidedInstaller>(s => s.GetRequiredService<FomodChoiceTests.Wizard>())
                .AddSingleton(new UpdateSettings(path.Combine("TestPreferences").ToString()));
    }
}

