using System.Reactive.Linq;
using System.Runtime.CompilerServices;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;
using NexusMods.Networking.NexusWebApi.UpdateFilters;
using NexusMods.Sdk.Loadouts;
using NexusMods.UI.Sdk;
using R3;
using Observable = System.Reactive.Linq.Observable;

namespace NexusMods.App.UI.Workbench;

/// <summary>Local and Nexus providers, including simultaneous tabs, share one live index per profile.</summary>
internal sealed class VersionHints
{
    internal sealed record ArtworkHint(ModDetails Info, EntityId? Page);
    private sealed record Index(Dictionary<EntityId, VersionHint> Hints, Dictionary<EntityId, ArtworkHint> Images);
    private readonly IObservable<Index> _changes;
    private R3.Observable<Index>? _rows;
    private static readonly ConditionalWeakTable<IConnection, ProfileFeed<Index>> Sessions = new();

    public VersionHints(IServiceProvider services, LoadoutId profile)
    {
        var connection = services.GetRequiredService<IConnection>();
        _changes = Sessions.GetOrCreateValue(connection).Observe(profile, () => Build(services, connection, profile));
    }

    // A single dispatcher callback per index, including when a table has thousands
    // of active rows. Drop the replay buffer with the last observer, so reopening
    // a table cannot briefly display actions from its previous session.
    private R3.Observable<Index> ActiveRows()
    {
        var dispatcher = Dispatcher.UIThread;
        if (!dispatcher.CheckAccess())
            return _changes.ToObservable().ObserveOnUIThreadDispatcher(DispatcherPriority.Background);

        return _rows ??= _changes.Finally(() => _rows = null)
            .ToObservable().ObserveOnUIThreadDispatcher(DispatcherPriority.Background)
            .Replay(1).RefCount();
    }

    // Observe the attributes used by the catalogue instead of materializing five complete
    // model change sets just to learn that something changed. A rename can change the version
    // without touching LocalFile.OriginalPath. Retractions have an attribute id too.
    private static readonly IAttribute[] VersionAttributes =
    [
        UpdateDocument.Key, UpdateDocument.Payload, LocalFile.OriginalPath, LocalFile.TargetGame,
        LibraryFile.FileName, LibraryFile.Hash, LibraryFile.Md5, LibraryFile.Size, LibraryItem.Name,
        LibraryLinkedLoadoutItem.LibraryItem, LoadoutItem.Loadout, LoadoutItem.Parent, LoadoutItem.Disabled,
        Loadout.LoadoutKind, Loadout.Installation,
        NexusModsLibraryItem.FileMetadata, NexusModsLibraryItem.ModPageMetadata,
        NexusModsFileMetadata.Uid, NexusModsFileMetadata.Name, NexusModsFileMetadata.Version,
        NexusModsFileMetadata.UploadedAt, NexusModsFileMetadata.Unavailable, NexusModsFileMetadata.ModPage,
        NexusModsFileMetadata.Size, NexusModsModPageMetadata.Uid, NexusModsModPageMetadata.Name,
        NexusModsModPageMetadata.GameDomain, NexusModsModPageMetadata.UpdatedAt, NexusModsModPageMetadata.DataUpdatedAt,
        NexusModsModPageMetadata.ThumbnailResource, NexusModsModPageMetadata.ThumbnailUri, NexusModsModPageMetadata.FullSizedPictureUri,
        CollectionDownloadExternal.Md5, CollectionDownloadNexusMods.FileUid,
    ];

    private static bool Changed(IDb db, HashSet<AttributeId> attributes)
    {
        foreach (var change in db.RecentlyAdded)
            if (attributes.Contains(change.A)) return true;
        return false;
    }

