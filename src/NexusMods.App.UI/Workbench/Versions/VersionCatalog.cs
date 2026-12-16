using System.Runtime.CompilerServices;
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

internal sealed class VersionMismatchException : Exception;

internal sealed record ModUse(LoadoutId Profile, LoadoutItemGroupId Group, string Name, LoadoutKind Kind, bool Locked,
    GameId Game, EntityId? Parent, bool Disabled = false);
internal sealed record ModRelease(
    LibraryItemId Id, string FileName, long Bytes, DateTimeOffset Added, ModDetails Info,
    ModUse[] Uses, bool Collection, EntityId? PageId, EntityId? MetadataId, ModDetails? Linked = null, GameId? Scope = null)
{
    public ulong Key => Id.Value.Value;
    public bool Pinned { get; init; }
    public ulong? ManualMetadata { get; init; }
    public uint? ManualFileNumber { get; init; }

    public GameId? TargetGame { get; init; }
    public bool ImportedForGame { get; init; }

    public bool IsUpgradeOf(ModRelease old)
    {
        if (TargetGame.HasValue && old.TargetGame.HasValue && TargetGame != old.TargetGame) return false;
        // A game-specific import does not make an unassigned, unused archive obsolete.
        // A game inferred only from installed profiles can disappear after an update.
        if (ImportedForGame && !old.TargetGame.HasValue && old.Uses.Length == 0 &&
            (!PageId.HasValue || PageId != old.PageId)) return false;
        if (TargetGame.HasValue && old.Editable.Any(use => use.Game != TargetGame.Value)) return false;
        return Info.NewerThan(old.Info) ||
            (PageId.HasValue && PageId == old.PageId && (Linked ?? Info).NewerThan(old.Linked ?? old.Info));
    }
    public bool Unused => Uses.Length == 0 && !Collection;
    public bool IsInstalled(LoadoutId? profile) => Uses.Any(x => x.Profile == profile);
    public bool IsLocked(LoadoutId? profile) => IsInstalled(profile) && !Editable.Any(x => x.Profile == profile);
    public IEnumerable<ModUse> Editable => Uses.Where(x => !x.Locked && (!Scope.HasValue || Scope.Value == x.Game));
    public bool CanReleaseAfterUpdate => !Collection && Editable.Count() == Uses.Length;

    public string Usage => string.Join(Environment.NewLine, Uses.Select(x =>
        $"{(x.Kind == LoadoutKind.Checkpoint ? UiText.VSnapshot : UiText.VProfile)} · {x.Name}")
        .Concat(Collection ? [UiText.VCollection] : []).Distinct());
}

internal sealed record ModChoice(ModRelease File, ModRelease? Next, NexusModsFileMetadata.ReadOnly? Download)
{
    public bool Obsolete => Next != null;
    public bool CanClean => !File.Pinned && Obsolete && File.Unused;
    public string? NextVersion => Download?.Version ?? Next?.Info.Version;
    public EntityId? Target => Next?.Id.Value ?? Download?.Id;
    public IEnumerable<ModUse> Installations => File.Editable.Where(use =>
        Next == null || !Next.Uses.Any(n => n.Profile == use.Profile && n.Parent == use.Parent));

    // The selected profile chooses the game. Uninstalled library files can still be downloaded.
    public bool HasUpdate => !File.Pinned && Target.HasValue && (Installations.Any() || File.Unused && Download.HasValue);
    public bool CanReleaseAfterUpdate => File.CanReleaseAfterUpdate && Installations.Count() == File.Uses.Length;
}

/// <summary>Shared library index for version checks and transactional updates.</summary>
internal sealed partial class VersionCatalog(IServiceProvider services)
{
    private static readonly ConditionalWeakTable<IConnection, VersionCatalog> Instances = new();
    public static VersionCatalog For(IServiceProvider services) =>
        Instances.GetValue(services.GetRequiredService<IConnection>(), _ => new VersionCatalog(services));

