using System.Text;
using CliWrap;
using NexusMods.Backend.RuntimeDependency;
using NexusMods.Sdk;

namespace NexusMods.Backend.OS;

internal partial class LinuxInterop
{
    public async ValueTask<NxmRegistration> GetNxmRegistrationAsync(CancellationToken cancellationToken)
    {
        var output = new StringBuilder();
        var command = XdgSettingsDependency.GetDefaultUrlSchemeHandlerCommand("nxm", PipeTarget.ToStringBuilder(output));
        await _processRunner.RunAsync(command, cancellationToken: cancellationToken).ConfigureAwait(false);
        var current = output.ToString().Trim();
        return new NxmRegistration(string.Equals(current, DesktopFile, StringComparison.Ordinal),
            CanUnregister: false, ValidDesktopId(current) ? current : null);
    }

    public async ValueTask UndoNxmRegistrationAsync(string? previousHandler, CancellationToken cancellationToken)
    {
        if (previousHandler is null || !ValidDesktopId(previousHandler) ||
            string.Equals(previousHandler, DesktopFile, StringComparison.Ordinal))
            throw new InvalidOperationException("No previous NXM handler to restore");

        var status = await GetNxmRegistrationAsync(cancellationToken).ConfigureAwait(false);
        if (!status.IsDefault) return;
        var restore = _xdgSettingsDependency.CreateSetDefaultUrlSchemeHandlerCommand("nxm", previousHandler);
        await _processRunner.RunAsync(restore, cancellationToken: cancellationToken).ConfigureAwait(false);
        status = await GetNxmRegistrationAsync(cancellationToken).ConfigureAwait(false);
        if (!string.Equals(status.DesktopFile, previousHandler, StringComparison.Ordinal))
            throw new InvalidOperationException("The desktop did not restore the previous NXM handler");
    }

    private static bool ValidDesktopId(string id) =>
        id is { Length: > 8 and <= 255 } && char.IsAsciiLetterOrDigit(id[0]) &&
        id.EndsWith(".desktop", StringComparison.Ordinal) &&
        id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
}
