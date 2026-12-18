using System.Reactive.Linq;
using NexusMods.Abstractions.Collections.Json;
using NexusMods.App.UI.Controls;
using NexusMods.App.UI.Pages.LibraryPage;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.App.UI.Windows;
using Download = NexusMods.Abstractions.NexusModsLibrary.Models.CollectionDownload;

namespace NexusMods.App.UI.Pages;

/// <summary>Read once for the page. Never promote a file hash or a different entry's version to a version label.</summary>
internal static class CollectionManifest
{
    private const string Unspecified = "—";

    public static IObservable<CollectionRoot> Observe(Func<CancellationToken, ValueTask<CollectionRoot>> read)
    {
        return Observable.FromAsync(token => Task.Run(async () => await read(token).ConfigureAwait(false), token))
            .Where(root => root.Info is not null && root.Mods is not null && Array.TrueForAll(root.Mods, mod => mod is not null))
            .Catch<CollectionRoot, Exception>(error =>
            {
                if (!SupportDialog.CanReport(error)) return Observable.Throw<CollectionRoot>(error);
                if (error is not OperationCanceledException)
                    NLog.LogManager.GetLogger("NMA2.Collections").Warn(error, System.Globalization.CultureInfo.InvariantCulture, "Collection details unavailable");
                return Observable.Empty<CollectionRoot>();
            })
            .Replay(1)
            .RefCount();
    }

    public static void AddDetails(CompositeItemModel<EntityId> model, string name,
        IObservable<CollectionRoot> manifest, Download.ReadOnly download)
    {
        model.AddOwned(SharedColumns.Name.NameComponentKey, name, static value => new NameComponent(value));
        model.AddOwned(SharedColumns.Name.ImageComponentKey, ImagePipelines.ModPageThumbnailFallback,
            static image => new ImageComponent(image));
        model.AddOwned(LibraryColumns.ItemVersion.CurrentVersionComponentKey, (manifest, download),
            static item => Version(item.manifest, item.download));
    }

    public static VersionComponent Version(IObservable<CollectionRoot> manifest, Download.ReadOnly download)
    {
        var index = download.ArrayIndex;
        var name = download.Name;
        var optional = download.IsOptional;
        return new VersionComponent(Unspecified, manifest.Select(root =>
        {
            if ((uint)index >= (uint)root.Mods.Length) return Unspecified;
            var mod = root.Mods[index];
            if (!string.Equals(mod.Name, name, StringComparison.Ordinal) || mod.Optional != optional ||
                string.IsNullOrWhiteSpace(mod.Version)) return Unspecified;
            return mod.Version.Trim();
        }));
    }
}
