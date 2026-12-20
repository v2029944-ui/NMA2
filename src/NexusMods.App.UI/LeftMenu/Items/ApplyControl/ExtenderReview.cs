using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Dialog;
using NexusMods.App.UI.Dialog.Enums;
using NexusMods.App.UI.Windows;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.UI.Sdk.Dialog;
using NexusMods.UI.Sdk.Dialog.Enums;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Localization;

namespace NexusMods.App.UI.LeftMenu.Items;

/// <summary>Local, version-based diagnostics. No execution, download or trust decision.</summary>
internal sealed record ExtenderReview(ExtenderReview.Kind Extender, GameStore Store, Version? Runtime,
    Version? Installed, Version? Expected, ExtenderReview.Status Result)
{
    internal enum Kind { SKSE, F4SE, BG3SE }
    internal enum Status { Missing, Unknown, Compatible, Incompatible }

    internal const string TableDate = "2026-12-20";
    private static readonly GameId Skyrim = GameId.From("CreationEngine.SkyrimSE");
    private static readonly GameId Fallout = GameId.From("CreationEngine.Fallout4");
    private static readonly GameId BaldursGate = GameId.From("Larian.BaldursGate3");

    internal Uri Source => Extender switch
    {
        Kind.SKSE when Runtime is { Major: 1, Minor: 6, Build: 1170 } => new Uri("https://github.com/ianpatt/skse64/releases/tag/v2.2.6"),
        Kind.SKSE => new Uri("https://skse.silverlock.org/"),
        Kind.F4SE => new Uri("https://f4se.silverlock.org/"),
        _ => new Uri("https://github.com/Norbyte/bg3se/releases"),
    };

    internal static Kind? Identify(GameId game) => game == Skyrim ? Kind.SKSE :
        game == Fallout ? Kind.F4SE : game == BaldursGate ? Kind.BG3SE : null;

    // PE resources use 0,major,minor,patch in skse_version.rc and f4se_version.rc.
    internal static Version? ExtenderVersion(Version? raw) => raw is { Major: 0, Build: >= 0, Revision: >= 0 } &&
        (raw.Minor != 0 || raw.Build != 0 || raw.Revision != 0)
        ? new Version(raw.Minor, raw.Build, raw.Revision) : null;

    private static Version? VersionOf(AbsolutePath file, bool game)
    {
        if (!file.FileExists) return null;
        try
        {
            var info = file.FileInfo.GetFileVersionInfo();
            if (!game) return ExtenderVersion(info.FileVersion);
            // Some BG3 build numbers do not fit in the 16-bit numeric PE revision.
            if (Version.TryParse(info.ProductVersionString, out var text) && text is { Major: > 0, Build: >= 0 }) return text;
            return info.ProductVersion is { Major: > 0, Build: >= 0 } version ? version : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or BadImageFormatException
            or NotSupportedException or InvalidOperationException or InvalidDataException or ArgumentException or FormatException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    internal static ExtenderReview? Inspect(GameInstallation installation)
    {
        if (Identify(installation.Game.GameId) is not { } kind) return null;
        var root = installation.Locations[LocationId.Game].Path;
        var primary = kind switch
        {
            Kind.SKSE => root / "SkyrimSE.exe",
            Kind.F4SE => root / "Fallout4.exe",
            _ => root.Combine("bin/bg3_dx11.exe").FileExists ? root.Combine("bin/bg3_dx11.exe") : root.Combine("bin/bg3.exe"),
        };
        var loader = kind switch
        {
            Kind.SKSE => root / "skse64_loader.exe",
            Kind.F4SE => root / "f4se_loader.exe",
            _ => root.Combine("bin/DWrite.dll"),
        };
        var runtime = VersionOf(primary, game: true);
        var installed = kind == Kind.BG3SE ? null : VersionOf(loader, game: false);
        Version? component = null;
        if (installed != null && runtime != null)
        {
            var prefix = kind == Kind.SKSE ? "skse64" : "f4se";
            var name = FormattableString.Invariant($"{prefix}_{runtime.Major}_{runtime.Minor}_{runtime.Build}.dll");
            component = VersionOf(root / name, game: false);
            if (kind == Kind.F4SE && runtime is { Major: 1, Minor: 10, Build: 163 } &&
                !(root / "f4se_steam_loader.dll").FileExists) component = null;
        }
        return Evaluate(kind, installation.LocatorResult.Store, runtime, loader.FileExists, installed, component);
    }

    internal static ExtenderReview Evaluate(Kind kind, GameStore store, Version? runtime, bool present,
        Version? installed, Version? component)
    {
        ExtenderReview Report(Status status, Version? expected = null) =>
            new(kind, store, runtime, kind == Kind.BG3SE ? null : installed, expected, status);

        if (!present) return Report(Status.Missing);
        if (store == GameStore.XboxGamePass && kind is Kind.SKSE or Kind.F4SE ||
            store == GameStore.EGS && kind == Kind.SKSE) return Report(Status.Incompatible);
        if (runtime == null || store != GameStore.Steam && store != GameStore.GOG) return Report(Status.Unknown);
        if (kind == Kind.BG3SE)
        {
            // DWrite.dll is the updater, not a reliable source of the active extender version.
            return Report(runtime is { Major: 4, Minor: 1, Build: 1, Revision: > 65535 and < 4061076 }
                ? Status.Incompatible : Status.Unknown);
        }

        var expected = (kind, store == GameStore.Steam, runtime.Major, runtime.Minor, runtime.Build) switch
        {
            (Kind.SKSE, true, 1, 5, 97) => new Version(2, 0, 20),
            (Kind.SKSE, true, 1, 6, 1170) => new Version(2, 2, 6),
            (Kind.SKSE, true, 1, 7, 104) => new Version(2, 3, 1),
            (Kind.SKSE, false, 1, 6, 1179) => new Version(2, 2, 6),
            (Kind.F4SE, true, 1, 10, 163) => new Version(0, 6, 23),
            (Kind.F4SE, true, 1, 10, 984) => new Version(0, 7, 2),
            (Kind.F4SE, true, 1, 11, 240) => new Version(0, 7, 9),
            _ => null,
        };
        if (expected == null || installed == null) return Report(Status.Unknown, expected);
        if (expected != installed || (component != null && component != installed)) return Report(Status.Incompatible, expected);
        return Report(component == null ? Status.Unknown : Status.Compatible, expected);
    }

    internal static async Task<bool> ShowAsync(IServiceProvider services, GameInstallation installation, bool launching)
    {
        if (Identify(installation.Game.GameId) == null) return true;
        var review = await Task.Run(() => Inspect(installation)).ConfigureAwait(false);
        if (review == null || launching && review.Result != Status.Incompatible) return true;

        var proceed = await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var source = ButtonDefinitionId.From("extender-source");
            var buttons = new List<DialogButtonDefinition>
            {
                launching ? DialogStandardButtons.Cancel : DialogStandardButtons.Close,
                new(UiText.ViewPage, source, ButtonAction.Reject),
            };
            if (launching)
                buttons.Add(new DialogButtonDefinition(UiText.GameReviewLaunch, ButtonDefinitionId.Accept, ButtonAction.Accept));
            var dialog = DialogFactory.CreateStandardDialog(
                $"{review.Extender} · {UiText.GameReviewExtender}",
                new StandardDialogParameters { Text = review.Describe(installation.Game.DisplayName) },
                buttons.ToArray());
            var result = await services.GetRequiredService<IWindowManager>().ShowDialog(dialog, DialogWindowType.Modal)
                .ConfigureAwait(true);
            if (result.ButtonId == source) services.GetRequiredService<IOSInterop>().OpenUri(review.Source);
            return result.ButtonId == ButtonDefinitionId.Accept;
        }).ConfigureAwait(false);

        return proceed && review == await Task.Run(() => Inspect(installation)).ConfigureAwait(false);
    }

    internal string Describe(string game)
    {
        var advice = Result switch
        {
            Status.Missing => UiText.GameReviewMissing,
            Status.Compatible => UiText.GameReviewCompatible,
            Status.Incompatible => UiText.GameReviewMismatch,
            _ => UiText.GameReviewUnknown,
        };
        var details = $"{game} · {Store.Value} · {Runtime?.ToString() ?? "?"}\n{Extender} · {Installed?.ToString() ?? "?"}";
        if (Expected != null) details += $" · {UiText.GameReviewExpected} {Expected}";
        if (Extender == Kind.BG3SE && Result != Status.Missing) details += "\n" + UiText.GameReviewBg;
        return $"{details}\n\n{advice}\n\n{UiText.GameReviewData} · {TableDate}\n{Source}";
    }
}
