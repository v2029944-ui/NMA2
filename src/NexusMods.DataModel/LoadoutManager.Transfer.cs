using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Extensions;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Loadouts.Synchronizers.Conflicts;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Paths;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.DataModel;

internal partial class LoadoutManager : IPortableProfiles
{
    private const int LayoutVersion = 1;
    private const int MaximumLayoutBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions LayoutJson = new()
    {
        MaxDepth = 6,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    // Data from disk can only select permutations or flags on existing items. Paths,
    // database ids, file content and raw attributes never enter the transfer format.
    private sealed record LayoutFile(int Format, ulong Game, string Name, string Content, string[] Disabled,
        string[] Priorities, LayoutOrder[] Orders);

    private sealed record LayoutOrder(string Key, string[] Entries);

    private sealed class LayoutChanges
    {
        public readonly Dictionary<EntityId, bool> Disabled = [];
        public readonly Dictionary<EntityId, ConflictPriority> Priorities = [];
        public readonly Dictionary<EntityId, int> SortIndices = [];
        public int Count => Disabled.Count + Priorities.Count + SortIndices.Count;
    }

    private sealed class LayoutGuard(IDb preview) : ITxFunction
    {
        public bool Equals(ITxFunction? other) => ReferenceEquals(this, other);

        public void Apply(ITransaction tx, IDb basis)
        {
            if (basis.BasisTxId != preview.BasisTxId) throw new InvalidDataException();
        }
    }

    Task IPortableProfiles.ExportAsync(LoadoutId source, AbsolutePath destination, CancellationToken token)
    {
        var layout = new LocalLayout(_connection.Db, source, token, forExport: true);
        var data = JsonSerializer.SerializeToUtf8Bytes(layout.File, LayoutJson);
        if (data.Length > MaximumLayoutBytes) throw new InvalidDataException();
        return LocalFiles.ReplaceAsync(destination, data, token);
    }

    ProfileFilePreview IPortableProfiles.Preview(LoadoutId baseProfile, AbsolutePath file, CancellationToken token) =>
        ReadLayout(_connection.Db, baseProfile, file, token).Preview;

    async Task<LoadoutId> IPortableProfiles.ImportAsync(LoadoutId baseProfile, AbsolutePath file, ProfileFilePreview preview,
        string name, CancellationToken token)
    {
        var basis = _connection.Db;
        _serviceProvider.RequireWritable(Loadout.Load(basis, baseProfile));
        var (confirmed, changes) = ReadLayout(basis, baseProfile, file, token);
        if (confirmed != preview) throw new InvalidDataException();

        name = name.Trim();
        ValidateLayoutName(name);
        var installation = Loadout.Load(basis, baseProfile).InstallationId;
        if (Loadout.All(basis).Any(p => p.IsVisible() && p.InstallationId == installation &&
                                      p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("A profile with this name already exists.", nameof(name));

        using var tx = _connection.BeginTransaction();
        tx.Add(new LayoutGuard(basis));
        var id = StageCopy(tx, basis, baseProfile, token, name, asCheckpoint: false, changes);
        token.ThrowIfCancellationRequested();
        var result = await tx.Commit().ConfigureAwait(false);
        return Loadout.Load(result.Db, result[id]).LoadoutId;
    }

    private static (ProfileFilePreview Preview, LayoutChanges Changes) ReadLayout(IDb db, LoadoutId baseProfile,
        AbsolutePath file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var bytes = LocalFiles.ReadBounded(file, MaximumLayoutBytes);
        var input = JsonSerializer.Deserialize<LayoutFile>(bytes, LayoutJson);
        if (input is not { Format: LayoutVersion }) throw new InvalidDataException();
        ValidateLayoutName(input.Name);

        var layout = new LocalLayout(db, baseProfile, token);
        var changes = layout.Compare(input);
        var fingerprint = Digest(Convert.ToHexString(SHA256.HashData(bytes)),
            Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(layout.File, LayoutJson))),
            baseProfile.ToString(), layout.Revision);
        token.ThrowIfCancellationRequested();
        return (new ProfileFilePreview(input.Name, layout.Game, layout.Mods, input.Disabled.Length,
            input.Priorities.Length, input.Orders.Sum(x => x.Entries.Length), changes.Count, fingerprint), changes);
    }

    private static void ValidateLayoutName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 96 || name.Any(c =>
            char.IsControl(c) || c is '\u2028' or '\u2029' or >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069'))
            throw new InvalidDataException();
    }

    private static string Digest(params string[] fields) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(fields)));
}
