using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Extensions;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusModsLibrary.Models;
using NexusMods.Abstractions.NexusWebApi;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Networking.HttpDownloader;
using NexusMods.Networking.NexusWebApi;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Jobs;
using NexusMods.Sdk.Library;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Workbench;

/// <summary>Shared library index for version checks and transactional updates.</summary>
internal sealed partial class VersionCatalog(IServiceProvider services, IConnection connection) : NexusMods.Features.Updates.IUpdateCatalog, IDisposable
{
    internal VersionCatalog(IServiceProvider services) : this(services, services.GetRequiredService<IConnection>()) { }

    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _batch.Dispose();
        _checkGate.Dispose();
        foreach (var gate in _reads) gate.Dispose();
        _cache.Clear();
    }

    public static VersionCatalog For(IServiceProvider services) => services.GetRequiredService<VersionCatalog>();

    private readonly NexusMods.Features.Updates.IArchiveReview _reviewer = services.GetService<NexusMods.Features.Updates.IArchiveReview>() ?? new ArchiveReviewer();
    private readonly ILibraryService _library = services.GetRequiredService<ILibraryService>();
    private readonly IFileStore _store = services.GetRequiredService<IFileStore>();
    private readonly IFileSystem _fs = services.GetRequiredService<IFileSystem>();
    private readonly IModUpdateService _updates = services.GetRequiredService<IModUpdateService>();
    private readonly ILoginManager _login = services.GetRequiredService<ILoginManager>();

    public bool SignedIn => _login.IsLoggedIn;
    public bool DirectDownload => _login.IsPremium;

    private static ModUse[] References(IDb db, LibraryItemId id)
    {
        var games = db.Connection.ServiceProvider.GetRequiredService<IGameRegistry>();
        return LibraryLinkedLoadoutItem.FindByLibraryItem(db, id).Select(link =>
        {
            var group = link.AsLoadoutItem();
            var profile = group.Loadout;
            var locked = profile.LoadoutKind != LoadoutKind.Default || !group.HasParent() ||
                         !group.Parent.TryGetAsCollectionGroup(out var parent) || parent.IsReadOnly ||
                         !games.TryGetGameInstallation(profile, out _);
            return new ModUse(group.LoadoutId, link.AsLoadoutItemGroup().LoadoutItemGroupId, profile.Name, profile.LoadoutKind,
                locked, profile.Game.GameId, group.HasParent() ? group.ParentId : null, group.Contains(LoadoutItem.Disabled));
        }).ToArray();
    }

    private static bool InCollection(IDb db, LibraryFile.ReadOnly file)
    {
        if (file.Md5.HasValue && CollectionDownloadExternal.FindByMd5(db, file.Md5.Value).Count > 0) return true;
        var nexus = NexusModsLibraryItem.Load(db, file.Id);
        return nexus.IsValid() && CollectionDownloadNexusMods.FindByFileUid(db, nexus.FileMetadata.Uid).Count > 0;
    }

    private async Task<ModRelease> DescribeAsync(IDb db, LibraryFile.ReadOnly file, CancellationToken token)
    {
        var item = file.AsLibraryItem();
        var nexus = NexusModsLibraryItem.Load(db, file.Id);
        EntityId? page = null;
        EntityId? metadata = null;
        ModDetails info;
        if (nexus.IsValid())
        {
            var meta = nexus.FileMetadata;
            var mod = nexus.ModPageMetadata;
            page = mod.Id;
            metadata = meta.Id;
            info = ModDetails.FromPage(mod.Id.ToString(), mod.Name, meta.Name, meta.Version);
        }
        else info = await ReadDetailsAsync(file, token).ConfigureAwait(false);
        var label = file.FileName.ToString();
        if (nexus.IsValid() && Path.GetExtension(label).ToUpperInvariant() is not (".ZIP" or ".7Z" or ".RAR"))
            label = $"{nexus.FileMetadata.Name} · {nexus.FileMetadata.Version}";
        var rule = Rule(db, item.LibraryItemId);
        var uses = References(db, item.LibraryItemId);
        var local = LocalFile.Load(db, file.Id);
        GameId? targetGame = local.IsValid() && local.TargetGame.HasValue ? local.TargetGame.Value : null;
        if (targetGame == null && uses.Length > 0 && uses.All(u => u.Game == uses[0].Game))
            targetGame = uses[0].Game;
        if (targetGame == null && nexus.IsValid())
            targetGame = services.GetServices<IGameData>().FirstOrDefault(g => g.NexusModsGameId == nexus.FileMetadata.Uid.GameId)?.GameId;
        var release = new ModRelease(item.LibraryItemId, label, (long)file.Size.Value, item.RowCreatedAt(),
            info, uses, InCollection(db, file), page, metadata)
        {
            TargetGame = targetGame,
            ImportedForGame = local.IsValid() && local.TargetGame.HasValue,
            Pinned = rule.Pinned,
            Withdrawn = nexus.IsValid() && nexus.FileMetadata.Unavailable == true,
            ManualMetadata = rule.Metadata,
        };
        return ApplyManualLink(db, release);
    }

    private HashSet<EntityId> UnavailableItems(IDb db, CancellationToken token)
    {
        var missing = new HashSet<EntityId>();
        foreach (var hash in _store.UnavailableExternalContent(token))
        {
            foreach (var file in LibraryFile.FindByHash(db, hash))
            {
                // NX stores leaves. Walk nested archives back to the row that owns each leaf.
                if (file.TryGetAsLibraryArchive(out _)) continue;
                var id = file.Id;
                while (missing.Add(id))
                {
                    var entry = LibraryArchiveFileEntry.Load(db, id);
                    if (!entry.IsValid()) break;
                    id = entry.Parent.Id;
                }
            }
        }
        return missing;
    }

    public Task<ModChoice[]> ReadAsync(LoadoutId? profile, CancellationToken token) =>
        ReadAsync(connection.Db, profile, token);

    private async Task<ModChoice[]> ReadAsync(IDb db, LoadoutId? profile, CancellationToken token)
    {
        var loadout = profile.HasValue ? Loadout.Load(db, profile.Value) : default;
        if (profile.HasValue && (!loadout.IsValid() || loadout.LoadoutKind == LoadoutKind.Deleted))
            throw new SelectionChangedException();
        var game = profile.HasValue ? loadout.Game : null;
        DropDeletedDetails(db);
        var missing = UnavailableItems(db, token);
        var releases = new List<ModRelease>();
        var files = LocalFile.All(db)
            .Where(x => game == null || !x.TargetGame.HasValue || x.TargetGame.Value == game.GameId)
            .Select(x => x.AsLibraryFile())
            .Concat(NexusModsLibraryItem.All(db)
                .Where(x => game == null || x.FileMetadata.Uid.GameId == game.NexusModsGameId)
                .Select(x => LibraryFile.Load(db, x.Id)))
            .Where(x => x.IsValid()).DistinctBy(x => x.Id);
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var row = await DescribeAsync(db, file, token).ConfigureAwait(false);
            if (game != null && row.Uses.Count > 0 &&
                row.Uses.All(use => use.Game != game.GameId)) continue;
            var matchGame = game;
            if (matchGame == null && row.Uses.Count != 0 && row.Uses.All(u => u.Game == row.Uses[0].Game))
                matchGame = Loadout.Load(db, row.Uses[0].Profile).Game;
            if (row.ManualMetadata.HasValue && matchGame != null && row.MetadataId is { } linked &&
                NexusModsFileMetadata.Load(db, linked).Uid.GameId != matchGame.NexusModsGameId) continue;
            if (matchGame != null && matchGame.NexusModsGameId.HasValue)
                row = MatchPage(db, row, matchGame.NexusModsGameId.Value);
            releases.Add(row with { Scope = game?.GameId, Available = !missing.Contains(file.Id) });
        }

        var available = _updates.GetAllModPagesWithUpdates()
            .SelectMany(p => p.updates.FileMappings)
            .Where(m => m.NewerFiles.Length > 0 && m.File.IsValid() && m.NewestFile.IsValid())
            .DistinctBy(m => m.File.Id).ToDictionary(m => m.File.Id, m => m.NewestFile);
        AddLinkedUpdates(db, releases, available);
        return Compare(releases, available, profile);
    }

    internal static ModChoice[] Compare(IReadOnlyCollection<ModRelease> entries,
        IReadOnlyDictionary<EntityId, NexusModsFileMetadata.ReadOnly> available, LoadoutId? profile)
    {
        var candidates = entries.Where(x => !x.Withdrawn && x.Info.Number is { IsPrerelease: false } && x.Info.Family.Length > 0)
            .OrderByDescending(x => x.Info.Number).ThenByDescending(x => x.Added)
            .ToLookup(x => (x.Info.Family, x.Info.Anchor));
        var linked = entries.Where(x => x.Available && !x.Withdrawn && x.PageId.HasValue && (x.Linked ?? x.Info).Number is { IsPrerelease: false })
            .GroupBy(x => (x.PageId, (x.Linked ?? x.Info).Family))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(x => (x.Linked ?? x.Info).Number).ThenByDescending(x => x.Added).First());
        var local = entries.Select(r => r.MetadataId).OfType<EntityId>().ToHashSet();
        return entries.Select(current =>
        {
            var next = candidates[(current.Info.Family, current.Info.Anchor)]
                .FirstOrDefault(candidate => candidate.IsUpgradeOf(current));
            if (current.PageId.HasValue && linked.TryGetValue((current.PageId, (current.Linked ?? current.Info).Family), out var other) &&
                other.IsUpgradeOf(current) && (next == null || other.IsUpgradeOf(next))) next = other;
            NexusModsFileMetadata.ReadOnly? download = null;
            if (current.MetadataId is { } id && available.TryGetValue(id, out var remote) &&
                !local.Contains(remote.Id) && UsableDownload(current, remote) &&
                (next == null || UsableDownload(next, remote)))
            {
                next = null;
                download = remote;
            }
            return new ModChoice(current, next, download);
        }).OrderByDescending(x => x.HasUpdate).ThenByDescending(x => x.File.IsInstalled(profile))
            .ThenBy(x => x.File.Info.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenByDescending(x => x.File.Info.Number).ThenByDescending(x => x.File.Added).ToArray();
    }

    public async Task<ModRelease> FetchAsync(NexusModsFileMetadata.ReadOnly newest, CancellationToken token,
        IProgress<(long Bytes, long Total)>? progress = null, Action<Action<string>?>? waiting = null)
    {
        var existing = NexusModsLibraryItem.FindByFileMetadata(connection.Db, newest).FirstOrDefault();
        if (existing.Id != default(EntityId))
            return await DescribeAsync(connection.Db, LibraryFile.Load(connection.Db, existing.Id), token).ConfigureAwait(false);
        if (DirectDownload) return await DownloadAsync(newest, token, progress).ConfigureAwait(false);

        var queue = services.GetRequiredService<NexusDownloadQueue>();
        var account = _login.UserInfo?.UserId;
        var target = new NexusDownloadQueue.Request(newest.ModPage.GameDomain.ToString(),
            newest.ModPage.Uid.ModId, newest.Uid.FileId, account);
        var uri = NexusModsUrlBuilder.GetFileDownloadUri(newest.ModPage.GameDomain, target.Mod,
            target.File, useNxmLink: account.HasValue);
        NexusDownloadQueue.Source source;
        try
        {
            source = await queue.WaitAsync(target, () =>
            {
                waiting?.Invoke(path => queue.SelectArchive(target, path));
                services.GetRequiredService<IOSInterop>().OpenUri(uri);
            }, token).ConfigureAwait(false);
        }
        finally { waiting?.Invoke(null); }
        token.ThrowIfCancellationRequested();
        if (source.Archive is { } path)
            return (await Task.Run(() => AddArchivesAsync([path], token, expected: newest), token).ConfigureAwait(false)).Single();
        if (source.Link == null || !account.HasValue || _login.UserInfo?.UserId != account)
            throw new InvalidBrowserLinkException();

        var queueEntry = _downloading;
        using TemporaryPath? destination = queueEntry == null ? services.GetRequiredService<TemporaryFileManager>().CreateFile() : null;
        var targetPath = queueEntry != null ? Transfers.Prepare(queueEntry, newest.Id) : destination!.Value.Path;
        var job = await services.GetRequiredService<NexusModsLibrary>().CreateDownloadJob(targetPath, source.Link, token, queueEntry != null).ConfigureAwait(false);
        if (job.JobDefinition.FileMetadata.Id != newest.Id)
        {
            services.GetRequiredService<IJobMonitor>().Cancel(job);
            throw new InvalidBrowserLinkException();
        }
        return await SaveDownloadAsync(job, token, progress).ConfigureAwait(false);
    }

    public async Task<ModRelease[]> AddArchivesAsync(string[] paths, CancellationToken token, IProgress<int>? progress = null,
        ReviewReport? reviewed = null, NexusModsFileMetadata.ReadOnly? expected = null, LoadoutId? profile = null)
    {
        var report = reviewed ?? await _reviewer.ScanAsync(paths, token, progress).ConfigureAwait(false);
        if (!report.CanImport) throw new InvalidDataException("Archive preflight failed");
        using var locks = await _reviewer.LockVerifiedAsync(paths, report, token).ConfigureAwait(false);
        if (expected is { } remote)
        {
            if (paths.Length != 1 || !remote.Size.HasValue ||
                !ModDetails.MatchesDownload(paths[0], (long)_fs.FromUnsanitizedFullPath(paths[0]).FileInfo.Size.Value, remote.ModPage.Uid.ModId.Value,
                    remote.Name, remote.Version, (long)remote.Size.Value.Value))
                throw new VersionMismatchException();
            return [await AddBrowserDownloadAsync(paths[0], remote, token).ConfigureAwait(false)];
        }
        GameId? targetGame = profile.HasValue ? Loadout.Load(connection.Db, profile.Value).Game.GameId : null;
        var result = new List<ModRelease>();
        for (var i = 0; i < paths.Length; ++i)
        {
            token.ThrowIfCancellationRequested();
            var path = _fs.FromUnsanitizedFullPath(paths[i]);
            var existing = LocalFile.All(connection.Db).Where(x => string.Equals(x.OriginalPath, path.ToString(), StringComparison.Ordinal) &&
                    (x.TargetGame.HasValue ? x.TargetGame.Value == targetGame : !targetGame.HasValue))
                .Select(x => x.AsLibraryFile()).ToArray();
            if (existing.Length != 0)
            {
                var stream = path.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
                await using var closeStream = stream.ConfigureAwait(false);
                var hash = await Sdk.Hashes.Xx3Hasher.HashAsync(stream, cancellationToken: token).ConfigureAwait(false);
                var match = existing.FirstOrDefault(f => f.Hash == hash);
                if (match.Id != default(EntityId))
                {
                    result.Add(await DescribeAsync(connection.Db, match, token).ConfigureAwait(false));
                    continue;
                }
            }
            var file = await _library.AddLocalFile(path, targetGame);
            result.Add(await DescribeAsync(connection.Db, file.AsLibraryFile(), token).ConfigureAwait(false));
        }
        return result.ToArray();
    }

    private async Task<ModRelease> AddBrowserDownloadAsync(string path, NexusModsFileMetadata.ReadOnly remote, CancellationToken token)
    {
        var records = NexusModsLibraryItem.FindByFileMetadata(connection.Db, remote).ToArray();
        if (records.Length > 0) return await DescribeAsync(connection.Db, LibraryFile.Load(connection.Db, records[0].Id), token).ConfigureAwait(false);
        using var tx = connection.BeginTransaction();
        var file = await _library.AddLibraryFile(tx, _fs.FromUnsanitizedFullPath(path)).ConfigureAwait(false);
        file.GetLibraryItem(tx).Name = remote.Name;
        tx.Add(file.Id, NexusModsLibraryItem.FileMetadataId, remote.Id);
        tx.Add(file.Id, NexusModsLibraryItem.ModPageMetadataId, remote.ModPage.Id);
        _ = new DownloadedFile.New(tx, file.Id)
        {
            LibraryFile = file,
            DownloadPageUri = NexusModsUrlBuilder.GetFileDownloadUri(remote.ModPage.GameDomain,
                remote.ModPage.Uid.ModId, remote.Uid.FileId, useNxmLink: false),
        };
        token.ThrowIfCancellationRequested();
        var committed = await tx.Commit().ConfigureAwait(false);
        return await DescribeAsync(committed.Db, committed.Remap(file), token).ConfigureAwait(false);
    }

    public async Task<ModRelease> DownloadAsync(NexusModsFileMetadata.ReadOnly newest, CancellationToken token,
        IProgress<(long Bytes, long Total)>? progress = null)
    {
        if (!DirectDownload) throw new InvalidOperationException("Direct download unavailable");
        var records = NexusModsLibraryItem.FindByFileMetadata(connection.Db, newest).ToArray();
        if (records.Length > 0) return await DescribeAsync(connection.Db, LibraryFile.Load(connection.Db, records[0].Id), token).ConfigureAwait(false);
        var queueEntry = _downloading;
        using TemporaryPath? destination = queueEntry == null ? services.GetRequiredService<TemporaryFileManager>().CreateFile() : null;
        var targetPath = queueEntry != null ? Transfers.Prepare(queueEntry, newest.Id) : destination!.Value.Path;
        var job = await services.GetRequiredService<NexusModsLibrary>().CreateDownloadJob(targetPath, newest, cancellationToken: token, resumeFromDisk: queueEntry != null).ConfigureAwait(false);
        return await SaveDownloadAsync(job, token, progress).ConfigureAwait(false);
    }

    internal async Task<ModRelease> SaveDownloadAsync(IJobTask<NexusModsDownloadJob, AbsolutePath> job,
        CancellationToken token, IProgress<(long Bytes, long Total)>? progress = null)
    {
        var http = job.JobDefinition.HttpDownloadJob;
        var state = http.Job.GetJobStateData<IHttpDownloadState>();
        var metadata = job.JobDefinition.FileMetadata;
        var expected = metadata.Size.HasValue ? (long)metadata.Size.Value.Value : 0L;
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (state == null || token.IsCancellationRequested) return;
            var total = state.ContentLength.HasValue ? (long)state.ContentLength.Value.Value : expected;
            progress?.Report(((long)state.TotalBytesDownloaded.Value, total));
        }
        if (state != null) state.PropertyChanged += Changed;
        try
        {
            var monitor = services.GetRequiredService<IJobMonitor>();
            using var cancel = token.Register(() => monitor.Cancel(http));
            var path = await job;
            token.ThrowIfCancellationRequested();
            var bytes = (long)path.FileInfo.Size.Value;
            if (bytes == 0 || (expected > 0 && bytes != expected))
                throw new InvalidDataException("Download size differs from the file on Nexus Mods");
            progress?.Report((bytes, bytes));
        }
        finally
        {
            if (state != null) state.PropertyChanged -= Changed;
        }
        // The validated job is reused. No second HTTP request is issued.
        var file = await _library.AddDownload(job);
        token.ThrowIfCancellationRequested();
        var saved = await DescribeAsync(connection.Db, file, token).ConfigureAwait(false);
        if (saved.MetadataId != metadata.Id) throw new InvalidDataException("Downloaded a different file");
        return saved;
    }
}
