using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using NexusMods.Hashing.xxHash3;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.BuiltInEntities;
using NexusMods.Paths;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

internal sealed partial class ApplyFiles
{
    private const int MaxJournalSize = 64 * 1024 * 1024;
    private sealed record Candidate(AbsolutePath Root, AbsolutePath Target, AbsolutePath Staged, AbsolutePath Previous,
        RecordedFile File, bool Replace, bool HasBackup, bool HasStage, string? Fragment = null);

    private static ulong LastScan(GameInstallMetadata.ReadOnly metadata) =>
        GameInstallMetadata.LastScannedDiskStateTransactionId.TryGetValue(metadata, out var tx) ? tx.Value : 0;

    private static string Identify(GameInstallMetadata.ReadOnly metadata)
    {
        // Numeric entity IDs alone can be identical in unrelated libraries.
        var first = ulong.MaxValue;
        foreach (var datom in metadata.Db.Get(metadata.Id)) first = Math.Min(first, datom.T.Value);
        if (first == ulong.MaxValue) throw new IOException(UiText.RecoveryInvalid);
        var created = new Transaction.ReadOnly(metadata.Db, EntityId.From(first));
        var timestamp = Transaction.Timestamp.Get(created);
        return FormattableString.Invariant($"{metadata.Id}/{first}/{timestamp.UtcTicks}");
    }

    private static void Require(bool condition)
    {
        if (!condition) throw new IOException(UiText.RecoveryInvalid);
    }

