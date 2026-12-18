namespace NexusMods.Sdk;

/// <summary>Windows owns the default selection. On Linux the previous desktop file can be restored.</summary>
public readonly record struct NxmRegistration(bool IsDefault, bool CanUnregister, string? DesktopFile = null);
