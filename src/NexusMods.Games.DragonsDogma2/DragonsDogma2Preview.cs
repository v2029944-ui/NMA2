using System.Collections.Immutable;
using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Win32;
using NexusMods.Abstractions.Games;
using NexusMods.Abstractions.Logging;
using NexusMods.Games.REEngine;
using NexusMods.Sdk.Localization;

namespace NexusMods.Games.DragonsDogma2;

/// <summary>Looks up this application only. No game management, profile or library services are required.</summary>
public sealed class DragonsDogma2Preview(GamePreview card, Func<IReadOnlyList<string>> steamRoots,
    ArchiveCheckDiagnostics? diagnostics = null)
    : GamePreviewSession(card)
{
    public override GameArchiveSource Archives { get; } = new DragonsDogma2Archives(diagnostics);

    private sealed record Scan(GameInspection Details, ReRootSelection? Choice, bool RequireSelection)
        : Observation(Details, Choice is null ? null : $"{Choice.Identity.VolumeId}/{Choice.Identity.FileId}");

    protected override async Task<Observation> InspectAsync(string? root, long generation, Observation? previous,
        CancellationToken cancellationToken)
    {
        var before = previous as Scan;
        var installation = DragonsDogma2Game.Installation;
        var steam = await FindSteamAsync(installation.SteamAppId, cancellationToken).ConfigureAwait(false);
        var requireSelection = before?.RequireSelection == true && root is null;
        var oldSelection = before?.RequireSelection == true && root is not null ? null : before?.Choice;
        var request = new ReDiscoveryRequest(steam.Candidates, root, oldSelection, generation);
        var discovery = await ReEnvironmentProbe.InspectAsync(installation, request, cancellationToken).ConfigureAwait(false);
        if (requireSelection)
            discovery = discovery with { SelectionStatus = ReEvidenceStatus.Changed, Selected = null };

        var selection = discovery.Selected?.Selection ?? oldSelection;
        var changed = discovery.SelectionStatus == ReEvidenceStatus.Changed ||
            oldSelection is not null && discovery.Selected is null;
        return new Scan(Describe(discovery, steam), selection, changed);
    }

    private async Task<ReSteamScan> FindSteamAsync(uint application, CancellationToken token)
    {
        try
        {
            return await ReSteamReader.ReadAsync(application, steamRoots(), token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return new ReSteamScan([], [ReEvidenceStatus.AccessDenied]);
        }
        catch (IOException)
        {
            return new ReSteamScan([], [ReEvidenceStatus.Unreadable]);
        }
    }

    internal static IReadOnlyList<string> GetSteamRoots()
    {
        if (OperatingSystem.IsWindows()) return WindowsSteamRoots();
        if (!OperatingSystem.IsLinux()) return [];
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home)) return [];
        return [Path.Combine(home, ".local", "share", "Steam"), Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", "data", "Steam")];
    }

    [SupportedOSPlatform("windows")]
    private static string[] WindowsSteamRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Read(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
        Read(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
        Read(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
        return [.. roots];

        void Read(RegistryKey hive, string key, string name)
        {
            using var entry = hive.OpenSubKey(key, writable: false);
            if (entry?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string directory &&
                !string.IsNullOrWhiteSpace(directory))
                roots.Add(directory.Replace('/', Path.DirectorySeparatorChar));
        }
    }

    private static GameInspection Describe(ReDiscoveryReport report, ReSteamScan steam)
    {
        var selected = report.Selected;
        var picks = report.Candidates.Where(c => c.Selection is not null).Select(c => c.Root).ToImmutableArray();
        var facts = ImmutableArray.CreateBuilder<InspectionFact>();
        var fingerprints = ImmutableArray.CreateBuilder<InspectionFact>();
        var reasons = ImmutableArray.CreateBuilder<InspectionFact>();
        var status = Summary(report, steam);
        var source = selected?.Steam;
        var version = selected?.Executable.Version ?? UiText.InspectNoVersion;
        facts.Add(new InspectionFact("Steam AppID", source?.AppId.ToString(CultureInfo.InvariantCulture) ?? UiText.InspectNoStore));
        facts.Add(new InspectionFact("BuildID", source?.BuildId?.ToString(CultureInfo.InvariantCulture) ?? UiText.InspectNoValue));
        if (source is { DepotManifests.IsDefaultOrEmpty: false })
            facts.Add(new InspectionFact(UiText.InspectDepots, string.Join(", ", source.DepotManifests.Select(id => id.ToString(CultureInfo.InvariantCulture)))));

        if (selected is not null)
        {
            foreach (var file in selected.RequiredFiles.Prepend(selected.Executable).Concat(selected.LayoutFiles).Concat(selected.Loaders))
            {
                var observed = file.Status == ReEvidenceStatus.Observed;
                var label = observed ? file.Version ?? (file == selected.Executable || selected.Loaders.Contains(file)
                    ? UiText.InspectNoVersion : selected.LayoutFiles.Contains(file) ? UiText.InspectLayout : UiText.InspectFilePresent) : Reason(file.Status);
                facts.Add(new InspectionFact(file.Path, label));
                if (file.Sha256 is { } digest) fingerprints.Add(new InspectionFact(file.Path, digest));
            }
        }

        foreach (var problem in steam.Problems)
        {
            if (problem == ReEvidenceStatus.Missing) continue;
            facts.Add(new InspectionFact("Steam", Reason(problem)));
        }

        var loader = selected?.Loaders.FirstOrDefault();
        var missing = loader?.Status == ReEvidenceStatus.Missing;
        facts.Add(new InspectionFact(UiText.InspectLoaderFile, missing ? UiText.InspectLoaderMissing :
            loader?.Status == ReEvidenceStatus.Observed ? UiText.InspectUnverified : Reason(loader?.Status)));
        facts.Add(new InspectionFact(UiText.InspectMode, UiText.InspectUnknownMode));
        facts.Add(new InspectionFact(UiText.InspectRules, DragonsDogma2Game.Installation.RulesVersion));
        facts.Add(new InspectionFact(UiText.InspectTestDate, UiText.InspectNoRecord));
        reasons.Add(new InspectionFact("Lua", Capability(selected?.Decisions.Lua, missing)));
        reasons.Add(new InspectionFact("PAK", Capability(selected?.Decisions.Pak, missing)));
        reasons.Add(new InspectionFact("Lua + PAK", Capability(selected?.Decisions.Mixed, missing)));
        return new GameInspection(report.ObservedAt, picks, selected?.Root, status, version, reasons.ToImmutable(),
            facts.ToImmutable(), fingerprints.ToImmutable())
        {
            IsVersionMissing = selected is not null && selected.Executable.Version is null,
        };
    }

    private static string Capability(ReCapabilityDecision? decision, bool missing) =>
        missing ? UiText.InspectLoaderMissing : Reason(decision?.Reason);

    private static string Summary(ReDiscoveryReport report, ReSteamScan steam)
    {
        if (report.Selected is not { } selected)
        {
            if (report.SelectionStatus == ReEvidenceStatus.Missing && !steam.Problems.IsDefaultOrEmpty)
            {
                var issue = steam.Problems.FirstOrDefault(p => p != ReEvidenceStatus.Missing);
                if (issue != ReEvidenceStatus.Unspecified) return Reason(issue);
            }

            return report.SelectionStatus == ReEvidenceStatus.Missing ? UiText.InspectMissing : Reason(report.SelectionStatus);
        }

        var error = selected.RequiredFiles.Prepend(selected.Executable).Concat(selected.LayoutFiles)
            .FirstOrDefault(f => f.Status != ReEvidenceStatus.Observed);
        if (error is not null) return Reason(error.Status);
        if (selected.Steam is null) return UiText.InspectNoStore;
        return selected.InstallationStatus == ReEvidenceStatus.NoRecord
            ? UiText.InspectDetected : Reason(selected.InstallationStatus);
    }

    private static string Reason(ReEvidenceStatus? reason) => reason switch
    {
        ReEvidenceStatus.Missing => UiText.InspectMissingFile,
        ReEvidenceStatus.Foreign => UiText.InspectForeign,
        ReEvidenceStatus.UnknownBuild => UiText.InspectUnknownBuild,
        ReEvidenceStatus.UnknownMode => UiText.InspectUnknownMode,
        ReEvidenceStatus.NoRecord => UiText.InspectNoRecord,
        ReEvidenceStatus.Revoked => UiText.InspectRevoked,
        ReEvidenceStatus.Conflicting => UiText.InspectConflict,
        ReEvidenceStatus.Ambiguous => UiText.InspectChoose,
        ReEvidenceStatus.Changed => UiText.InspectChanged,
        ReEvidenceStatus.Busy => UiText.InspectBusy,
        ReEvidenceStatus.AccessDenied => UiText.InspectDenied,
        ReEvidenceStatus.Unreadable => UiText.InspectUnreadable,
        ReEvidenceStatus.UnsafePath => UiText.InspectUnsafe,
        ReEvidenceStatus.TooLarge => UiText.InspectLimit,
        _ => UiText.InspectUnverified,
    };
}
