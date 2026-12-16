using System.Text.Json;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Library;

namespace NexusMods.App.UI.Workbench;

// Document keys and payloads are scoped to the same database as their entity IDs.
// Never persist download URLs, account credentials or installer input paths here.
internal static class UpdateRecords
{
    internal const string History = "history/";
    internal const string Pending = "pending/";
    internal const string Reserved = "reserved/";
    internal const string Relations = "relation/";
    internal const string Settings = "file/";

    internal static string FileKey(LibraryItemId file) => Settings + file.Value.Value;
    internal static string ReserveKey(LibraryItemId file) => Reserved + file.Value.Value;

    private static UpdateDocument.ReadOnly Find(IDb db, string key) =>
        UpdateDocument.FindByKey(db, key).SingleOrDefault();

    internal static T? Read<T>(IDb db, string key) where T : class
    {
        var doc = Find(db, key);
        return doc.Id == default(EntityId) ? null : Decode<T>(doc);
    }

    private static T Decode<T>(UpdateDocument.ReadOnly doc) =>
        JsonSerializer.Deserialize<T>(doc.Payload) ?? throw new InvalidDataException("Invalid update record");

    internal static IEnumerable<T> All<T>(IDb db, string prefix) => UpdateDocument.All(db)
        .Where(doc => doc.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(Decode<T>);

    internal static void Save<T>(ITransaction tx, IDb db, string key, T value)
    {
        var existing = Find(db, key);
        var json = JsonSerializer.Serialize(value);
        if (existing.Id == default(EntityId))
            _ = new UpdateDocument.New(tx) { Key = key, Payload = json };
        else tx.Add(existing.Id, UpdateDocument.Payload, json);
    }

    internal static void Remove(ITransaction tx, IDb db, string key)
    {
        var doc = Find(db, key);
        if (doc.Id != default(EntityId)) tx.Delete(doc.Id, recursive: false);
    }

    internal static void RequireUnchanged(ITransaction tx, IDb db, params string[] prefixes)
        => tx.Add(new Guard(db, prefixes));

    private sealed class Guard(IDb original, string[] prefixes) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        private IEnumerable<(EntityId Id, string Key, string Payload)> Rows(IDb db) =>
            UpdateDocument.All(db).Where(d => prefixes.Any(p => d.Key.StartsWith(p, StringComparison.Ordinal)))
                .Select(d => (d.Id, d.Key, d.Payload)).OrderBy(d => d.Key, StringComparer.Ordinal);

        public void Apply(ITransaction tx, IDb basis)
        {
            if (original.BasisTxId != basis.BasisTxId && !Rows(original).SequenceEqual(Rows(basis)))
                throw new InvalidOperationException("Update selection changed during preparation");
        }
    }
}

internal sealed record FileRule(bool Pinned = false, ulong? Metadata = null);
internal sealed record StoredVersion(ulong File, ulong Before, DateTimeOffset Until, ulong? Metadata);
internal sealed record InstallSite(ulong Profile, string Name, ulong Group, ulong Parent)
{
    public static InstallSite From(ModUse use) => new(use.Profile.Value.Value, use.Name,
        use.Group.Value.Value, use.Parent!.Value.Value);
}

internal sealed record VersionChange(ulong From, ulong To, string Name, string FromVersion, string ToVersion,
    InstallSite[] Sites)
{
    public static VersionChange FromChoice(ModChoice c) => new(c.File.Key, c.Next!.Key, c.File.Info.Name,
        c.File.Info.Version, c.Next.Info.Version, c.Installations.Select(InstallSite.From).ToArray());
}

internal sealed record UpdateHistory(Guid Id, DateTimeOffset Time, ulong Before, VersionChange[] Changes,
    DateTimeOffset? RetainUntil, ModRelation[] MovedLinks, DateTimeOffset? Undone = null)
{
    public int Profiles => Changes.SelectMany(x => x.Sites).DistinctBy(x => x.Profile).Count();
    public string Key => UpdateRecords.History + Id;
}
