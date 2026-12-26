using NexusMods.Sdk.Localization;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Sdk.Library;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.App.UI.Extensions;
using NexusMods.App.UI.Overlays;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk;
using R3;
using ReactiveUI.Fody.Helpers;

namespace NexusMods.App.UI.Pages.CollectionDownload;

public interface IManualDownloadRequiredOverlayViewModel : IOverlayViewModel
{
    string DownloadName { get; }
    string ExpectedHash { get; }
    string ExpectedSize { get; }

    bool HasInstructions { get; }
    string Instructions { get; }

    bool IsCheckingFile { get; }
    bool IsIncorrectFile { get; }
    string ReceivedHash { get; }

    ReactiveCommand CommandCancel { get; }
    ReactiveCommand CommandOpenBrowser { get; }
    ReactiveCommand CommandAddFile { get; }
    ReactiveCommand CommandTryAgain { get; }
    ReactiveCommand CommandReportBug { get; }
}

public class ManualDownloadRequiredOverlayDesignViewModel : AOverlayViewModel<IManualDownloadRequiredOverlayViewModel>, IManualDownloadRequiredOverlayViewModel
{
    public string DownloadName => UiText.ModName;
    public string ExpectedHash => "123abc";
    public string ExpectedSize => LocalizedSize.Format(112 * 1024 * 1024);
    public bool HasInstructions => true;
    public string Instructions => "Click the 3rd link down under the heading “Latest downloads”. Ignore the advert above it. Make sure the file size matches 112mb.";
    public bool IsCheckingFile => true;
    public bool IsIncorrectFile => false;

    public string ReceivedHash => "456def";
    public ReactiveCommand CommandCancel { get; } = new();
    public ReactiveCommand CommandOpenBrowser { get; } = new();
    public ReactiveCommand CommandAddFile { get; } = new();
    public ReactiveCommand CommandTryAgain { get; } = new();
    public ReactiveCommand CommandReportBug { get; } = new();
}

