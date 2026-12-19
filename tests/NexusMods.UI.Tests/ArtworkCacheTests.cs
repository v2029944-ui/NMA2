using Avalonia;
using NexusMods.App.UI.Workbench;
using NexusMods.Features.Updates;
using NexusMods.UI.Tests.Framework;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ArtworkCacheTests(AvaloniaApp app, IServiceProvider services)
{
    [Fact]
    public async Task TileEvictionKeepsVisibleBitmapsAliveAndNeverHidesAPersonalCover()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        var root = Directory.CreateTempSubdirectory("NMA2-artwork-");
        try
        {
            var art = new ModArtwork(services, root.FullName);
            // Every pair of initials is distinct even if the six possible hues collide.
            var mods = Enumerable.Range(0, 96).Select(i =>
                ModDetails.FromName($"{(char)('A' + i / 26)}lpha {(char)('A' + i % 26)}eta v1.0.zip")).ToArray();
            var first = await art.LoadAsync(mods[0], null, default);
            foreach (var mod in mods.Skip(1)) await art.LoadAsync(mod, null, default);
            Assert.Equal(new PixelSize(160, 90), first.PixelSize);
            var reopened = await art.LoadAsync(mods[0], null, default);
            Assert.NotSame(first, reopened);

            using var cover = new MemoryStream(VersionArt.FullCover(2));
            await art.SaveAsync(mods[0], cover, default);
            var requests = Enumerable.Range(0, 24)
                .Select(_ => Task.Run(() => art.LoadAsync(mods[0], null, default)));
            var results = await Task.WhenAll(requests);
            Assert.All(results, image => Assert.Same(results[0], image));
            Assert.Equal(new PixelSize(256, 144), results[0].PixelSize);
            art.Reset(mods[0]);
            Assert.Same(reopened, await art.LoadAsync(mods[0], null, default));
            Assert.Equal(new PixelSize(256, 144), results[0].PixelSize);

            using var garbage = new MemoryStream([1, 2, 3, 4]);
            await Assert.ThrowsAsync<InvalidDataException>(() => art.SaveAsync(mods[0], garbage, default));
            Assert.False(art.HasPersonalCover(mods[0]));
            using var stopped = new CancellationTokenSource();
            stopped.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => art.LoadAsync(mods[0], null, stopped.Token));
        }
        finally { root.Delete(recursive: true); }
    }
}
