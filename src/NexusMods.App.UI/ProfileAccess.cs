using NexusMods.Abstractions.Games;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Sdk.Loadouts;

namespace NexusMods.App.UI;

internal static class ProfileAccess
{
    public static bool IsVisibleProfile(this Loadout.ReadOnly profile) =>
        profile.IsVisible() && profile.Db.CanEditProfile(profile.LoadoutId);

    // A profile can disappear or become read-only while a dialog or command is pending.
    // Only the UI boundary handles that case. Direct editing APIs still reject the operation.
    public static async Task RunAsync(IConnection connection, Func<IDb, bool> allowed, Func<Task> edit)
    {
        if (!allowed(connection.Db)) return;
        try
        {
            await edit().ConfigureAwait(true);
        }
        catch (InvalidOperationException) when (!allowed(connection.Db))
        {
            // The selection is no longer editable. Do not retry with the replacement profile.
        }
    }
}