    private static IObservable<Index> Build(IServiceProvider services, IConnection conn, LoadoutId profile)
    {
        var catalog = services.GetService<IUpdatePlanner>() ?? VersionCatalog.For(services);
        var cache = conn.Db.AttributeCache;
        var watched = VersionAttributes.Select(attribute => cache.GetAttributeId(attribute.Id)).ToHashSet();
        var revisions = conn.Revisions.Where((db, index) => index == 0 || Changed(db, watched));
        return revisions.Select(_ => 0)
            .Merge(services.GetRequiredService<IModUpdateFilterService>().FilterTrigger.Select(_ => 0))
            .Select(_ => Observable.FromAsync(async token =>
            {
                // Cancel the outstanding read immediately, then coalesce the next burst.
                await Task.Delay(TimeSpan.FromMilliseconds(65), token).ConfigureAwait(false);
                var index = new Dictionary<EntityId, VersionHint>();
                var images = new Dictionary<EntityId, ArtworkHint>();
                try
                {
                    var choices = await catalog.ReadAsync(profile, token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    foreach (var choice in choices)
                    {
                        images[choice.File.Id.Value] = new ArtworkHint(choice.File.Info, choice.File.PageId);
                        var change = choice.HasUpdate;
                        if ((!change && !choice.CanClean) || string.IsNullOrEmpty(choice.NextVersion)) continue;
                        var file = choice.File;
                        var hint = new VersionHint(file.Id.Value, file.Info.Version, choice.NextVersion, change);
                        index[file.Id.Value] = hint;
                        // A page can have many optional downloads. Never offer to delete an entire page.
                        if (change && file.PageId is { } page && file.IsInstalled(profile)) index.TryAdd(page, hint);
                        foreach (var use in file.Uses.Where(x => x.Profile == profile)) index[use.Group.Value] = hint;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    services.GetRequiredService<ILogger<VersionHints>>().LogWarning(ex, "Could not list version actions");
                }
                return new Index(index, images);
            }))
            .Switch()
            // Rx's ReplaySubject copies the entire observer array on each row subscription
            // and removal. R3's replay buffer keeps one value and reuses subscription slots.
            .ToObservable().Replay(1).RefCount().AsSystemObservable();
    }

    public IObservable<ArtworkHint?> ObserveArtwork(EntityId item) => _changes
        .Select(index => index.Images.GetValueOrDefault(item))
        .StartWith((ArtworkHint?)null)
        .DistinctUntilChanged();

    public void Add(CompositeItemModel<EntityId> item) =>
        Bind(item, item.Key, null, null, showActions: true);

    // One subscription applies the complete snapshot to each row. Cover loading stays
    // separate because only visible rows should open an image.
    public void Bind(CompositeItemModel<EntityId> item, EntityId file, VersionComponent? version,
        NameComponent? derivedName, bool showActions)
    {
        var row = new Row(item, file, version, derivedName, showActions);
        item.Track(item.WhenActivated((Hints: this, Row: row), static (item, state, disposables) =>
        {
            // The file may have been pinned or updated while this row was inactive.
            if (state.Row.ShowActions) item.Remove<VersionHintComponent>(VersionHintComponent.Key);
            state.Hints.ActiveRows().Subscribe(state.Row, static (index, row) => row.Apply(index)).AddTo(disposables);
        }));
    }

    private sealed record Row(CompositeItemModel<EntityId> Item, EntityId File, VersionComponent? Version,
        NameComponent? DerivedName, bool ShowActions)
    {
        public void Apply(Index index)
        {
            if (Item.IsDisposed) return;
            if (Version != null && index.Images.TryGetValue(File, out var image))
            {
                var info = image.Info;
                Version.Value.Value = string.IsNullOrWhiteSpace(info.Version) ? "—" : info.Version;
                if (DerivedName != null) DerivedName.Value.Value = info.Name;
            }
            if (!ShowActions) return;

            var action = index.Hints.GetValueOrDefault(Item.Key);
            if (Item.TryGet<VersionHintComponent>(VersionHintComponent.Key, out var component))
            {
                if (action != null) component.Value.Value = action;
                else Item.Remove<VersionHintComponent>(VersionHintComponent.Key);
            }
            else if (action != null)
                Item.AddOwned(VersionHintComponent.Key, action, static value => new VersionHintComponent(value));
        }
    }
}
