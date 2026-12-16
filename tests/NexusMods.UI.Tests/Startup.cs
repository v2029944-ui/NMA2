using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.App;
using NexusMods.App.UI.Workbench;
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
        const KnownPath baseKnownPath = KnownPath.EntryDirectory;
        var baseDirectory = $"NexusMods.UI.Tests.Tests-{Guid.NewGuid()}";
        
        var path = FileSystem.Shared.GetKnownPath(KnownPath.EntryDirectory).Combine("temp").Combine(Guid.NewGuid().ToString());
        path.CreateDirectory();

        services.AddUniversalGameLocator<Cyberpunk2077Game>(new Version("1.61"), stores: [GameStore.ManuallyAdded])
                .AddApp(addStandardGameLocators: false, startupMode: new StartupMode()
                {
                    ShowUI = false,
                    ExecuteCli = false,
                    RunAsMain = true,
                })
                .OverrideSettingsForTests<DataModelSettings>(settings => settings with
                {
                    UseInMemoryDataModel = true,
                    MnemonicDBPath = new ConfigurablePath(baseKnownPath, $"{baseDirectory}/MnemonicDB.rocksdb"),
                    ArchiveLocations = [
                        new ConfigurablePath(baseKnownPath, $"{baseDirectory}/Archives"),
                    ],
                })
                // A UI test never uses the real account, browser or update preferences.
                .AddSingleton<NexusAccountTests.FixtureHandler>()
                .AddSingleton(s => new NexusServiceClient(s.GetRequiredService<NexusAccountTests.FixtureHandler>()))
                .AddSingleton<IAccountStore>(new NexusAccountTests.TestVault())
                .AddSingleton(new UpdateSettings(path.Combine("TestPreferences").ToString()))
                .AddSingleton<AvaloniaApp>()
                .AddLogging(builder => builder.AddXunitOutput().SetMinimumLevel(LogLevel.Debug))
                .Validate();
    }
}

