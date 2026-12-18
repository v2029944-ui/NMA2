using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public class CatalogLifetimeTests
{
    [Fact]
    public async Task ClosingTheFirstPageKeepsTheSharedCatalogUsable()
    {
        var browser = new NexusUpdateFlowTests.Browser();
        Uri? opened = null;
        browser.Open = uri => opened = uri;
        await using var root = Startup.AddTestServices(new ServiceCollection().AddLogging(),
                $"NMA2-Scoped-{Guid.NewGuid():N}", inMemory: true, GameStore.ManuallyAdded)
            .AddSingleton<IOSInterop>(browser)
            .BuildServiceProvider();

        VersionCatalog first;
        await using (var page = root.CreateAsyncScope())
        {
            first = VersionCatalog.For(page.ServiceProvider);
            Assert.Empty(await first.ReadAsync(null, default));
        }
        var shared = root.GetRequiredService<IUpdateCatalog>();
        Assert.Same(first, shared);
        var address = new Uri("https://www.nexusmods.com/cyberpunk2077/mods/1");
        shared.OpenPage(address);
        Assert.Equal(address, opened);
        Assert.Empty(await shared.ReadAsync(null, default));
    }
}
