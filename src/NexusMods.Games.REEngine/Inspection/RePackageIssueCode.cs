namespace NexusMods.Games.REEngine;

/// <summary>Stable, untranslated causes. More than one may apply to the same item.</summary>
public static class RePackageIssueCode
{
    public const string RulesMissing = "RE_RULES_MISSING";
    public const string WrongGame = "RE_WRONG_GAME";
    public const string SelectionRequired = "RE_GAME_SELECTION_REQUIRED";
    public const string ArchiveIncomplete = "RE_ARCHIVE_INCOMPLETE";
    public const string ArchiveLimit = "RE_ARCHIVE_LIMIT";
    public const string Encrypted = "RE_ARCHIVE_ENCRYPTED";
    public const string Corrupt = "RE_ARCHIVE_CORRUPT";
    public const string Nested = "RE_ARCHIVE_NESTED";
    public const string UnsafePath = "RE_PATH_UNSAFE";
    public const string Duplicate = "RE_TARGET_DUPLICATE";
    public const string Ambiguous = "RE_LAYOUT_AMBIGUOUS";
    public const string NativeBlocked = "RE_NATIVE_BLOCKED";
    public const string Unknown = "RE_COMPONENT_UNKNOWN";
    public const string NoPayload = "RE_NO_PAYLOAD";
    public const string LuaLayout = "RE_LUA_LAYOUT_UNKNOWN";
    public const string LuaExecution = "RE_LUA_EXECUTION";
    public const string Protected = "RE_FILE_PROTECTED";
    public const string PakInvalid = "RE_PAK_INVALID";
    public const string PakContent = "RE_PAK_CONTENT_UNKNOWN";
    public const string Mixed = "RE_MIXED_UNVERIFIED";
    public const string InvalidDescription = "RE_METADATA_INVALID";
    public const string UnsupportedMetadata = "RE_METADATA_UNSUPPORTED";
    public const string InvalidCover = "RE_COVER_INVALID";
    public const string InvalidHomepage = "RE_HOMEPAGE_INVALID";
}
