using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Downloads;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.HttpDownloader;
using NexusMods.Paths;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;

namespace NexusMods.Networking.NexusWebApi;

/// <summary>
/// A Nexus Mods collection download job.
/// </summary>
public class NexusModsCollectionDownloadJob : IJobDefinitionWithStart<NexusModsCollectionDownloadJob, AbsolutePath>, IDownloadJob
{
    /// <summary>
    /// The download destination.
    /// </summary>
    public required AbsolutePath Destination { get; set; }
    private CancellationToken RequestCancellation { get; init; }

    /// <summary>
    /// The collection slug
    /// </summary>
    public required CollectionSlug Slug { get; set; }

    /// <summary>
    /// The revision number of the collection.
    /// </summary>
    public required RevisionNumber Revision { get; set; }

    /// <summary>
    /// Database connection.
    /// </summary>
    public required IConnection Connection { get; init; }

    /// <summary>
    /// The HTTP download job.
    /// </summary>
    public IJobTask<HttpDownloadJob, AbsolutePath>? DownloadJob { get; set; }

    /// <summary>
    /// Nexus Mods API client.
    /// </summary>
    public required INexusApiClient ApiClient { get; set; }


    /// <summary>
    /// The Nexus Mods library.
    /// </summary>
    public required NexusModsLibrary Library { get; set; }

    /// <summary>
    /// Service provider.
    /// </summary>
    public required IServiceProvider ServiceProvider { get; set; }


    /// <summary>
    /// Creates a new <see cref="NexusModsCollectionDownloadJob"/> that downloads a collection file
    /// </summary>
    public static IJobTask<NexusModsCollectionDownloadJob, AbsolutePath> Create(IServiceProvider provider, CollectionSlug slug, RevisionNumber number, AbsolutePath destination,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var monitor = provider.GetRequiredService<IJobMonitor>();
        var job = new NexusModsCollectionDownloadJob
        {
            Slug = slug,
            RequestCancellation = cancellationToken,
            Revision = number,
            Connection = provider.GetRequiredService<IConnection>(),
            Library = provider.GetRequiredService<NexusModsLibrary>(),
            ApiClient = provider.GetRequiredService<INexusApiClient>(),
            Destination = destination,
            ServiceProvider = provider,
        };
        return monitor.Begin<NexusModsCollectionDownloadJob, AbsolutePath>(job);
    }

    /// <inheritdoc />
    public ValueTask AddMetadata(ITransaction tx, LibraryFile.New libraryFile)
    {
        DownloadJob?.JobDefinition.CheckAccount();
        _ = new NexusModsCollectionLibraryFile.New(tx, libraryFile.Id)
        {
            CollectionSlug = Slug,
            CollectionRevisionNumber = Revision,
            LibraryFile = libraryFile,
        };
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public async ValueTask<AbsolutePath> StartAsync(IJobContext<NexusModsCollectionDownloadJob> context)
    {
        ArgumentNullException.ThrowIfNull(context);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, RequestCancellation);
        var token = request.Token;
        var session = NexusModsLibrary.CaptureAccount(ServiceProvider);
        var links = await ApiClient.CollectionDownloadLinksAsync(Slug, Revision, true, token).ConfigureAwait(false);
        var uri = links.Data.DownloadLinks.Select(static link => link.Uri).FirstOrDefault(static link =>
            link is { IsAbsoluteUri: true, Scheme: "https", UserInfo.Length: 0 })
            ?? throw new InvalidDataException("No download link for this collection revision");
        token.ThrowIfCancellationRequested();
        var monitor = ServiceProvider.GetRequiredService<IJobMonitor>();
        DownloadJob = HttpDownloadJob.Create(ServiceProvider, uri, new Uri("https://www.nexusmods.com/"), Destination, accountIsCurrent: session);
        return await monitor.AwaitJobAsync(DownloadJob, token).ConfigureAwait(false);
    }
}