    private readonly IConnection _conn = services.GetRequiredService<IConnection>();
    private readonly ILibraryService _library = services.GetRequiredService<ILibraryService>();
    private readonly IFileStore _store = services.GetRequiredService<IFileStore>();
    private readonly IFileSystem _fs = services.GetRequiredService<IFileSystem>();
    private readonly IModUpdateService _updates = services.GetRequiredService<IModUpdateService>();
    private readonly ILoginManager _login = services.GetRequiredService<ILoginManager>();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<EntityId, ModDetails> _cache = new();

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
        if (file.Md5.HasValue && CollectionDownloadExternal.FindByMd5(db, file.Md5.Value).Any()) return true;
        var nexus = NexusModsLibraryItem.Load(db, file.Id);
        return nexus.IsValid() && CollectionDownloadNexusMods.FindByFileUid(db, nexus.FileMetadata.Uid).Any();
    }

    private async Task<ModRelease> Describe(IDb db, LibraryFile.ReadOnly file, CancellationToken token)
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
        else if (!_cache.TryGetValue(file.Id, out info!))
        {
            info = await ModDetails.ReadAsync(file, _store, token).ConfigureAwait(false);
            _cache[file.Id] = info;
        }
        var label = file.FileName.ToString();
        if (nexus.IsValid() && Path.GetExtension(label).ToLowerInvariant() is not (".zip" or ".7z" or ".rar"))
            label = $"{nexus.FileMetadata.Name} · {nexus.FileMetadata.Version}";
        var rule = Rule(db, item.LibraryItemId);
        var uses = References(db, item.LibraryItemId);
        var local = LocalFile.Load(db, file.Id);
        GameId? targetGame = local.IsValid() && local.TargetGame.HasValue ? local.TargetGame.Value : null;
        if (targetGame == null && uses.Length > 0 && uses.All(u => u.Game == uses[0].Game))
            targetGame = uses[0].Game;
        if (targetGame == null && nexus.IsValid())
            targetGame = services.GetServices<IGameData>().FirstOrDefault(g => g.NexusModsGameId == nexus.FileMetadata.Uid.GameId)?.GameId;
        var release = new ModRelease(item.LibraryItemId, label, (long)file.Size.Value, item.GetCreatedAt(),
            info, uses, InCollection(db, file), page, metadata)
        {
            TargetGame = targetGame,
            ImportedForGame = local.IsValid() && local.TargetGame.HasValue,
            Pinned = rule.Pinned,
            ManualMetadata = rule.Metadata,
        };
        return ApplyManualLink(db, release);
    }

    public async Task<ModChoice[]> ReadAsync(LoadoutId? profile, CancellationToken token)
    {
        var db = _conn.Db;
        var game = profile.HasValue ? Loadout.Load(db, profile.Value).Game : null;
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
            var row = await Describe(db, file, token).ConfigureAwait(false);
            if (game != null && row.Uses.Length > 0 &&
                row.Uses.All(use => use.Game != game.GameId)) continue;
            var matchGame = game;
            if (matchGame == null && row.Uses.Length != 0 && row.Uses.All(u => u.Game == row.Uses[0].Game))
                matchGame = Loadout.Load(db, row.Uses[0].Profile).Game;
            if (row.ManualMetadata.HasValue && matchGame != null && row.MetadataId is { } linked &&
                NexusModsFileMetadata.Load(db, linked).Uid.GameId != matchGame.NexusModsGameId) continue;
            if (matchGame != null && matchGame.NexusModsGameId.HasValue)
                row = MatchPage(db, row, matchGame.NexusModsGameId.Value);
            releases.Add(row with { Scope = game?.GameId });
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
        var candidates = entries.Where(x => x.Info.Number is { IsPrerelease: false } && x.Info.Family.Length > 0)
            .OrderByDescending(x => x.Info.Number).ThenByDescending(x => x.Added)
            .ToLookup(x => (x.Info.Family, x.Info.Anchor));
        var linked = entries.Where(x => x.PageId.HasValue && (x.Linked ?? x.Info).Number is { IsPrerelease: false })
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
        IProgress<(long Bytes, long Total)> progress, Action<Action<string>?> waiting)
    {
        var existing = NexusModsLibraryItem.FindByFileMetadata(_conn.Db, newest).FirstOrDefault();
        if (existing.Id != default(EntityId))
            return await Describe(_conn.Db, LibraryFile.Load(_conn.Db, existing.Id), token);
        if (DirectDownload) return await DownloadAsync(newest, token, progress);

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
                waiting(path => queue.SelectArchive(target, path));
                services.GetRequiredService<IOSInterop>().OpenUri(uri);
            }, token);
        }
        finally { waiting(null); }
        token.ThrowIfCancellationRequested();
        if (source.Archive is { } path)
            return (await Task.Run(() => AddArchivesAsync([path], token, expected: newest), token)).Single();
        if (source.Link == null || !account.HasValue || _login.UserInfo?.UserId != account)
            throw new InvalidBrowserLinkException();

        var queueEntry = _downloading;
        await using TemporaryPath? destination = queueEntry == null ? services.GetRequiredService<TemporaryFileManager>().CreateFile() : null;
        var targetPath = queueEntry != null ? TransferPath(queueEntry, newest.Id) : destination!.Value.Path;
        var job = await services.GetRequiredService<NexusModsLibrary>().CreateDownloadJob(targetPath, source.Link, token, queueEntry != null);
        if (job.JobDefinition.FileMetadata.Id != newest.Id)
        {
            services.GetRequiredService<IJobMonitor>().Cancel(job);
            throw new InvalidBrowserLinkException();
        }
        return await SaveDownloadAsync(job, token, progress);
    }

    public async Task<ModRelease[]> AddArchivesAsync(string[] paths, CancellationToken token, IProgress<int>? progress = null,
        ReviewReport? reviewed = null, NexusModsFileMetadata.ReadOnly? expected = null, LoadoutId? profile = null)
    {
        var report = reviewed ?? await ArchiveReview.ScanAsync(paths, token, progress);
        if (!report.CanImport) throw new InvalidDataException("Archive preflight failed");
        using var locks = await ArchiveReview.LockVerifiedAsync(paths, report, token);
        if (expected is { } remote)
        {
            if (paths.Length != 1 || !remote.Size.HasValue ||
                !ModDetails.MatchesDownload(paths[0], new FileInfo(paths[0]).Length, remote.ModPage.Uid.ModId.Value,
                    remote.Name, remote.Version, (long)remote.Size.Value.Value))
                throw new VersionMismatchException();
            return [await AddBrowserDownloadAsync(paths[0], remote, token)];
        }
        GameId? targetGame = profile.HasValue ? Loadout.Load(_conn.Db, profile.Value).Game.GameId : null;
        var result = new List<ModRelease>();
        for (var i = 0; i < paths.Length; ++i)
        {
            token.ThrowIfCancellationRequested();
            var path = _fs.FromUnsanitizedFullPath(paths[i]);
            var existing = LocalFile.All(_conn.Db).Where(x => x.OriginalPath == path.ToString() &&
                    (x.TargetGame.HasValue ? x.TargetGame.Value == targetGame : !targetGame.HasValue))
                .Select(x => x.AsLibraryFile()).ToArray();
            if (existing.Length != 0)
            {
                await using var stream = File.OpenRead(paths[i]);
                var hash = await NexusMods.Sdk.Hashes.Xx3Hasher.HashAsync(stream, cancellationToken: token);
                var match = existing.FirstOrDefault(f => f.Hash == hash);
                if (match.Id != default(EntityId))
                {
                    result.Add(await Describe(_conn.Db, match, token));
                    continue;
                }
            }
            var file = await _library.AddLocalFile(path, targetGame);
            result.Add(await Describe(_conn.Db, file.AsLibraryFile(), token));
        }
        return result.ToArray();
    }

    private async Task<ModRelease> AddBrowserDownloadAsync(string path, NexusModsFileMetadata.ReadOnly remote, CancellationToken token)
    {
        var records = NexusModsLibraryItem.FindByFileMetadata(_conn.Db, remote).ToArray();
        if (records.Length > 0) return await Describe(_conn.Db, LibraryFile.Load(_conn.Db, records[0].Id), token);
        using var tx = _conn.BeginTransaction();
        var file = await _library.AddLibraryFile(tx, _fs.FromUnsanitizedFullPath(path));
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
        var committed = await tx.Commit();
        return await Describe(committed.Db, committed.Remap(file), token);
    }

    public async Task<ModRelease> DownloadAsync(NexusModsFileMetadata.ReadOnly newest, CancellationToken token,
        IProgress<(long Bytes, long Total)> progress)
    {
        if (!DirectDownload) throw new InvalidOperationException("Direct download unavailable");
        var records = NexusModsLibraryItem.FindByFileMetadata(_conn.Db, newest).ToArray();
        if (records.Length > 0) return await Describe(_conn.Db, LibraryFile.Load(_conn.Db, records[0].Id), token);
        var queueEntry = _downloading;
        await using TemporaryPath? destination = queueEntry == null ? services.GetRequiredService<TemporaryFileManager>().CreateFile() : null;
        var targetPath = queueEntry != null ? TransferPath(queueEntry, newest.Id) : destination!.Value.Path;
        var job = await services.GetRequiredService<NexusModsLibrary>().CreateDownloadJob(targetPath, newest, cancellationToken: token, resumeFromDisk: queueEntry != null);
        return await SaveDownloadAsync(job, token, progress);
    }

    internal async Task<ModRelease> SaveDownloadAsync(IJobTask<NexusModsDownloadJob, AbsolutePath> job,
        CancellationToken token, IProgress<(long Bytes, long Total)> progress)
    {
        var http = job.JobDefinition.HttpDownloadJob;
        var state = http.Job.GetJobStateData<IHttpDownloadState>();
        var metadata = job.JobDefinition.FileMetadata;
        var expected = metadata.Size.HasValue ? (long)metadata.Size.Value.Value : 0L;
        void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (state == null || token.IsCancellationRequested) return;
            var total = state.ContentLength.HasValue ? (long)state.ContentLength.Value.Value : expected;
            progress.Report(((long)state.TotalBytesDownloaded.Value, total));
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
            progress.Report((bytes, bytes));
        }
        finally
        {
            if (state != null) state.PropertyChanged -= Changed;
        }
        // The validated job is reused. No second HTTP request is issued.
        var file = await _library.AddDownload(job);
        token.ThrowIfCancellationRequested();
        var saved = await Describe(_conn.Db, file, token);
        if (saved.MetadataId != metadata.Id) throw new InvalidDataException("Downloaded a different file");
        return saved;
    }
}
