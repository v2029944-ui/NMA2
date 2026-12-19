using System.Text.Json;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Library;

namespace NexusMods.Features.Updates;

public sealed record InstallSite(ulong Profile, string Name, ulong Group, ulong Parent)
{
    public static InstallSite From(ModUse use)
    {
        ArgumentNullException.ThrowIfNull(use);
        return new InstallSite(use.Profile.Value.Value, use.Name, use.Group.Value.Value, use.Parent!.Value.Value);
    }
}
