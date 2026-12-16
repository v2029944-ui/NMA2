using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Library;
using NexusMods.Abstractions.Loadouts;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.Workbench;

public sealed record ProfileOption(LoadoutId Id, string Name, string Game, string Identifier, DateTimeOffset Created, bool IsCheckpoint)
{
    public string Label => $"[{Identifier}]  {Name}   ·   {Game}";
    public string Subtitle => $"{Game}    ·    {Created.ToLocalTime():dd.MM.yyyy  HH:mm}";
    public override string ToString() => Label;
}

/// <summary>Local operations never call the synchronizer to apply a profile to disk.</summary>
public sealed class ProfileActions(IServiceProvider services)
{
    private readonly IConnection _connection = services.GetRequiredService<IConnection>();
    private readonly ILoadoutManager _manager = services.GetRequiredService<ILoadoutManager>();

    public ProfileComparison Compare(LoadoutId point, LoadoutId profile, CancellationToken token) =>
        ProfileComparison.Read(_connection.Db, point, profile, token);

    public ProfileOption[] ReadProfiles()
    {
        var db = _connection.Db;
        return Loadout.All(db)
            .Where(l => l.IsVisible() || l.LoadoutKind == LoadoutKind.Checkpoint)
            .Select(l => new ProfileOption(l.LoadoutId, l.Name, l.Game.DisplayName, l.ShortName,
                l.GetCreatedAt(), l.LoadoutKind == LoadoutKind.Checkpoint))
            .OrderByDescending(l => l.Created)
            .ToArray();
    }

    private Loadout.ReadOnly RequireKind(LoadoutId id, LoadoutKind expected)
    {
        var item = Loadout.Load(_connection.Db, id);
        if (!item.IsValid() || item.LoadoutKind != expected)
            throw new InvalidOperationException("The selected profile has changed");
        return item;
    }

    public async Task<LoadoutId> SaveAsync(LoadoutId source, string name, CancellationToken token)
    {
        RequireKind(source, LoadoutKind.Default);
        return (await _manager.CopyLoadout(source, token, name, asCheckpoint: true)).LoadoutId;
    }

    public async Task<LoadoutId> RestoreAsync(LoadoutId checkpoint, string name, CancellationToken token)
    {
        RequireKind(checkpoint, LoadoutKind.Checkpoint);
        return (await _manager.CopyLoadout(checkpoint, token, name)).LoadoutId;
    }

    public async Task DeleteCheckpointAsync(LoadoutId id)
    {
        RequireKind(id, LoadoutKind.Checkpoint);
        await _manager.DeleteLoadout(id, deactivateIfActive: false);
    }

    /// <summary>
    /// Create a new draft only after verifying every input. If an installer is cancelled or fails,
    /// the clearly named draft and any imported library entries remain available for inspection.
    /// </summary>
    public async Task<LoadoutId> ImportAsync(LoadoutId source, string name, IReadOnlyList<string> files,
        ReviewReport report, IProgress<int> progress, CancellationToken token)
    {
        using var inputs = await ArchiveReview.LockVerifiedAsync(files, report, token);
        RequireKind(source, LoadoutKind.Default);
        var library = services.GetRequiredService<ILibraryService>();
        var fs = services.GetRequiredService<IFileSystem>();
        var copy = await _manager.CopyLoadout(source, token, $"{UiText.Draft} · {name}");
        for (var i = 0; i < files.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            progress.Report(i);
            var item = await library.AddLocalFile(fs.FromUnsanitizedFullPath(files[i]), copy.Game.GameId);
            token.ThrowIfCancellationRequested();
            var result = await _manager.InstallItem(item.AsLibraryFile().AsLibraryItem(), copy.LoadoutId);
            if (result.LoadoutItemGroup is null) throw new InvalidOperationException("No installed group");
        }
        token.ThrowIfCancellationRequested();
        using var tx = _connection.BeginTransaction();
        tx.Add(copy.Id, Loadout.Name, name);
        await tx.Commit();
        return copy.LoadoutId;
    }
}
