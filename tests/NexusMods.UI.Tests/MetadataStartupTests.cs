using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

// The build runs this case in a fresh test process, before any UI fixture can install
// Avalonia's process-wide dispatcher.
[Collection("NMA2 batch database")]
public sealed class MetadataStartupTests(IServiceProvider services)
{
    [Fact]
    public async Task ReadingVersionsInTheBackgroundDoesNotBindTheDispatcherBeforeStartup()
    {
        using var fixture = new NmaFixture();
        await using var data = fixture.Open();
        var manager = data.GetRequiredService<ILoadoutManager>();
        var profile = await manager.CreateLoadout(NmaFixture.Game(data), "Запуск");
        var archive = VersionCatalogTests.Archive(fixture.Root, "Река", "1.0", "bridge");
        var file = Assert.Single(await VersionCatalog.For(data).AddArchivesAsync([archive], default));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var hint = await Task.Run(() => new VersionHints(data, profile.LoadoutId)
            .ObserveArtwork(file.Id.Value).FirstAsync(value => value != null).ToTask(deadline.Token), deadline.Token);
        Assert.Equal("1.0", hint!.Info.Version);

        var app = services.GetRequiredService<AvaloniaApp>();
        await using var host = await app.GetMainWindow().WaitAsync(deadline.Token);
        await WindowHost.OnUi(() =>
        {
            Assert.True(Dispatcher.UIThread.SupportsRunLoops);
            Assert.True(Dispatcher.UIThread.CheckAccess());
            return Task.CompletedTask;
        }).WaitAsync(deadline.Token);
    }
}
