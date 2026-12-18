using System.Text.Json;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.MnemonicDB.Abstractions.TxFunctions;
using NexusMods.Sdk.Library;

namespace NexusMods.App.UI.Workbench;

public sealed record VersionChange(ulong From, ulong To, string Name, string FromVersion, string ToVersion,
    IReadOnlyList<InstallSite> Sites)
{
    public static VersionChange FromChoice(ModChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        var next = choice.Next ?? throw new ArgumentException("Missing update target.", nameof(choice));
        return new VersionChange(choice.File.Key, next.Key, choice.File.Info.Name,
            choice.File.Info.Version, next.Info.Version, choice.Installations.Select(InstallSite.From).ToArray());
    }
}