public class ManualDownloadRequiredOverlayViewModel : AOverlayViewModel<IManualDownloadRequiredOverlayViewModel>, IManualDownloadRequiredOverlayViewModel
{
    public ManualDownloadRequiredOverlayViewModel(IServiceProvider serviceProvider, CollectionDownloadExternal.ReadOnly downloadEntity)
    {
        var osInterop = serviceProvider.GetRequiredService<IOSInterop>();
        var avaloniaInterop = serviceProvider.GetRequiredService<IAvaloniaInterop>();
        var libraryService = serviceProvider.GetRequiredService<ILibraryService>();
        var connection = serviceProvider.GetRequiredService<IConnection>();
        var logger = serviceProvider.GetRequiredService<ILogger<ManualDownloadRequiredOverlayViewModel>>();
        var mappingCache = serviceProvider.GetRequiredService<IGameDomainToGameIdMappingCache>();

        DownloadName = downloadEntity.AsCollectionDownload().Name;
        ExpectedHash = downloadEntity.Md5.ToString();
        ExpectedSize = LocalizedSize.Format(downloadEntity.Size.Value);

        HasInstructions = downloadEntity.AsCollectionDownload().Instructions.HasValue;
        Instructions = downloadEntity.AsCollectionDownload().Instructions.ValueOr(string.Empty);

        var gameDomain = mappingCache[downloadEntity.AsCollectionDownload().CollectionRevision.Collection.GameId];
        var revision = downloadEntity.AsCollectionDownload().CollectionRevision;
        var revisionBugsUri = NexusModsUrlBuilder.GetCollectionBugsUri(gameDomain, revision.Collection.Slug, revision.RevisionNumber);

        CommandCancel = new ReactiveCommand(_ => { base.Close(); });
        CommandOpenBrowser = new ReactiveCommand(execute: _ => osInterop.OpenUri(downloadEntity.Uri));

        var registration = serviceProvider.Registration(revision.Collection.GameId);
        CommandAddFile = !registration.Managed
            ? new ReactiveCommand(canExecuteSource: R3.Observable.Return(false), initialCanExecute: false)
            : new ReactiveCommand(
            executeAsync: async (_, _) =>
            {
                var paths = await avaloniaInterop.OpenFilePickerAsync(new FilePickerOpenOptions
                {
                    Title = string.Format(UiText.BrowseDownload, downloadEntity.AsCollectionDownload().Name),
                    AllowMultiple = false,
                });

                if (!paths.TryGetFirst(out var file)) return;

                IsCheckingFile = true;

                var before = connection.Db;
                var localFile = await libraryService.AddLocalFile(file, registration.Id);
                var receivedHash = localFile.AsLibraryFile().Md5.Value;
                ReceivedHash = receivedHash.ToString();

                if (receivedHash == downloadEntity.Md5)
                {
                    logger.LogInformation("Received file with matching hash for download `{DownloadName}` (index={Index})", downloadEntity.AsCollectionDownload().Name, downloadEntity.AsCollectionDownload().ArrayIndex);
                    base.Close();
                    return;
                }

                logger.LogWarning("Received file with hash `{ActualHash}` that doesn't match expected hash of `{ExpectedHash}` for download `{DownloadName}` (index={Index})", receivedHash, downloadEntity.Md5, downloadEntity.AsCollectionDownload().Name, downloadEntity.AsCollectionDownload().ArrayIndex);

                IsCheckingFile = false;
                IsIncorrectFile = true;

                var id = LibraryItemId.From(localFile.Id);
                if (LibraryItem.Load(before, id).IsValid()) return;
                var discard = new UnusedDownload(localFile);
                await ProfileAccess.RunAsync(connection, db => db.CanEditArchive(id) && discard.CanDiscard(db), async () =>
                {
                    using var tx = connection.BeginTransaction();
                    tx.ProtectArchive(connection.Db, id);
                    tx.Add(discard);
                    tx.Delete(localFile, recursive: true);
                    await tx.Commit().ConfigureAwait(false);
                }).ConfigureAwait(false);
            },
            awaitOperation: AwaitOperation.Drop,
            configureAwait: false
        );

        CommandTryAgain = new ReactiveCommand(_ =>
        {
            // reset
            IsCheckingFile = false;
            IsIncorrectFile = false;
            ReceivedHash = string.Empty;
        });

        CommandReportBug = new ReactiveCommand(execute: _ => osInterop.OpenUri(revisionBugsUri));
    }

    // Do not discard a previously known, replaced or newly linked archive on a checksum mismatch.
    private sealed class UnusedDownload(LocalFile.ReadOnly added) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public bool CanDiscard(IDb db)
        {
            var current = LocalFile.Load(db, added.Id);
            return current.IsValid() &&
                   string.Equals(current.OriginalPath, added.OriginalPath, StringComparison.Ordinal) &&
                   current.AsLibraryFile().Hash == added.AsLibraryFile().Hash &&
                   LibraryLinkedLoadoutItem.FindByLibraryItem(db, added.Id).Count == 0;
        }

        public void Apply(ITransaction tx, IDb basis)
        {
            if (!CanDiscard(basis)) throw new InvalidOperationException("The download changed or is now in use.");
        }
    }

    public string DownloadName { get; }
    public string ExpectedHash { get; }
    public string ExpectedSize { get; }

    public bool HasInstructions { get; }
    public string Instructions { get; }

    [Reactive] public bool IsCheckingFile { get; private set; }
    [Reactive] public bool IsIncorrectFile { get; private set; }
    [Reactive] public string ReceivedHash { get; private set; } = string.Empty;

    public ReactiveCommand CommandCancel { get; }
    public ReactiveCommand CommandOpenBrowser { get; }
    public ReactiveCommand CommandAddFile { get; }
    public ReactiveCommand CommandTryAgain { get; }
    public ReactiveCommand CommandReportBug { get; }
}
