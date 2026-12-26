using NexusMods.Games.REEngine;
using NexusMods.Sdk.Localization;
using static NexusMods.Games.REEngine.RePackageIssueCode;

namespace NexusMods.Games.DragonsDogma2;

internal static class PackageText
{
    internal static string Read(RePackageReadStatus status) => status switch
    {
        RePackageReadStatus.Complete => UiText.PkgComplete,
        RePackageReadStatus.Missing => UiText.ExternalAbsent,
        RePackageReadStatus.UnsafePath => UiText.UnsafePath,
        RePackageReadStatus.AccessDenied => UiText.InspectDenied,
        RePackageReadStatus.Busy => UiText.InspectBusy,
        RePackageReadStatus.Unreadable => UiText.ReadFailed,
        RePackageReadStatus.Changed => UiText.PkgChanged,
        RePackageReadStatus.Unsupported => UiText.BadCompression,
        RePackageReadStatus.Empty => UiText.EmptyArchive,
        RePackageReadStatus.Link => UiText.UnsafeLink,
        RePackageReadStatus.AmbiguousName => UiText.PkgEncoding,
        RePackageReadStatus.RepeatedName => UiText.RepeatedName,
        RePackageReadStatus.Encrypted => UiText.PkgEncrypted,
        RePackageReadStatus.Corrupt => UiText.InvalidArchive,
        RePackageReadStatus.LimitExceeded => UiText.InspectLimit,
        RePackageReadStatus.WorkerUnavailable => UiText.PkgWorker,
        RePackageReadStatus.InvalidResponse => UiText.PkgProtocol,
        RePackageReadStatus.TimedOut => UiText.PkgTimeout,
        _ => UiText.PkgPartial,
    };

    internal static string Issue(string code) => code switch
    {
        RulesMissing or Unknown => UiText.PkgUnknown,
        WrongGame => UiText.InspectForeign,
        SelectionRequired => UiText.PkgSelectGame,
        ArchiveIncomplete => UiText.PkgPartial,
        ArchiveLimit => UiText.InspectLimit,
        Encrypted => UiText.PkgEncrypted,
        Corrupt => UiText.InvalidArchive,
        Nested => UiText.PkgNested,
        UnsafePath => UiText.UnsafePath,
        Duplicate => UiText.PkgDuplicate,
        Ambiguous => UiText.PkgAmbiguous,
        NativeBlocked => UiText.PkgNative,
        NoPayload => UiText.PkgNoFiles,
        LuaLayout => UiText.PkgLuaLayout,
        LuaExecution => UiText.PkgLua,
        Protected => UiText.PkgProtected,
        PakInvalid => UiText.PkgPak,
        PakContent => UiText.PkgInside,
        Mixed => UiText.PkgMixed,
        InvalidDescription => UiText.PkgText,
        UnsupportedMetadata => UiText.PkgOptions,
        InvalidCover => UiText.PkgCoverError,
        InvalidHomepage => UiText.PkgLink,
        _ => UiText.PkgProtocol,
    };

    internal static string Role(RePackageRole role) => role switch
    {
        RePackageRole.Lua => "Lua",
        RePackageRole.Pak => "PAK",
        RePackageRole.Metadata => UiText.PkgDescription,
        RePackageRole.Directory => UiText.PkgLayout,
        _ => UiText.PkgReview,
    };
}
