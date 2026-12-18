using System.Text.Json;
using NexusMods.Paths;
using NexusMods.Sdk;

namespace NexusMods.Networking.NexusWebApi.Auth;

internal static class AccountStorage
{
    internal static AbsolutePath DirectoryFor(IFileSystem fs) =>
        fs.GetKnownPath(NmaPaths.SelectBase(KnownPath.LocalApplicationDataDirectory)).Combine("NMA2/Account");

    internal static AccountSecret Decode(ReadOnlySpan<byte> utf8)
    {
        AccountSecret? account;
        try { account = JsonSerializer.Deserialize<AccountSecret>(utf8); }
        catch (JsonException)
        {
            // The JSON error may include fragments of a credential. Never let the
            // original exception escape into a log or a diagnostic report.
            account = null;
        }

        return account ?? throw new InvalidDataException("Invalid account in credential store");
    }
}
