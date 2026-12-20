using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NexusMods.Abstractions.Loadouts.Exceptions;
using NexusMods.Abstractions.Loadouts.Synchronizers.Rules;
using NexusMods.Hashing.xxHash3;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.FileStore;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Localization;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>Keep every destination intact until all replacements have been extracted and verified.</summary>
internal sealed partial class ApplyFiles : IDisposable
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot clean up a deployment file {File}")]
    private static partial void LogCleanup(ILogger logger, Exception exception, string file);

    private sealed record Change(AbsolutePath Root, AbsolutePath Target, AbsolutePath Staged, AbsolutePath Previous,
        SyncNodePart Before, Hash After, ulong Length);

    private readonly GameInstallation _game;
    private readonly ILogger _logger;
    private readonly FileStream _lease;
    private readonly string _journal;
    internal string JournalPath => _journal;
    private readonly List<Change> _changes = [];
    private bool _publishing;
    private bool _journalCreated;
    private readonly Guid _operation = Guid.NewGuid();
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private string _profile = "";
    private string _basis = "";

    public ApplyFiles(GameInstallation game, ILogger logger) : this(game, logger, recovering: false) { }

    private ApplyFiles(GameInstallation game, ILogger logger, bool recovering)
    {
        _game = game;
        _logger = logger;
        var (recovery, key) = Location(game);
        recovery.CreateDirectory();
        _journal = recovery.Combine(key).Combine("plan.json").GetFullPath();
        // Never unlink a lock on close: another process might have acquired it.
        try
        {
            _lease = File.Open(Path.Combine(Path.GetTempPath(), $"nma2-apply-{key}.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex)
        {
            throw new IOException(UiText.ApplyBusy, ex);
        }
        try
        {
            CheckJournal(recovery.Combine(key + ".json").GetFullPath());
            if (!recovering) CheckJournal(JournalFolder);
        }
        catch
        {
            _lease.Dispose();
            throw;
        }
    }

    private static (AbsolutePath Recovery, string Key) Location(GameInstallation game)
    {
        var folder = game.Locations[LocationId.Game].Path;
        var data = folder.FileSystem.GetKnownPath(NmaPaths.SelectBase(OperatingSystem.IsWindows()
            ? KnownPath.LocalApplicationDataDirectory : KnownPath.XDG_DATA_HOME));
        var full = Path.GetFullPath(folder.GetFullPath());
        var canonical = Path.GetPathRoot(full)!;
        foreach (var part in full[canonical.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = new DirectoryInfo(Path.Combine(canonical, part));
            canonical = directory.Exists && directory.Attributes.HasFlag(FileAttributes.ReparsePoint)
                ? directory.ResolveLinkTarget(true)?.FullName ?? throw new IOException(UiMessage.Format(UiText.ApplyReadFailed, part))
                : directory.FullName;
        }
        if (OperatingSystem.IsWindows()) canonical = canonical.ToUpperInvariant();
        return (data.Combine("NMA2/Recovery"), Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
    }

    internal static void ThrowIfInterrupted(GameInstallation game)
    {
        var (recovery, key) = Location(game);
        CheckJournal(recovery.Combine(key + ".json").GetFullPath());
        CheckJournal(recovery.Combine(key).GetFullPath());
    }

    private static void CheckJournal(string path)
    {
        if (File.Exists(path) || Directory.Exists(path) || new FileInfo(path).LinkTarget != null)
            throw new IOException(UiMessage.Format(UiText.ApplyInterrupted, path));
    }

    internal static void CheckGame(GameInstallation game)
    {
        var exe = game.Locations.ToAbsolutePath(game.Game.GetPrimaryFile(game));
        if (!exe.FileExists) return;
        try
        {
            using var probe = exe.Open(FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33 or 26)
        {
            throw new ExecutableInUseException(UiText.ApplyBusy, e);
        }
    }

    private static void CheckPath(AbsolutePath root, AbsolutePath file)
    {
        var relative = Path.GetRelativePath(root.GetFullPath(), file.GetFullPath());
        if (!file.InFolder(root) || Path.IsPathRooted(relative) || relative is "." or ".." ||
            relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException(UiMessage.Format(UiText.ApplyReadFailed, file.FileName));

        var path = root.GetFullPath();
        foreach (var component in relative.Split(Path.DirectorySeparatorChar))
        {
            path = Path.Combine(path, component);
            if (new FileInfo(path).LinkTarget != null || new DirectoryInfo(path).LinkTarget != null)
                throw new IOException(UiMessage.Format(UiText.ApplyReadFailed, file.FileName));
        }
    }

    // The peak includes all staged files, including generated settings. Never
    // credit a future deletion. The old files are renamed on their own volume.
    internal static void CheckSpace(IEnumerable<(string Volume, ulong Bytes)> writes, Func<string, long> available)
    {
        foreach (var group in writes.GroupBy(x => x.Volume, StringComparer.Ordinal))
        {
            // Leave room for directory entries and the operation record.
            ulong required = 1024 * 1024;
            foreach (var item in group)
                required = checked(required + ((item.Bytes + 4095) / 4096 + 1) * 4096);
            var free = available(group.Key);
            if (free < 0) throw new IOException(UiMessage.Format(UiText.ApplyReadFailed, group.Key));
            if ((ulong)free < required)
                throw new IOException(UiMessage.Format(UiText.ApplySpace, group.Key, Size.From(required), Size.FromLong(free)));
        }
    }

    internal static void CheckVolumes(IEnumerable<(AbsolutePath Target, ulong Length)> writes)
    {
        var drives = DriveInfo.GetDrives().OrderByDescending(d => d.Name.Length).ToArray();
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string Volume(AbsolutePath target)
        {
            var path = Path.GetFullPath(target.GetFullPath());
            var drive = drives.FirstOrDefault(d => path.StartsWith(Path.EndsInDirectorySeparator(d.Name)
                ? d.Name : d.Name + Path.DirectorySeparatorChar, comparison));
            return drive?.Name ?? throw new IOException(UiMessage.Format(UiText.ApplyReadFailed, target.FileName));
        }
        CheckSpace(writes.Select(item => (Volume(item.Target), item.Length)), name => new DriveInfo(name).AvailableFreeSpace);
    }

    private static async Task VerifyAsync(AbsolutePath file, Hash hash, ulong length)
    {
        if (hash == Hash.Zero)
        {
            if (!file.FileExists && !file.DirectoryExists()) return;
        }
        else if (file.FileExists)
        {
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
            if ((ulong)stream.Length == length && await Xx3Hasher.HashAsync(stream).ConfigureAwait(false) == hash) return;
        }
        throw new IOException(UiMessage.Format(UiText.ConfigChanged, file.FileName));
    }

    private (List<(Hash Hash, AbsolutePath Dest)> Extract, List<(AbsolutePath Dest, byte[] Data)> Configs)
        Plan(Dictionary<GamePath, SyncNode> tree, Dictionary<GamePath, byte[]> generated)
    {
        var extract = new List<(Hash Hash, AbsolutePath Dest)>();
        var configs = new List<(AbsolutePath Dest, byte[] Data)>();
        var targets = new HashSet<AbsolutePath>();
        foreach (var (path, node) in tree)
        {
            var replace = node.Actions.HasFlag(Actions.ExtractToDisk);
            if (!generated.TryGetValue(path, out var config) && !replace && !node.Actions.HasFlag(Actions.DeleteFromDisk))
                continue;

            var destination = _game.Locations.ToAbsolutePath(path);
            var root = _game.Locations[path.LocationId].Path;
            CheckPath(root, destination);
            if (!targets.Add(destination)) throw new IOException(UiMessage.Format(UiText.ConfigChanged, destination.FileName));
            var token = $".nma2-{Guid.NewGuid():N}";
            var staged = destination.Parent / (token + ".tmp");
            var previous = destination.Parent / (token + ".bak");
            var after = config != null ? Xx3Hasher.Hash(config) : replace ? node.Loadout.Hash : Hash.Zero;
            var length = config != null ? (ulong)config.Length : replace ? node.Loadout.Size.Value : 0;
            if (replace && after == Hash.Zero) throw new InvalidDataException("Missing extraction hash.");
            _changes.Add(new Change(root, destination, staged, previous, node.Disk, after, length));
            if (config != null) configs.Add((staged, config));
            else if (replace) extract.Add((after, staged));
        }

        return (extract, configs);
    }

    public async Task PublishAsync(Dictionary<GamePath, SyncNode> tree, Dictionary<GamePath, byte[]> generated,
        IFileStore store, string profile, string basis, Action<(int Current, int Max)>? progress)
    {
        var (extract, configs) = Plan(tree, generated);
        if (_changes.Count == 0) return;
        CheckGame(_game);
        CheckVolumes(_changes.Select(item => (item.Target, item.Length)));
        foreach (var file in _changes)
        {
            await VerifyAsync(file.Target, file.Before.Hash, file.Before.Size.Value).ConfigureAwait(false);
            CheckPath(file.Root, file.Staged);
            await VerifyAsync(file.Staged, Hash.Zero, 0).ConfigureAwait(false);
        }

        _profile = profile;
        _basis = basis;
        WriteJournal("Preparing");
        if (extract.Count > 0) await store.ExtractFiles(extract, CancellationToken.None, progress).ConfigureAwait(false);
        foreach (var (path, data) in configs)
        {
            path.Parent.CreateDirectory();
            await path.WriteAllBytesAsync(data).ConfigureAwait(false);
        }
        foreach (var file in _changes)
        {
            CheckPath(file.Root, file.Staged);
            CheckPath(file.Root, file.Target);
            if (file.After != Hash.Zero) await VerifyAsync(file.Staged, file.After, file.Length).ConfigureAwait(false);
            await VerifyAsync(file.Target, file.Before.Hash, file.Before.Size.Value).ConfigureAwait(false);
        }

        await PublishStagedAsync().ConfigureAwait(false);
    }

    private async Task PublishStagedAsync()
    {
        CheckGame(_game);
        WriteJournal("Publishing");
        foreach (var file in _changes)
        {
            // Re-check the current target after potentially long archive reads.
            CheckPath(file.Root, file.Target);
            CheckPath(file.Root, file.Previous);
            CheckPath(file.Root, file.Staged);
            await VerifyAsync(file.Previous, Hash.Zero, 0).ConfigureAwait(false);
            await VerifyAsync(file.Target, file.Before.Hash, file.Before.Size.Value).ConfigureAwait(false);
            _publishing = true;
            var destination = file.Target.GetFullPath();
            if (file.After == Hash.Zero)
                File.Move(destination, file.Previous.GetFullPath());
            else if (file.Before.Hash == Hash.Zero)
                File.Move(file.Staged.GetFullPath(), destination);
            else
                File.Replace(file.Staged.GetFullPath(), destination, file.Previous.GetFullPath());

            // If a write raced the rename, retain the actual previous bytes and
            // the journal instead of committing an incorrect disk snapshot.
            if (file.Before.Hash != Hash.Zero)
                await VerifyAsync(file.Previous, file.Before.Hash, file.Before.Size.Value).ConfigureAwait(false);
            await VerifyAsync(file.Target, file.After, file.Length).ConfigureAwait(false);
        }
    }

    private sealed record RecordedFile(string Root, string Target, string Staged, string Previous,
        ulong OldHash, ulong NewHash, ulong OldSize, ulong NewSize);

    private sealed record Journal(int Format, Guid Operation, string Phase, string Profile, string Basis,
        DateTimeOffset Started, string Installation, ulong Scan, RecordedFile[] Files, string Checksum = "");

    private Journal? _record;
    private string _installation = "";
    private ulong _scan;
    private string JournalFolder => Path.GetDirectoryName(_journal)!;
    private string SealPath => _journal + ".sha256";

    internal void Bind(GameInstallMetadata.ReadOnly installation)
    {
        _installation = Identify(installation);
        _scan = LastScan(installation);
    }

    private Journal CreateJournal(string phase) =>
        new(2, _operation, phase, _profile, _basis, _started, _installation, _scan,
            _changes.Select(f => new RecordedFile(f.Root.GetFullPath(), f.Target.GetFullPath(),
                f.Staged.GetFullPath(), f.Previous.GetFullPath(), f.Before.Hash.Value, f.After.Value,
                f.Before.Size.Value, f.Length)).ToArray());

    // Bind all paths, expected contents and the initial database state. The phase
    // alone is never evidence that a database transaction was or was not committed.
    private static byte[] Fingerprint(Journal plan) =>
        SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan with { Phase = "", Checksum = "" }));

    private static string RecordChecksum(Journal plan) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan with { Checksum = "" })));

    private static void WriteNew(string path, byte[] content)
    {
        using var stream = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(content);
        stream.Flush(flushToDisk: true);
    }

    private void WriteJournal(string phase)
    {
        var initial = !_journalCreated;
        var record = _record ?? CreateJournal(phase);
        var actual = record with { Phase = phase };
        actual = actual with { Checksum = RecordChecksum(actual) };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(actual);
        if (bytes.Length > MaxJournalSize) throw new IOException(UiText.RecoveryInvalid);
        if (initial)
        {
            Directory.CreateDirectory(JournalFolder);
            WriteNew(_journal, bytes);
            WriteNew(SealPath, Fingerprint(actual));
            _journalCreated = true;
        }
        else
        {
            var path = _journal + "." + _operation.ToString("N") + ".tmp";
            WriteNew(path, bytes);
            File.Move(path, _journal, overwrite: true);
        }
        _record = actual;
    }

    private void Retire()
    {
        // Remove the guard and the journal together. A crash after the rename
        // can only leave an inert, completed record, never a half-deleted plan.
        var done = JournalFolder + "." + _operation.ToString("N") + ".done";
        Directory.Move(JournalFolder, done);
        _journalCreated = false;
        try
        {
            File.Delete(Path.Combine(done, Path.GetFileName(_journal)));
            File.Delete(Path.Combine(done, Path.GetFileName(SealPath)));
            Directory.Delete(done);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogCleanup(_logger, e, Path.GetFileName(done));
        }
    }

    public async Task CommittedAsync()
    {
        if (!_journalCreated) return;
        WriteJournal("Committed");
        var clean = true;
        foreach (var file in _changes)
        {
            if (file.Before.Hash == Hash.Zero) continue;
            CheckPath(file.Root, file.Previous);
            await VerifyAsync(file.Previous, file.Before.Hash, file.Before.Size.Value).ConfigureAwait(false);
            clean &= TryDelete(file.Root, file.Previous);
        }
        if (!clean) return;
        Retire();
    }

    private bool TryDelete(AbsolutePath root, AbsolutePath file)
    {
        try
        {
            CheckPath(root, file);
            if (file.FileExists) file.Delete();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            LogCleanup(_logger, e, file.FileName.ToString());
            return false;
        }
    }

    public void Dispose()
    {
        try
        {
            if (!_publishing && _journalCreated)
            {
                var clean = true;
                foreach (var file in _changes) clean &= TryDelete(file.Root, file.Staged);
                if (clean) Retire();
            }
        }
        finally
        {
            _lease.Dispose();
        }
    }
}
