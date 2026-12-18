using System.Text;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Paths;
using NexusMods.Sdk.IO;
using Xunit;

namespace NexusMods.Networking.NexusWebApi.Tests;

// Invoked by Build-Nma2Linux in a fresh home with an isolated D-Bus session.
public sealed class LinuxKeyringProbe
{
    [Fact]
    public void NewInstancesRestoreReplaceAndForgetOnlyTheirOwnSyntheticAccount()
    {
        Assert.True(OperatingSystem.IsLinux());
        Assert.Equal("dbus-test-session", Environment.GetEnvironmentVariable("NMA2_KEYRING_LAB"));
        Assert.NotEmpty(Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS")!);
        var root = Directory.CreateTempSubdirectory("nma2-keyring-");
        var a = FileSystem.Shared.FromUnsanitizedFullPath(Directory.CreateDirectory(Path.Combine(root.FullName, "one")).FullName);
        var b = FileSystem.Shared.FromUnsanitizedFullPath(Directory.CreateDirectory(Path.Combine(root.FullName, "two")).FullName);
        var first = new SecretServiceAccountStore(a);
        var other = new SecretServiceAccountStore(b);
        Assert.True(first.CanPersist);
        Assert.Null(first.Read());
        Assert.Null(other.Read());
        first.Save(new AccountSecret { Key = "nma2-synthetic-fixture-1" });
        other.Save(new AccountSecret { Key = "nma2-synthetic-fixture-2" });
        var marker = LocalFiles.ReadBounded(a.Combine("Nexus.keyring"), 128);
        Assert.Equal(32, marker.Length);
        Assert.True(Guid.TryParseExact(Encoding.ASCII.GetString(marker), "N", out _));
        Assert.DoesNotContain("synthetic", Encoding.UTF8.GetString(marker));
        Assert.Equal("nma2-synthetic-fixture-1", new SecretServiceAccountStore(a).Read()!.Key);
        var expires = DateTimeOffset.UtcNow.AddHours(1);
        new SecretServiceAccountStore(a).Save(new AccountSecret
        {
            Access = "lab-access", Refresh = "lab-refresh", Client = "lab", Expires = expires,
        });
        var saved = new SecretServiceAccountStore(a).Read()!;
        Assert.Null(saved.Key);
        Assert.Equal("lab-access", saved.Access);
        Assert.Equal("lab-refresh", saved.Refresh);
        Assert.Equal("lab", saved.Client);
        Assert.Equal(expires, saved.Expires);
        Assert.Equal(marker, LocalFiles.ReadBounded(a.Combine("Nexus.keyring"), 128));
        first.Forget();
        Assert.Null(new SecretServiceAccountStore(a).Read());
        Assert.False(a.Combine("Nexus.keyring").FileExists);
        Assert.Equal("nma2-synthetic-fixture-2", new SecretServiceAccountStore(b).Read()!.Key);
        other.Forget();
        Assert.Null(other.Read());
    }
}
