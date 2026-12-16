using System.Reactive.Linq;
using System.Runtime.CompilerServices;
using DynamicData.Kernel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Controls.Filters;
using NexusMods.App.UI.Controls.TreeDataGrid.Filters;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.Query;
using NexusMods.Sdk.Library;
using NexusMods.Networking.NexusWebApi.UpdateFilters;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Workbench;

public sealed record VersionHint(EntityId File, string Current, string Target, bool Update)
{
    public string Label => Update ? UiText.VUpdate : UiText.VRemove;
}

public sealed class VersionHintComponent(VersionHint value, R3.Observable<VersionHint> changes)
    : AValueComponent<VersionHint>(value, changes), IItemModelComponent<VersionHintComponent>, IComparable<VersionHintComponent>
{
    public static readonly ComponentKey Key = ComponentKey.From("Nma2_VersionAction");

    public int CompareTo(VersionHintComponent? other) =>
        string.CompareOrdinal(Value.Value.Target, other?.Value.Value.Target);

    public FilterResult MatchesFilter(Filter filter) => filter switch
    {
        Filter.UpdateAvailableFilter available => Value.Value.Update == available.ShowWithUpdates ?
            FilterResult.Pass : FilterResult.Fail,
        Filter.VersionFilter version when Value.Value.Target.Contains(version.VersionPattern, StringComparison.OrdinalIgnoreCase) =>
            FilterResult.Pass,
        _ => FilterResult.Indeterminate,
    };
}

/// <summary>Local and Nexus providers, including simultaneous tabs, share one live index per profile.</summary>
internal sealed class VersionHints
{
    internal sealed record ArtworkHint(ModDetails Info, EntityId Page);
    private sealed record Index(Dictionary<EntityId, VersionHint> Hints, Dictionary<EntityId, ArtworkHint> Images);
    private readonly IObservable<Index> _changes;
    private sealed class Session(IObservable<Index> changes)
    {
        public readonly IObservable<Index> Changes = changes;
        public int Readers;
    }
    private static readonly ConditionalWeakTable<IConnection, Dictionary<LoadoutId, Session>> Sessions = new();

    public VersionHints(IServiceProvider services, LoadoutId profile)
    {
        var conn = services.GetRequiredService<IConnection>();
        var sessions = Sessions.GetOrCreateValue(conn);
        _changes = Observable.Defer(() =>
        {
            Session session;
            lock (sessions)
            {
                if (!sessions.TryGetValue(profile, out session!))
                    sessions.Add(profile, session = new Session(Build(services, conn, profile)));
                session.Readers++;
            }
            return session.Changes.Finally(() =>
            {
                // Never replay a stale update or deletion action when reopening a closed list.
                lock (sessions)
                    if (--session.Readers == 0) sessions.Remove(profile);
            });
        });
    }

    private static IObservable<Index> Build(IServiceProvider services, IConnection conn, LoadoutId profile)
    {
        var catalog = VersionCatalog.For(services);
        return Observable.Merge(
                UpdateDocument.ObserveAll(conn).Select(_ => 0),
                LocalFile.ObserveAll(conn).Select(_ => 0),
                NexusModsLibraryItem.ObserveAll(conn).Select(_ => 0),
                LibraryLinkedLoadoutItem.ObserveAll(conn).Select(_ => 0),
                NexusModsFileMetadata.ObserveAll(conn).Select(_ => 0),
                services.GetRequiredService<IModUpdateFilterService>().FilterTrigger.Select(_ => 0))
            .StartWith(0)
            .Throttle(TimeSpan.FromMilliseconds(65))
            .Select(_ => Observable.FromAsync(token => Task.Run(async () =>
            {
                var index = new Dictionary<EntityId, VersionHint>();
                var images = new Dictionary<EntityId, ArtworkHint>();
                try
                {
                    var choices = await catalog.ReadAsync(profile, token);
                    foreach (var choice in choices)
                    {
                        if (choice.File.PageId is { } art)
                            images[choice.File.Id.Value] = new ArtworkHint(choice.File.Info, art);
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
            }, token)))
            .Switch().Replay(1).RefCount();
    }

    public IObservable<ArtworkHint?> ObserveArtwork(EntityId item) => _changes
        .Select(index => index.Images.GetValueOrDefault(item))
        .StartWith((ArtworkHint?)null)
        .DistinctUntilChanged();

    public void Add(CompositeItemModel<EntityId> item)
    {
        item.AddObservable(VersionHintComponent.Key,
            _changes.Select(index => Optional<VersionHint>.Create(index.Hints.GetValueOrDefault(item.Key))).DistinctUntilChanged(),
            static (changes, initial) => new VersionHintComponent(initial, changes));
    }
}
