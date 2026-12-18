using NexusMods.Sdk.Localization;
using System.Runtime.Versioning;
using System.Diagnostics;
using NexusMods.Sdk;
using Microsoft.Win32;

namespace NexusMods.Backend.OS;

internal partial class WindowsInterop : INxmAssociation
{
    [SupportedOSPlatformGuard("windows")]
    private bool IsWindows() => _os.IsWindows;

    public ValueTask RegisterUriSchemeHandler(string scheme, bool setAsDefaultHandler = true, CancellationToken cancellationToken = default)
    {
        if (!IsWindows()) return ValueTask.CompletedTask;
        cancellationToken.ThrowIfCancellationRequested();
        // All callers, including the CLI, offer our own ProgID in Windows Settings.
        // Never overwrite another manager's nxm command or the user's default choice.
        RegisterApplication(scheme);
        using var settings = System.Diagnostics.Process.Start(new ProcessStartInfo
        {
            UseShellExecute = true,
            FileName = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)
                ? "ms-settings:defaultapps?registeredAppUser=NMA2" : "ms-settings:defaultapps",
        });
        return ValueTask.CompletedTask;
    }

    private static string CreateProgId(string uriScheme) => $"NMA2.{uriScheme}";

    [SupportedOSPlatform("windows")]
    private void RegisterApplication(string uriScheme)
    {
        // https://learn.microsoft.com/en-us/windows/win32/shell/default-programs

        using var key = Registry.CurrentUser.CreateSubKey(CapabilitiesPath);
        key.SetValue("ApplicationName", "NMA2");
        key.SetValue("ApplicationDescription", UiText.ApplicationDescription);

        using var urlAssociationsKey = key.CreateSubKey("UrlAssociations");
        urlAssociationsKey.SetValue(uriScheme, CreateProgId(uriScheme));

        using var registeredApplicationsKey = Registry.CurrentUser.CreateSubKey(ApplicationsPath);
        registeredApplicationsKey.SetValue("NMA2", CapabilitiesPath);

        CreateProgIdClass(CreateProgId(uriScheme), $"NMA2 {uriScheme.ToUpperInvariant()} Handler");
    }

    [SupportedOSPlatform("windows")]
    private void CreateProgIdClass(string progId, string name)
    {
        // https://learn.microsoft.com/en-us/previous-versions/windows/internet-explorer/ie-developer/platform-apis/aa767914(v=vs.85)

        using var key = Registry.CurrentUser.CreateSubKey(@$"SOFTWARE\Classes\{progId}");
        key.SetValue("", name);
        key.SetValue("URL Protocol", "");

        using var commandKey = key.CreateSubKey(@"shell\open\command");

        var executable = GetRunningExecutablePath(out _);
        commandKey.SetValue("", $"\"{executable.ToNativeSeparators(_fileSystem.OS)}\" \"%1\"");

        // NOTE(erri120): can't set the working directory for generic protocol handlers
        // due to possible issues with Vortex/MO2.
        commandKey.SetValue("WorkingDirectory", $"\"{executable.Parent.ToNativeSeparators(_fileSystem.OS)}\"");
    }
}
