using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NexusMods.Paths;
using NexusMods.Sdk;

namespace NexusMods.Networking.NexusWebApi.Auth;

// Deliberately not a record: never synthesize a ToString containing a credential.
internal sealed class AccountSecret
{
    public string? Key { get; init; }
    public string? Access { get; init; }
    public string? Refresh { get; init; }
    public string? Client { get; init; }
    public DateTimeOffset Expires { get; init; }
}

internal interface IAccountStore
{
    AccountSecret? Read();
    void Save(AccountSecret account);
    void Forget();
}

/// <summary>Only ciphertext goes to disk. No cleartext fallback, including in portable mode.</summary>
internal sealed class WindowsAccountStore(string directory) : IAccountStore
{
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("NMA2/Nexus/v1");
    private readonly string _path = Path.Combine(directory, "Nexus.dpapi");

    internal static string DirectoryFor(IFileSystem fs) =>
        fs.GetKnownPath(NmaPaths.SelectBase(KnownPath.LocalApplicationDataDirectory)).Combine("NMA2/Account").ToString();

    public AccountSecret? Read()
    {
        if (!File.Exists(_path)) return null;
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (new FileInfo(_path).Length is < 1 or > 131072) throw new InvalidDataException();
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(_path), Purpose, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<AccountSecret>(bytes) ?? throw new InvalidDataException(); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Save(AccountSecret account)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(account);
        try
        {
            var encrypted = ProtectedData.Protect(bytes, Purpose, DataProtectionScope.CurrentUser);
            if (encrypted.Length > 131072) throw new InvalidDataException();
            Directory.CreateDirectory(directory);
            var staging = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
            try
            {
                using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(encrypted);
                    output.Flush(flushToDisk: true);
                }
                File.Move(staging, _path, overwrite: true);
            }
            finally { File.Delete(staging); }
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Forget()
    {
        if (Directory.Exists(directory)) File.Delete(_path);
    }
}
