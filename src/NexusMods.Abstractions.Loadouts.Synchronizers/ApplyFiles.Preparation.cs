using System.Security.Cryptography;
using System.Text.Json;
using NexusMods.Hashing.xxHash3;
using NexusMods.Paths;
using NexusMods.Sdk.Hashes;
using NexusMods.Sdk.Localization;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

internal sealed partial class ApplyFiles
{
    private static AbsolutePath Preserved(Candidate item) =>
        item.Staged.Parent / (item.Staged.FileName + ".incomplete");

    // A stopped extraction may have written only a prefix. This exception to checking
    // the full planned hash is allowed only before any change to the installation.
    private static async Task<string?> CheckPreparationAsync(Candidate item)
    {
        var f = item.File;
        var retained = Preserved(item);
        CheckPath(item.Root, item.Target);
        CheckPath(item.Root, item.Staged);
        CheckPath(item.Root, item.Previous);
        CheckPath(item.Root, retained);
        Require(!item.HasBackup && !item.Staged.DirectoryExists() && !retained.DirectoryExists());
        await VerifyAsync(item.Previous, Hash.Zero, 0).ConfigureAwait(false);
        await VerifyAsync(item.Target, Hash.From(f.OldHash), f.OldSize).ConfigureAwait(false);
        Require(item.HasStage == item.Staged.FileExists);
        if (!item.HasStage) return null;
        Require(f.NewHash != 0 && !retained.FileExists);
        using var input = item.Staged.Open(FileMode.Open, FileAccess.Read, FileShare.Read);
        var length = checked((ulong)input.Length);
        if (length < f.NewSize)
        {
            var digest = await SHA256.HashDataAsync(input).ConfigureAwait(false);
            Require((ulong)input.Length == length && (ulong)input.Position == length);
            return Convert.ToHexString(digest);
        }

        Require(length == f.NewSize && await Xx3Hasher.HashAsync(input).ConfigureAwait(false) == Hash.From(f.NewHash));
        return null;
    }

    private static ApplyRecoveryPlan Review(Journal plan, bool committed, List<Candidate> files)
    {
        var examples = string.Join(Environment.NewLine, files.Take(4).Select(x => x.Target.FileName.ToString()));
        var fingerprint = Convert.ToHexString(Fingerprint(plan));
        if (plan.Phase is "Preparing")
        {
            // Bind even a same-length edit of a fragment, or a completed or missing stage,
            // to a fresh approval. The order is the order of the sealed journal.
            var observed = files.Select(x => new { x.HasStage, x.Fragment });
            fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { plan.Checksum, observed })));
            var count = files.Count(x => x.Fragment != null);
            if (count > 0)
                examples = UiMessage.Format(UiText.RecoveryFragments, count) + Environment.NewLine + examples;
        }

        return new ApplyRecoveryPlan(plan.Operation, fingerprint, committed, files.Count,
            files.Count(x => x.Replace), examples);
    }

    private async Task ResolvePreparationAsync(List<Candidate> files)
    {
        foreach (var item in files)
        {
            Require(string.Equals(await CheckPreparationAsync(item).ConfigureAwait(false), item.Fragment, StringComparison.Ordinal));
            if (!item.HasStage) continue;
            CheckGame(_game);
            if (item.Fragment == null)
            {
                Require(TryDelete(item.Root, item.Staged));
                continue;
            }

            // A crash here leaves either the original stage or the preserved fragment.
            // A pre-existing destination must never be replaced.
            File.Move(item.Staged.GetFullPath(), Preserved(item).GetFullPath());
        }

        foreach (var item in files)
            await CheckPreparationAsync(item with { HasStage = false }).ConfigureAwait(false);
    }
}
