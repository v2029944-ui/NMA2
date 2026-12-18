using System.Runtime.Versioning;
using Microsoft.Win32;
using NexusMods.Sdk;

namespace NexusMods.Backend.OS;

internal partial class WindowsInterop
{
    private const string CapabilitiesPath = @"SOFTWARE\NMA2\Capabilities";
    private const string ApplicationsPath = @"SOFTWARE\RegisteredApplications";
    private const string AssociationsPath = CapabilitiesPath + @"\UrlAssociations";
    private const string HandlerPath = @"SOFTWARE\Classes\NMA2.nxm";
    private const string UserChoicePath = @"SOFTWARE\Microsoft\Windows\Shell\Associations\UrlAssociations\nxm\UserChoice";

    public ValueTask<NxmRegistration> GetNxmRegistrationAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(IsWindows() ? ReadNxmRegistration() : default);
    }

    [SupportedOSPlatform("windows")]
    private NxmRegistration ReadNxmRegistration()
    {
        using var choice = Registry.CurrentUser.OpenSubKey(UserChoicePath);
        var id = choice?.GetValue("ProgId") as string ?? "nxm";
        var current = IsOurCommand(HandlerPath);
        var selected = id.Equals(CreateProgId("nxm"), StringComparison.OrdinalIgnoreCase)
            ? current
            : id.Equals("nxm", StringComparison.OrdinalIgnoreCase) && IsOurCommand(@"SOFTWARE\Classes\nxm");
        return new NxmRegistration(selected, CanUnregister: current && !selected);
    }

    [SupportedOSPlatform("windows")]
    private bool IsOurCommand(string path)
    {
        using var command = Registry.CurrentUser.OpenSubKey(path + @"\shell\open\command");
        var executable = GetRunningExecutablePath(out var rawPath);
        return executable.FileExists && string.Equals(command?.GetValue(null) as string,
            $"\"{rawPath}\" \"%1\"", StringComparison.OrdinalIgnoreCase);
    }

    public ValueTask UndoNxmRegistrationAsync(string? previousHandler, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsWindows() || !ReadNxmRegistration().CanUnregister) return ValueTask.CompletedTask;

        // Only remove our values for this executable. Windows must already be using a
        // different handler. Leave all unknown values, other protocols and UserChoice intact.
        const string commandPath = HandlerPath + @"\shell\open\command";
        RemoveNxmValues(commandPath, "", "WorkingDirectory");
        RemoveNxmValues(HandlerPath + @"\shell\open");
        RemoveNxmValues(HandlerPath + @"\shell");
        RemoveNxmValues(HandlerPath, "", "URL Protocol");
        if (ValueMatches(AssociationsPath, "nxm", CreateProgId("nxm")))
            RemoveNxmValues(AssociationsPath, "nxm");

        using var associations = Registry.CurrentUser.OpenSubKey(AssociationsPath);
        if (associations is null && ValueMatches(ApplicationsPath, "NMA2", CapabilitiesPath))
        {
            using var apps = Registry.CurrentUser.OpenSubKey(ApplicationsPath, writable: true);
            apps?.DeleteValue("NMA2", throwOnMissingValue: false);
            RemoveNxmValues(CapabilitiesPath, "ApplicationName", "ApplicationDescription");
        }
        return ValueTask.CompletedTask;
    }

    [SupportedOSPlatform("windows")]
    private static bool ValueMatches(string path, string name, string expected)
    {
        using var key = Registry.CurrentUser.OpenSubKey(path);
        return string.Equals(key?.GetValue(name) as string, expected, StringComparison.OrdinalIgnoreCase);
    }

    [SupportedOSPlatform("windows")]
    private static void RemoveNxmValues(string path, params string[] names)
    {
        using (var key = Registry.CurrentUser.OpenSubKey(path, writable: true))
        {
            if (key is null) return;
            foreach (var name in names) key.DeleteValue(name, throwOnMissingValue: false);
            if (key.ValueCount != 0 || key.SubKeyCount != 0) return;
        }
        Registry.CurrentUser.DeleteSubKey(path, throwOnMissingSubKey: false);
    }
}
