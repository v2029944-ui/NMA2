using Microsoft.Extensions.DependencyInjection;
using NexusMods.Sdk;
using NexusMods.Sdk.Settings;

namespace NexusMods.App.UI.Settings;

internal sealed class NxmPreferences(IOSInterop os, INxmAssociation association, ISettingsManager settings)
{
    public static NxmPreferences? From(IServiceProvider services)
    {
        var platform = services.GetService<IOSInterop>();
        return platform is INxmAssociation registration && services.GetService<ISettingsManager>() is { } manager
            ? new NxmPreferences(platform, registration, manager)
            : null;
    }

    public bool OfferOnLaunch => !NmaPaths.IsPortable && !settings.Get<WelcomeSettings>().NxmPromptDismissed;

    public void Dismiss() => settings.Update<WelcomeSettings>(old => old with { NxmPromptDismissed = true });

    public async Task<NxmRegistration> ReadAsync(CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        return await association.GetNxmRegistrationAsync(deadline.Token).ConfigureAwait(false);
    }

    public bool CanUndo(NxmRegistration status) => status.CanUnregister ||
        (status.IsDefault && status.DesktopFile != null && settings.Get<WelcomeSettings>().PreviousNxmDesktop != null);

    public async Task ChangeAsync(bool undo, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var status = await association.GetNxmRegistrationAsync(deadline.Token).ConfigureAwait(false);
        var previous = settings.Get<WelcomeSettings>().PreviousNxmDesktop;
        if (undo)
        {
            if (!CanUndo(status)) throw new InvalidOperationException("NXM association changed");
            await association.UndoNxmRegistrationAsync(previous, deadline.Token).ConfigureAwait(false);
            settings.Update<WelcomeSettings>(old => old with { PreviousNxmDesktop = null });
            return;
        }

        // Preserve the user's choice before asking the Linux desktop to replace it.
        if (!status.IsDefault && OperatingSystem.IsLinux())
        {
            settings.Update<WelcomeSettings>(old => old with { PreviousNxmDesktop = status.DesktopFile });
            await settings.FlushAsync().ConfigureAwait(false);
        }

        Dismiss();
        await os.RegisterUriSchemeHandler("nxm", setAsDefaultHandler: OperatingSystem.IsLinux(),
            cancellationToken: deadline.Token).ConfigureAwait(false);
    }
}
