using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using NexusMods.Networking.NexusWebApi.Auth;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.IO;
using NexusMods.Sdk.Jobs;
using NSubstitute;
using Xunit;

namespace NexusMods.Networking.NexusWebApi.Tests;

public class AccountStorageTests
{
    private static AbsolutePath DirectoryInMemory()
    {
        IFileSystem files = new InMemoryFileSystem();
        return files.FromUnsanitizedFullPath(Path.GetFullPath(Path.Combine(Path.GetTempPath(), "nma2-account-lab")));
    }

    [Fact]
    public void RegistrationCanBeChangedAndRemovedOnTheInjectedFileSystem()
    {
        var folder = DirectoryInMemory();
        using var http = new HttpClient();
        OAuth Open() => new(Substitute.For<IJobMonitor>(), NullLogger<OAuth>.Instance, http,
            new IDGenerator(), Substitute.For<IOSInterop>(), folder);
        var registration = Open();
        registration.Configure("fixture-one");
        Assert.Equal("fixture-one", Open().ClientId);
        registration.Configure("fixture-two");
        Assert.Equal("fixture-two", Open().ClientId);
        Assert.Throws<ArgumentException>(() => registration.Configure("invalid id"));
        Assert.Equal("fixture-two", Open().ClientId);
        registration.Configure(null);
        Assert.False(folder.Combine("OAuth.client").FileExists);
    }

    [Fact]
    public void PackageClientHonorsOverrideAndRejectsOversizedInput()
    {
        var folder = DirectoryInMemory();
        var path = folder.Combine(OAuth.RegistrationFile);
        LocalFiles.Replace(path, Encoding.UTF8.GetBytes("registered-test"));
        Assert.Equal("registered-test", OAuth.RegisteredClient(folder, null));
        Assert.Equal("user-choice", OAuth.RegisteredClient(folder, "user-choice"));
        LocalFiles.Replace(path, new byte[257]);
        Assert.Null(OAuth.RegisteredClient(folder, null));
    }

    [Fact]
    public void APersonalKeyIsNeverWrittenAsPlainText()
    {
        var directory = DirectoryInMemory();
        var store = new WindowsAccountStore(directory);
        const string fixture = "not-an-account-key";
        var account = new AccountSecret { Key = fixture };
        Assert.Null(store.Read());
        if (OperatingSystem.IsWindows())
        {
            store.Save(account);
            var bytes = LocalFiles.ReadBounded(directory.Combine("Nexus.dpapi"), 131072);
            Assert.DoesNotContain(fixture, Encoding.UTF8.GetString(bytes));
            Assert.Equal(fixture, new WindowsAccountStore(directory).Read()!.Key);
            store.Save(new AccountSecret { Key = "second-fixture" });
            Assert.Equal("second-fixture", store.Read()!.Key);
        }
        else
        {
            Assert.Throws<PlatformNotSupportedException>(() => store.Save(account));
            Assert.False(directory.Combine("Nexus.dpapi").FileExists);
        }
        store.Forget();
        Assert.Null(store.Read());
    }
}
