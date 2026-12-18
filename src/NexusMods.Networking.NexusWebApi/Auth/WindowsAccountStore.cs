using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NexusMods.Paths;
using NexusMods.Sdk.IO;

namespace NexusMods.Networking.NexusWebApi.Auth;

/// <summary>Only ciphertext goes to disk. No cleartext fallback, including in portable mode.</summary>
internal sealed class WindowsAccountStore(AbsolutePath directory) : IAccountStore
{
    internal WindowsAccountStore(string directory) : this(FileSystem.Shared.FromUnsanitizedFullPath(directory)) { }

    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("NMA2/Nexus/v1");
    private readonly AbsolutePath _path = directory.Combine("Nexus.dpapi");

    public AccountSecret? Read()
    {
        if (!_path.FileExists) return null;
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var encrypted = LocalFiles.ReadBounded(_path, 131072);
        var bytes = ProtectedData.Unprotect(encrypted, Purpose, DataProtectionScope.CurrentUser);
        try { return AccountStorage.Decode(bytes); }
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
            LocalFiles.Replace(_path, encrypted);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void Forget()
    {
        if (_path.FileExists) _path.Delete();
    }
}
