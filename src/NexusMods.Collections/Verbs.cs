using NexusMods.Sdk.Localization;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Cli;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.ProxyConsole;

namespace NexusMods.Collections;

internal static class Verbs
{
    internal static IServiceCollection AddCollectionVerbs(this IServiceCollection collection) =>
        collection
            .AddVerb(() => InstallCollection);

    [Verb("install-collection", nameof(UiText.CliVerbInstallCollection))]
    private static async Task<int> InstallCollection([Injected] IRenderer renderer,
        [Option("l", "loadout", nameof(UiText.CliOptionCollectionProfile))] Loadout.ReadOnly loadout,
        [Option("s", "slug", nameof(UiText.CliOptionCollectionSlug))] string slug,
        [Option("r", "revision", nameof(UiText.CliOptionCollectionRevision))] int revision,
        [Injected] IJobMonitor monitor,
        [Injected] IServiceProvider serviceProvider,
        [Injected] ILoginManager loginManager,
        [Injected] IConnection connection,
        [Injected] CollectionDownloader collectionDownloader,
        [Injected] CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
        var revisionMetadata = await collectionDownloader.GetOrAddRevision(CollectionSlug.From(slug),
            RevisionNumber.From((ulong)revision), token).ConfigureAwait(false);
        var collectionFile = collectionDownloader.GetLibraryFile(revisionMetadata);

        if (loginManager.IsPremium)
        {
            await collectionDownloader.DownloadItems(revisionMetadata, itemType: CollectionDownloader.ItemType.Required, db: connection.Db,
                cancellationToken: token
            );
        }
        token.ThrowIfCancellationRequested();
        var items = CollectionDownloader.GetItems(revisionMetadata, CollectionDownloader.ItemType.Required);
        var current = connection.Db;
        if (!CollectionDownloader.IsFullyDownloaded(items, current))
        {
            await renderer.TextLine(UiText.CollectionMissingFiles).ConfigureAwait(false);
            var missing = collectionDownloader.GetMissingDownloadLinks(revisionMetadata, current);
            if (missing.Count > 0)
                await renderer.Table([UiText.Name, "URI"], missing.Select(static item => new object[] { item.Download.Name, item.Uri.ToString() })).ConfigureAwait(false);
            return 1;
        }

        var task = InstallCollectionJob.Create(serviceProvider, loadout, collectionFile, revisionMetadata, items);
        var group = await monitor.AwaitJobAsync(task, token).ConfigureAwait(false);
        if (!CollectionDownloader.IsFullyInstalled(items, group.AsCollectionGroup(), connection.Db)) return 1;
        return 0;
    }
}
