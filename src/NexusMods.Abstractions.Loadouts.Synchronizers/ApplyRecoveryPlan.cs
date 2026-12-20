using NexusMods.Sdk.Loadouts;
using NexusMods.Sdk.Localization;

namespace NexusMods.Abstractions.Loadouts.Synchronizers;

/// <summary>Confirmation for one immutable plan. The caller cannot supply file paths for recovery.</summary>
public sealed record ApplyRecoveryPlan(Guid Operation, string Fingerprint, bool Committed, int Files,
    int Replacements, string Examples)
{
    /// <summary>Inspect a stopped operation without changing the installation or its database.</summary>
    public static Task<ApplyRecoveryPlan?> InspectAsync(Loadout.ReadOnly profile) =>
        ApplyFiles.RecoverAsync(profile, null);

    /// <summary>Revalidate the initial review under the same installation lock before touching files.</summary>
    public async Task ResolveAsync(Loadout.ReadOnly profile)
    {
        if (await ApplyFiles.RecoverAsync(profile, this).ConfigureAwait(false) == null)
            throw new IOException(UiText.RecoveryInvalid);
    }
}