    private byte[] ReadRecord(string path, int limit)
    {
        var folder = new DirectoryInfo(JournalFolder);
        Require(folder.Exists && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint));
        var info = new FileInfo(path);
        Require(info.Exists && !info.Attributes.HasFlag(FileAttributes.ReparsePoint));
        return LocalFiles.ReadBounded(_game.Locations[LocationId.Game].Path.FileSystem.FromUnsanitizedFullPath(path), limit);
    }

    private Journal ReadJournal()
    {
        var bytes = ReadRecord(_journal, MaxJournalSize);
        var record = JsonSerializer.Deserialize<Journal>(bytes);
        if (record is not { Format: 2, Files.Length: > 0, Phase: "Preparing" or "Publishing" or "Committed" } ||
            record.Operation == Guid.Empty || string.IsNullOrWhiteSpace(record.Installation) ||
            !RecordChecksum(record).Equals(record.Checksum, StringComparison.Ordinal) ||
            !Fingerprint(record).AsSpan().SequenceEqual(ReadRecord(SealPath, 32)))
            throw new IOException(UiText.RecoveryInvalid);
        return record;
    }

    private static bool IsCommitted(GameInstallMetadata.ReadOnly metadata, Journal plan)
    {
        Require(Identify(metadata).Equals(plan.Installation, StringComparison.Ordinal));
        var current = LastScan(metadata);
        if (current == plan.Scan)
        {
            Require(plan.Phase is not "Committed");
            return false;
        }
        Require(current > plan.Scan && plan.Phase is not "Preparing");
        var applied = GameInstallMetadata.LastSyncedLoadoutId.TryGetValue(metadata, out var id);
        if (plan.Profile is "reset") Require(!applied);
        else Require(applied && id.ToString().Equals(plan.Profile, StringComparison.Ordinal) &&
            GameInstallMetadata.LastSyncedLoadoutTransactionId.TryGetValue(metadata, out var tx) && tx.Value == current);
        return true;
    }

    internal static async Task<ApplyRecoveryPlan?> RecoverAsync(Loadout.ReadOnly profile, ApplyRecoveryPlan? approval)
    {
        var current = profile.Rebase();
        Require(current.IsValid());
        var game = current.InstallationInstance;
        if (!ALoadoutSynchronizer.HasInterruptedApply(game)) return null;
        using var lease = new ApplyFiles(game, NullLogger.Instance, recovering: true);
        try
        {
            var plan = lease.ReadJournal();
            var committed = IsCommitted(current.Installation, plan);
            var files = await lease.InspectAsync(plan, committed).ConfigureAwait(false);
            if (committed) lease.VerifyDatabase(current.Installation, files);
            var review = Review(plan, committed, files);
            if (approval == null) return review;

            Require(approval == review && IsCommitted(profile.Rebase().Installation, plan) == committed);
            CheckGame(game);
            Require(string.Equals(lease.ReadJournal().Checksum, plan.Checksum, StringComparison.Ordinal));
            if (plan.Phase is "Preparing") await lease.ResolvePreparationAsync(files).ConfigureAwait(false);
            else await lease.RestoreAsync(files, committed).ConfigureAwait(false);
            Require(string.Equals(lease.ReadJournal().Checksum, plan.Checksum, StringComparison.Ordinal));
            Require(IsCommitted(profile.Rebase().Installation, plan) == committed);
            lease.Retire();
            return review;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException or OverflowException)
        {
            throw new IOException(UiText.RecoveryInvalid, ex);
        }
    }

    private void VerifyDatabase(GameInstallMetadata.ReadOnly metadata, List<Candidate> files)
    {
        var index = DiskStateEntry.FindByGame(metadata.Db, metadata)
            .ToDictionary(e => _game.Locations.ToAbsolutePath(e.Path));
        foreach (var file in files)
        {
            var present = index.TryGetValue(file.Target, out var entry);
            Require(file.File.NewHash == 0 ? !present : present &&
                entry.Hash.Value == file.File.NewHash && entry.Size.Value == file.File.NewSize);
        }
    }

    private async Task<List<Candidate>> InspectAsync(Journal plan, bool committed)
    {
        var paths = new HashSet<AbsolutePath>();
        var roots = _game.Locations.Values.Select(x => x.Path).Distinct().ToArray();
        var files = new List<Candidate>();
        foreach (var file in plan.Files)
        {
            if (file == null) throw new IOException(UiText.RecoveryInvalid);
            Require(!string.IsNullOrWhiteSpace(file.Staged) && !string.IsNullOrWhiteSpace(file.Previous)
                && !string.IsNullOrWhiteSpace(file.Target) && !string.IsNullOrWhiteSpace(file.Root));
            var root = roots.FirstOrDefault(r => r.GetFullPath().Equals(file.Root, StringComparison.Ordinal));
            Require(root != default && root.DirectoryExists());
            var target = root.FileSystem.FromUnsanitizedFullPath(file.Target);
            var backup = root.FileSystem.FromUnsanitizedFullPath(file.Previous);
            var temp = root.FileSystem.FromUnsanitizedFullPath(file.Staged);
            var name = Path.GetFileNameWithoutExtension(file.Staged);
            Require(name.StartsWith(".nma2-", StringComparison.Ordinal) && Guid.TryParseExact(name.AsSpan(6), "N", out _));
            Require(temp == target.Parent / (name + ".tmp") && backup == target.Parent / (name + ".bak"));
            Require(paths.Add(target) && paths.Add(temp) && paths.Add(backup));
            var item = new Candidate(root, target, temp, backup, file, false, backup.FileExists, temp.FileExists);
            if (plan.Phase is "Preparing")
            {
                Require(!committed && paths.Add(Preserved(item)));
                files.Add(item with { Fragment = await CheckPreparationAsync(item).ConfigureAwait(false) });
            }
            else
            {
                var replace = await CheckCandidateAsync(item, committed).ConfigureAwait(false);
                files.Add(item with { Replace = replace });
            }
        }
        return files;
    }

    private static async Task<bool> CheckCandidateAsync(Candidate item, bool committed)
    {
        var f = item.File;
        CheckPath(item.Root, item.Target);
        CheckPath(item.Root, item.Previous);
        CheckPath(item.Root, item.Staged);
        Require(!item.HasBackup || f.OldHash != 0);
        Require(!item.HasStage || f.NewHash != 0);
        await VerifyAsync(item.Previous, Hash.From(item.HasBackup ? f.OldHash : 0), f.OldSize).ConfigureAwait(false);
        await VerifyAsync(item.Staged, Hash.From(item.HasStage ? f.NewHash : 0), f.NewSize).ConfigureAwait(false);
        // A replacement is atomic and retains the previous file. A newly created
        // file has no preimage, so only its exact verified contents may be moved.
        var replaced = f.OldHash == 0 ? item.Target.FileExists : item.HasBackup;
        var after = committed || replaced;
        await VerifyAsync(item.Target, Hash.From(after ? f.NewHash : f.OldHash),
            after ? f.NewSize : f.OldSize).ConfigureAwait(false);
        Require(!after || !item.HasStage);
        return !committed && replaced;
    }

    private async Task RestoreAsync(List<Candidate> files, bool committed)
    {
        foreach (var item in files)
        {
            Require(await CheckCandidateAsync(item, committed).ConfigureAwait(false) == item.Replace);
            if (!item.Replace) continue;
            CheckGame(_game);
            if (item.File.OldHash == 0)
                File.Move(item.Target.GetFullPath(), item.Staged.GetFullPath());
            else if (item.File.NewHash == 0)
                File.Move(item.Previous.GetFullPath(), item.Target.GetFullPath());
            else
                File.Replace(item.Previous.GetFullPath(), item.Target.GetFullPath(), item.Staged.GetFullPath());
        }

        foreach (var item in files)
        {
            // On interruption, a restored preimage plus a staged replacement is
            // the same verifiable state as before publication.
            var final = item with { HasBackup = item.Previous.FileExists, HasStage = item.Staged.FileExists };
            Require(!await CheckCandidateAsync(final, committed).ConfigureAwait(false));
            if (final.HasStage) Require(TryDelete(item.Root, item.Staged));
            if (final.HasBackup) Require(TryDelete(item.Root, item.Previous));
        }
    }
}
