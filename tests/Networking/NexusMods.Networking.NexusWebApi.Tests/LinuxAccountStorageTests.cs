using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Paths;

namespace NexusMods.Networking.NexusWebApi.Tests;

public sealed class LinuxAccountStorageTests
{
    [Fact]
    public void SecretToolIsSelectedOnlyFromKnownSystemLocations()
    {
        var files = new InMemoryFileSystem(OSInformation.FakeUnix);
        void Add(string path)
        {
            var file = files.FromUnsanitizedFullPath(path);
            file.Parent.CreateDirectory();
            files.AddFile(file, "fixture");
        }

        Add("/home/user/bin/secret-tool");
        Add("/app/bin/secret-tool");
        Assert.Null(SecretServiceAccountStore.FindTool(files));
        Add("/.flatpak-info");
        Assert.Equal("/app/bin/secret-tool", SecretServiceAccountStore.FindTool(files));
        Add("/run/current-system/sw/bin/secret-tool");
        Assert.Equal("/run/current-system/sw/bin/secret-tool", SecretServiceAccountStore.FindTool(files));
        Add("/usr/bin/secret-tool");
        Assert.Equal("/usr/bin/secret-tool", SecretServiceAccountStore.FindTool(files));
    }
}
