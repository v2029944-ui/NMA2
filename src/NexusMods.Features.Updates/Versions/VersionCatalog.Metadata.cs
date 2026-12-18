using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Library;

namespace NexusMods.App.UI.Workbench;

internal sealed partial class VersionCatalog
{
    private sealed record CachedDetails(ulong Hash, string FileName, ModDetails Info, bool Complete);
    private readonly ConcurrentDictionary<EntityId, CachedDetails> _cache = new();
    private ulong _lastSweep;
    private readonly SemaphoreSlim[] _reads = Enumerable.Range(0, 16).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private CachedDetails? Lookup(LibraryFile.ReadOnly file)
    {
        // A ReadOnly model would keep the entire database snapshot alive.
        return _cache.TryGetValue(file.Id, out var cached) && file.Hash.Value == cached.Hash &&
               string.Equals(file.FileName.ToString(), cached.FileName, StringComparison.Ordinal)
            ? cached : null;
    }

    internal bool TryGetDetails(LibraryFile.ReadOnly file, [NotNullWhen(true)] out ModDetails? details)
    {
        details = Lookup(file) is { Complete: true } cached ? cached.Info : null;
        return details != null;
    }

    // The grid can display the version in a filename before the background scan finishes.
    // An inferred name is never enough to authorize replacing or cleaning a package.
    internal ModDetails DisplayDetails(LibraryFile.ReadOnly file, out bool complete)
    {
        var cached = Lookup(file);
        if (cached == null)
        {
            var name = file.FileName.ToString();
            // Do not replace a completed scan that won the race with the UI.
            cached = _cache.AddOrUpdate(file.Id, static (_, entry) => entry,
                static (_, current, entry) => current.Hash == entry.Hash &&
                                              string.Equals(current.FileName, entry.FileName, StringComparison.Ordinal) ? current : entry,
                new CachedDetails(file.Hash.Value, name, ModDetails.FromName(name), Complete: false));
        }
        complete = cached.Complete;
        return cached.Info;
    }

    internal async Task<ModDetails> ReadDetailsAsync(LibraryFile.ReadOnly file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (TryGetDetails(file, out var info)) return info;

        // The version index, library and mods page can request the same archive concurrently.
        var gate = _reads[(int)(file.Id.Value % (ulong)_reads.Length)];
        await gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var initial = DisplayDetails(file, out var complete);
            if (complete) return initial;
            info = await ModDetails.ReadAsync(file, _store, initial, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // An unreadable manifest can become readable again when an NMA link is repaired.
            if (info.Family.Length != 0)
                _cache[file.Id] = new CachedDetails(file.Hash.Value, file.FileName.ToString(), info, Complete: true);
            return info;
        }
        finally { gate.Release(); }
    }

    private void DropDeletedDetails(IDb db)
    {
        // Also cover removals performed outside the version manager.
        var revision = db.BasisTxId.Value;
        if (Volatile.Read(ref _lastSweep) >= revision || _cache.Count < 512) return;
        foreach (var pair in _cache)
            if (!LibraryFile.Load(db, pair.Key).IsValid()) _cache.TryRemove(pair);
        Volatile.Write(ref _lastSweep, revision);
    }
}
