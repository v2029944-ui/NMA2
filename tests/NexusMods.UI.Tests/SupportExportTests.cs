using System.IO.Compression;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.App.UI.Windows;
using NexusMods.CrossPlatform;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Settings;
using NSubstitute;

namespace NexusMods.UI.Tests;

public class SupportExportTests
{
    [Fact]
    public async Task CancellingTheSavePickerDoesNotReadAnythingFromTheProfile()
    {
        var services = Substitute.For<IServiceProvider>();
        var storage = Substitute.For<IStorageProvider>();
        storage.SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>()).Returns(Task.FromResult<IStorageFile?>(null));
        var actions = new SupportActions(services);

        Assert.False(await actions.ExportAsync(storage));
        services.DidNotReceive().GetService(Arg.Any<Type>());
    }

    [Fact]
    public async Task ExportWithoutDatabaseOverwritesTheDestinationWithASanitizedReport()
    {
        IFileSystem fs = new InMemoryFileSystem();
        // The test host may run from another drive than the in-memory root.
        var binaryDirectory = fs.FromUnsanitizedFullPath(AppContext.BaseDirectory);
        var virtualHome = fs.EnumerateRootDirectories().Single().Combine("support-export");
        fs = fs.CreateOverlayFileSystem(new Dictionary<AbsolutePath, AbsolutePath> { [binaryDirectory] = virtualHome }, []);
        var home = fs.FromUnsanitizedFullPath(AppContext.BaseDirectory);
        var logPath = binaryDirectory.Combine("logs/private.log").GetFullPath();
        var log = fs.FromUnsanitizedFullPath(logPath);
        log.Parent.CreateDirectory();
        await log.WriteAllTextAsync("00:02:10.251 [ERROR] (NexusMods.Networking) sample-private-value\n");
        await home.Combine("BUILD-DATA.txt").WriteAllTextAsync("NMA2 0.5.3 win-x64\nsample-private-value\n");
        var settings = Substitute.For<ISettingsManager>();
        settings.Get<LoggingSettings>().Returns(new LoggingSettings
        {
            MainProcessLogFilePath = new ConfigurablePath(null, logPath),
        });
        using var services = new ServiceCollection().AddSingleton(fs).AddSingleton(settings).BuildServiceProvider();
        var actions = new SupportActions(services, new IOException("sample-private-value"));
        var storage = Substitute.For<IStorageProvider>();
        var file = Substitute.For<IStorageFile>();
        storage.SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>()).Returns(Task.FromResult<IStorageFile?>(file));
        using var destination = new MemoryStream();
        destination.SetLength(65536);
        file.OpenWriteAsync().Returns(Task.FromResult<Stream>(destination));

        Assert.True(await actions.ExportAsync(storage));

        await storage.Received(1).SaveFilePickerAsync(Arg.Is<FilePickerSaveOptions>(
            opts => opts.SuggestedFileName != null &&
                    System.Text.RegularExpressions.Regex.IsMatch(opts.SuggestedFileName, @"^NMA2-\d{8}-\d{6}\.zip$")));
        Assert.False(destination.CanWrite);
        var bytes = destination.ToArray();
        Assert.True(bytes.Length < 65536);
        using var input = new MemoryStream(bytes);
        using var zip = new ZipArchive(input);
        Assert.Equal(3, zip.Entries.Count);
        var contents = new Dictionary<string, string>();
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            var text = await reader.ReadToEndAsync();
            Assert.DoesNotContain("sample-private-value", text);
            contents.Add(entry.FullName, text);
        }
        Assert.Contains("Exception IOException", contents["summary.txt"]);
        Assert.Contains("00:02:10.251 [ERROR] Networking", contents["events.log"]);
        Assert.Contains("NMA2 0.5.3 win-x64", contents["BUILD-DATA.txt"]);
    }
}
