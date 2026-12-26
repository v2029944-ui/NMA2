using System.Globalization;

namespace NexusMods.Games.REEngine;

/// <summary>
/// Locate a single application using explicit Steam roots and their directly listed libraries.
/// No enumeration of installed titles, registry lookups, user data or Steam client calls.
/// </summary>
public static class ReSteamReader
{
    public static Task<ReSteamScan> ReadAsync(
        uint appId,
        IReadOnlyList<string> steamRoots,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(steamRoots);
        if (cancellationToken.IsCancellationRequested) return Task.FromCanceled<ReSteamScan>(cancellationToken);
        if (appId == 0) return Task.FromResult(new ReSteamScan([], [ReEvidenceStatus.Unspecified]));
        if (steamRoots.Count > ReSteamLibraries.MaxLibraries)
            return Task.FromResult(new ReSteamScan([], [ReEvidenceStatus.TooLarge]));

        var roots = steamRoots.ToArray();
        return Task.Run(() => new Scan(cancellationToken).FindAsync(appId, roots), cancellationToken);
    }

    private sealed class Scan(CancellationToken token)
    {
        private const int IndexBytes = 1024 * 1024;
        private const int ManifestBytes = 512 * 1024;
        private readonly HashSet<ReEvidenceStatus> _problems = [];
        private readonly Dictionary<RePhysicalObject, ReRootSelection> _libraries = [];
        private readonly Dictionary<RePhysicalObject, ReSteamCandidate> _games = [];

        internal async Task<ReSteamScan> FindAsync(uint appId, string[] roots)
        {
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var root in roots.Order(StringComparer.Ordinal))
            {
                if (known.Add(root)) AddLibrary(root);
            }

            // Secondary libraries are endpoints, never sources of further library lists.
            foreach (var primary in _libraries.Values.ToArray())
            {
                var paths = await ReadRecordAsync(primary, "libraryfolders.vdf", IndexBytes, ReSteamLibraries.Parse)
                    .ConfigureAwait(false);
                if (paths is null) continue;
                foreach (var path in paths)
                {
                    if (!known.Add(path)) continue;
                    if (known.Count > ReSteamLibraries.MaxLibraries) return new ReSteamScan([], [ReEvidenceStatus.TooLarge]);
                    AddLibrary(path);
                }
            }

            var name = "appmanifest_" + appId.ToString(CultureInfo.InvariantCulture) + ".acf";
            foreach (var folder in _libraries.Values)
            {
                var record = await ReadRecordAsync(folder, name, ManifestBytes, ReSteamManifest.Parse).ConfigureAwait(false);
                if (record is not null) AddCandidate(appId, folder, record);
            }

            token.ThrowIfCancellationRequested();
            if (_games.Count == 0 && _problems.Count == 0) _problems.Add(ReEvidenceStatus.Missing);
            return new ReSteamScan([.. _games.Values.OrderBy(g => g.Root, StringComparer.Ordinal)], [.. _problems.Order()]);
        }

        private void AddLibrary(string root)
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(root) || root.Length > 32_767 || !Path.IsPathFullyQualified(root) ||
                root.Any(c => c is '\uFFFD' or >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069'))
            {
                _problems.Add(ReEvidenceStatus.UnsafePath);
                return;
            }

            var directory = ReLocalReader.InspectDirectory(Path.Join(root, "steamapps"));
            if (directory.Selection is { } library) _libraries.TryAdd(library.Identity, library);
            else _problems.Add(directory.Status);
        }

        private async Task<T?> ReadRecordAsync<T>(
            ReRootSelection folder,
            string name,
            int limit,
            Func<ReadOnlyMemory<byte>, CancellationToken, T> parse)
            where T : class
        {
            var file = await ReLocalReader.ReadAsync(Path.Join(folder.Path, name), limit, folder, token).ConfigureAwait(false);
            if (file.Status != ReEvidenceStatus.Observed)
            {
                // A library can legitimately have neither a global index nor this application.
                if (file.Status != ReEvidenceStatus.Missing) _problems.Add(file.Status);
                return null;
            }
            if (file.Parent != folder)
            {
                _problems.Add(ReEvidenceStatus.Changed);
                return null;
            }

            try
            {
                return parse(file.Bytes, token);
            }
            catch (InvalidDataException)
            {
                _problems.Add(ReEvidenceStatus.Conflicting);
            }
            catch (FormatException)
            {
                _problems.Add(ReEvidenceStatus.Unreadable);
            }
            catch (OverflowException)
            {
                _problems.Add(ReEvidenceStatus.TooLarge);
            }
            return null;
        }

        private void AddCandidate(uint appId, ReRootSelection library, ReSteamManifest record)
        {
            token.ThrowIfCancellationRequested();
            if (record.AppId != appId)
            {
                _problems.Add(ReEvidenceStatus.Foreign);
                return;
            }
            if (!RePackagePath.IsValid(record.Folder) || record.Folder.Contains('/', StringComparison.Ordinal))
            {
                _problems.Add(ReEvidenceStatus.UnsafePath);
                return;
            }

            var game = ReLocalReader.InspectDirectory(Path.Join(library.Path, "common", record.Folder), library);
            if (game.Selection is not { } root)
            {
                _problems.Add(game.Status);
                return;
            }
            if (ReLocalReader.InspectDirectory(library.Path).Selection != library)
            {
                _problems.Add(ReEvidenceStatus.Changed);
                return;
            }

            var state = record.Installed ? ReEvidenceStatus.Observed : ReEvidenceStatus.Unverified;
            var candidate = new ReSteamCandidate(root.Path, record.AppId, record.BuildId, record.Depots, state)
            {
                RootIdentity = root.Identity,
            };
            if (_games.TryGetValue(root.Identity, out var prior) &&
                (prior.Status != state || prior.BuildId != record.BuildId || !prior.DepotManifests.SequenceEqual(record.Depots)))
            {
                _games[root.Identity] = prior with { Status = ReEvidenceStatus.Conflicting };
                _problems.Add(ReEvidenceStatus.Conflicting);
                return;
            }
            _games.TryAdd(root.Identity, candidate);
        }
    }
}
