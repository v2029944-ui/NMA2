using NexusMods.Sdk.Loadouts;

namespace NexusMods.Features.Updates;

internal sealed partial class VersionCatalog
{
    // A lookup by source ID alone cannot tell 1.0 -> 1.1 from 1.0 -> 1.2.
    private static bool SameRelease(ModRelease expected, ModRelease actual) =>
        expected.Id == actual.Id && string.Equals(expected.FileName, actual.FileName, StringComparison.Ordinal) &&
        expected.Bytes == actual.Bytes && string.Equals(expected.Info.Version, actual.Info.Version, StringComparison.Ordinal) &&
        string.Equals(expected.Info.Name, actual.Info.Name, StringComparison.Ordinal) && expected.PageId == actual.PageId &&
        expected.MetadataId == actual.MetadataId && expected.ManualMetadata == actual.ManualMetadata &&
        expected.Scope == actual.Scope && expected.TargetGame == actual.TargetGame &&
        expected.IsReadOnly == actual.IsReadOnly && expected.Pinned == actual.Pinned && expected.Collection == actual.Collection &&
        expected.Available == actual.Available && expected.Withdrawn == actual.Withdrawn &&
        expected.Uses.Count == actual.Uses.Count && expected.Uses.ToHashSet().SetEquals(actual.Uses);

    private static bool SameChoice(ModChoice expected, ModChoice actual)
    {
        if (!SameRelease(expected.File, actual.File) || !string.Equals(expected.NextVersion, actual.NextVersion, StringComparison.Ordinal)) return false;
        if (expected.Next is { } local)
            return actual.Next != null && SameRelease(local, actual.Next) &&
                   (!expected.Download.HasValue || expected.Download.Value.Id == actual.Next.MetadataId);

        return actual.Next == null && expected.Download is { } download &&
               actual.Download is { } remote && download.Id == remote.Id && download.Uid == remote.Uid &&
               download.Size == remote.Size && string.Equals(download.Name, remote.Name, StringComparison.Ordinal);
    }

    private static void RequireSameChoices(IReadOnlyList<ModChoice> plan, ModChoice[] refreshed)
    {
        if (plan.Count != refreshed.Length) throw new SelectionChangedException();
        var rows = refreshed.ToDictionary(x => x.File.Id);
        if (plan.Any(x => !rows.TryGetValue(x.File.Id, out var fresh) || !SameChoice(x, fresh)))
            throw new SelectionChangedException();
    }

    public async Task<int> CleanConfirmedAsync(IReadOnlyList<ModChoice> confirmed, LoadoutId? profile, CancellationToken token)
    {
        await _batch.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var requested = confirmed.Select(x => x.File.Id).ToHashSet();
            for (var attempt = 0; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                var snapshot = connection.Db;
                var fresh = await ReadAsync(snapshot, profile, token).ConfigureAwait(false);
                var current = fresh.Where(row => requested.Contains(row.File.Id) && row.CanClean).ToArray();
                RequireSameChoices(confirmed, current);
                try
                {
                    return await RemoveOldAsync(current, snapshot, token).ConfigureAwait(false);
                }
                catch (SelectionChangedException) when (attempt == 0 && snapshot.BasisTxId != connection.Db.BasisTxId)
                {
                    // One unrelated write need not interrupt cleanup. Recompute the entire
                    // selection against a new snapshot before submitting another transaction.
                }
            }
        }
        finally { _batch.Release(); }
    }
}
