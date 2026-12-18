using System.Reactive.Linq;
using Avalonia.Media.Imaging;
using DynamicData;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Downloads;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Resources;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.NexusModsApi;
using NexusMods.Sdk.Resources;
using R3;
using ReactiveUI;

namespace NexusMods.App.UI.Pages.Downloads;

/// <summary>
/// Data provider that transforms IDownloadsService data into CompositeItemModel collections for TreeDataGrid.
/// </summary>
public sealed class DownloadsDataProvider(IServiceProvider serviceProvider) : IDownloadsDataProvider
{
    private readonly IDownloadsService _downloadsService = serviceProvider.GetRequiredService<IDownloadsService>();
    private readonly IGameRegistry _gameRegistry = serviceProvider.GetRequiredService<IGameRegistry>();
    private readonly IConnection _connection = serviceProvider.GetRequiredService<IConnection>();
    private readonly Lazy<IResourceLoader<EntityId, Bitmap>> _thumbnailLoader = new(() => ImagePipelines.GetModPageThumbnailPipeline(serviceProvider));
    private readonly ILogger? _logger = serviceProvider.GetService<ILogger>();


    public IObservable<IChangeSet<CompositeItemModel<DownloadId>, DownloadId>> ObserveDownloads(DownloadsFilter filter) =>
        Source(filter).Transform(ToItemModel);

    private IObservable<IChangeSet<DownloadInfo, DownloadId>> Source(DownloadsFilter filter) =>
        filter.Scope switch
        {
            DownloadsScope.All => _downloadsService.AllDownloads,
            DownloadsScope.Active => _downloadsService.ActiveDownloads,
            DownloadsScope.Completed => _downloadsService.CompletedDownloads,
            DownloadsScope.GameSpecific when filter.GameId.HasValue => _downloadsService.GetDownloadsForGame(filter.GameId.Value),
            _ => throw new ArgumentException($"Invalid filter scope: {filter.Scope}")
        };

    public IObservable<int> CountDownloads(DownloadsFilter filter)
    {
        return Source(filter)
            .QueryWhenChanged(q => q.Count)
            .Prepend(0);
    }

    private CompositeItemModel<DownloadId> ToItemModel(DownloadInfo download)
    {
        var model = new CompositeItemModel<DownloadId>(download.Id);

        try
        {
            model.AddOwned(DownloadColumns.Name.NameComponentKey, download.Name,
                static name => new NameComponent(name.Value, name.AsObservable()));
            model.AddOwned(DownloadColumns.Name.ImageComponentKey, (Provider: this, download),
                static row => row.Provider.CreateIconComponent(row.download));
            model.AddOwned(DownloadColumns.Game.ComponentKey, ResolveGameName(download.GameId.Value),
                static name => new DownloadComponents.GameComponent(name));
            AddProgress(model, download);
            model.AddOwned(DownloadColumns.DownloadRefComponentKey, download, static value => new DownloadRef(value));
            return model;
        }
        catch
        {
            model.Dispose();
            throw;
        }
    }

    private static void AddProgress(CompositeItemModel<DownloadId> model, DownloadInfo download)
    {
        // Read the current values when the UI runs. A delayed tick must never put old
        // progress back after pause, failure or completion. Status itself is immediate.
        var redraw = R3.Observable.Merge(
                download.Progress.AsObservable().Select(static _ => Unit.Default),
                download.DownloadedBytes.AsObservable().Select(static _ => Unit.Default),
                download.TransferRate.AsObservable().Select(static _ => Unit.Default))
            .ThrottleLast(TimeSpan.FromMilliseconds(100))
            .Merge(download.Status.AsObservable().Select(static _ => Unit.Default))
            .ObserveOnUIThreadDispatcher()
            .Replay(1)
            .RefCount();

        var row = (download, redraw);
        model.AddOwned(DownloadColumns.Size.ComponentKey, row, static item => new DownloadComponents.SizeProgressComponent(
            initialDownloaded: item.download.DownloadedBytes.Value,
            initialTotal: item.download.FileSize.Value,
            downloadedObservable: item.redraw.Select(item.download, static (_, d) => d.DownloadedBytes.Value).DistinctUntilChanged(),
            totalObservable: item.download.FileSize.AsObservable()));

        model.AddOwned(DownloadColumns.Speed.ComponentKey, row, static item => new DownloadComponents.SpeedComponent(
            initialTransferRate: item.download.TransferRate.Value,
            transferRateObservable: item.redraw.Select(item.download, static (_, d) => d.TransferRate.Value).DistinctUntilChanged()));

        model.AddOwned(DownloadColumns.Status.ComponentKey, row, static item => new DownloadComponents.StatusComponent(
            initialProgress: item.download.Progress.Value,
            initialStatus: item.download.Status.Value,
            progressObservable: item.redraw.Select(item.download, static (_, d) => d.Progress.Value).DistinctUntilChanged(),
            statusObservable: item.download.Status.AsObservable()));
    }

    public string ResolveGameName(NexusModsGameId nexusModsGameId)
    {
        return _gameRegistry.LocateGameInstallations()
            .FirstOrDefault(g => g.Game.NexusModsGameId.Equals(nexusModsGameId))?.Game.DisplayName
            ?? Language.Downloads_UnknownGame;
    }

    private ImageComponent CreateIconComponent(DownloadInfo download)
    {
        try
        {
            // Try to load FileMetadata from the database
            var fileMetadata = NexusModsFileMetadata.Load(_connection.Db, download.FileMetadataId.Value);

            // Check if the loaded metadata is valid
            if (fileMetadata.IsValid())
            {
                // Use the thumbnail loader with the ModPage ID
                return ImageComponent.FromPipeline(_thumbnailLoader.Value, fileMetadata.ModPageId, ImagePipelines.ModPageThumbnailFallback);
            }
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to load thumbnail for download {DownloadId}", download.Id);
            // Fall through to fallback
        }

        // Return fallback image component if metadata cannot be loaded or is invalid
        return new ImageComponent(ImagePipelines.ModPageThumbnailFallback);
    }


}
