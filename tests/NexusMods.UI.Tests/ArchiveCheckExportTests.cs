using System.IO.Compression;
using System.Text;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Loadouts.Synchronizers;
using NexusMods.Abstractions.Logging;
using NexusMods.App.UI.Windows;
using NexusMods.CrossPlatform;
using NexusMods.Features.Updates;
using NexusMods.MnemonicDB.Abstractions;
using NexusMods.Paths;
using NexusMods.Sdk;
using NexusMods.Sdk.Games;
using NexusMods.Sdk.Settings;
using NSubstitute;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class ArchiveCheckExportTests
{
    private const string Profile = "PrivateProfile30";
    private const string PrivateData = "C:\\Users\\PrivatePerson30\\PrivateFolder30\\LocalMod30.zip\n" +
                                       "[modinfo]\nauthor=IniAuthor30\ndescription=IniDescription30\n" +
                                       "print('LuaMarker30')\nhttps://archive30.invalid/endpoint30?token=QuerySecret30\n" +
                                       "ExceptionMarker30";
    private static readonly string[] Markers =
    [
        Profile, "PrivatePerson30", "PrivateFolder30", "LocalMod30", "[modinfo]", "IniAuthor30", "IniDescription30",
        "print(", "LuaMarker30", "archive30.invalid", "endpoint30", "QuerySecret30", "ExceptionMarker30",
    ];

    [Fact]
    public async Task OnlyTheReviewedOperationSurvivesCopyAndExportWithNoUntrustedTextOrNetwork()
    {
        await using var fixture = Startup.AddTestServices(new ServiceCollection().AddLogging(),
            $"NMA2-ArchiveReport-{Guid.NewGuid():N}", inMemory: true, GameStore.ManuallyAdded).BuildServiceProvider();
        var manager = fixture.GetRequiredService<ILoadoutManager>();
        await manager.CreateLoadout(NmaFixture.Game(fixture), Profile);
        var profiles = new ProfileActions(fixture);
        var before = profiles.ReadProfiles();
        Assert.Single(before, profile => profile.Name == Profile);
        var connection = fixture.GetRequiredService<IConnection>();
        var databaseVersion = connection.Db.BasisTxId;
        var network = fixture.GetRequiredService<NexusAccountTests.FixtureHandler>();
        var previousRequests = network.Calls;

        using var capture = new ArchiveCheckTestLog();
        var operation = Guid.NewGuid();
        capture.Diagnostics.Record(operation, ArchiveCheckOutcome.NativeBlocked, 3, 3409, TimeSpan.FromMilliseconds(52));
        var line = $"ArchiveCheck RE_NATIVE_BLOCKED operation {operation:D} elapsedMs 52 entries 3 bytes 3409";
        var emitted = Assert.Single(capture.Lines);
        Assert.EndsWith(line, emitted);
        AssertPrivateDataAbsent(emitted);
        var failure = new IOException(PrivateData, new InvalidDataException(Profile));
        AssertPrivateDataAbsent(SupportDialog.FailureText(failure, "Review", "Unable to review the archive"));

        var (files, settings) = await CreatePrivateFilesAsync(emitted);
        await using var services = new ServiceCollection().AddSingleton(files).AddSingleton(settings)
            .AddSingleton(manager).AddSingleton(connection).AddSingleton(capture.Diagnostics).BuildServiceProvider();
        var actions = new SupportActions(services, failure, drivers: () => [new Version(3, 1)], warnings: capture.Warnings);
        var export = actions.Capture(attachments: true);
        var copy = actions.Capture(attachments: false);
        Assert.True(export.HasProfiles && export.HasDrivers && export.HasError && export.HasArchiveCheck);
        Assert.True(export.HasBuild && export.HasEvents);
        Assert.True(copy.HasArchiveCheck);
        Assert.False(copy.HasBuild);
        Assert.False(copy.HasEvents);

        foreach (var include in new[] { false, true })
        {
            var sections = new SupportSections { ArchiveCheck = include };
            var copied = copy.Summary(sections with { Events = false, Build = false });
            Assert.Equal(export.Summary(sections), copied);
            Assert.Contains("Exception IOException", copied);
            Assert.Contains("GPU driver 3.1", copied);
            Assert.Contains("  profiles ", copied);
            AssertContent(copied, include);
            AssertContent(export.Preview(sections), include);

            var parts = await ExportAsync(actions, export, sections);
            Assert.Equal(new[] { "BUILD-DATA.txt", "events.log", "summary.txt" }, parts.Keys.Order(StringComparer.Ordinal));
            Assert.Equal(copied, parts["summary.txt"]);
            Assert.Equal("00:03:05.002 [WARN] Networking", parts["events.log"].Trim());
            Assert.Equal("NMA2 0.5.5 win-x64", parts["BUILD-DATA.txt"].Trim());
            foreach (var (name, text) in parts)
                AssertContent(text, include && name == "summary.txt");
        }

        Assert.Single(capture.Lines);
        Assert.Equal(previousRequests, network.Calls);
        Assert.Equal(databaseVersion, connection.Db.BasisTxId);
        Assert.Equal(before, profiles.ReadProfiles());

        void AssertContent(string text, bool include)
        {
            AssertPrivateDataAbsent(text);
            Assert.DoesNotContain("00:07:08.123", text);
            Assert.DoesNotContain("RE_ARCHIVE_CHANGED", text);
            if (include)
                Assert.Contains(line, text);
            else
            {
                Assert.DoesNotContain(operation.ToString("D"), text);
                Assert.DoesNotContain("RE_NATIVE_BLOCKED", text);
                Assert.DoesNotContain("ArchiveCheck", text);
            }
        }
    }

    private static async Task<(IFileSystem, ISettingsManager)> CreatePrivateFilesAsync(string emitted)
    {
        IFileSystem fs = new InMemoryFileSystem();
        var binaryDirectory = fs.FromUnsanitizedFullPath(AppContext.BaseDirectory);
        var virtualHome = fs.EnumerateRootDirectories().Single().Combine("PrivateFolder30");
        fs = fs.CreateOverlayFileSystem(new Dictionary<AbsolutePath, AbsolutePath> { [binaryDirectory] = virtualHome }, []);
        var home = fs.FromUnsanitizedFullPath(AppContext.BaseDirectory);
        var logPath = binaryDirectory.Combine("logs/PrivatePerson30.log").GetFullPath();
        var log = fs.FromUnsanitizedFullPath(logPath);
        log.Parent.CreateDirectory();
        await log.WriteAllTextAsync($"{emitted}\n00:03:05.002 [WARN] (NexusMods.Networking) {PrivateData}\n" +
                                    $"00:03:06.003 [ERROR] ({ArchiveCheckDiagnostics.LoggerName}) RE_ARCHIVE_CHANGED {Profile}\n");
        await home.Combine("BUILD-DATA.txt").WriteAllTextAsync($"NMA2 0.5.5 win-x64\n{PrivateData}\n{Profile}\n");
        var settings = Substitute.For<ISettingsManager>();
        settings.Get<LoggingSettings>().Returns(new LoggingSettings
        {
            MainProcessLogFilePath = new ConfigurablePath(null, logPath),
        });
        return (fs, settings);
    }

    private static async Task<Dictionary<string, string>> ExportAsync(SupportActions actions, SupportReport report, SupportSections sections)
    {
        var storage = Substitute.For<IStorageProvider>();
        var file = Substitute.For<IStorageFile>();
        storage.SaveFilePickerAsync(Arg.Any<FilePickerSaveOptions>()).Returns(Task.FromResult<IStorageFile?>(file));
        using var destination = new MemoryStream();
        file.OpenWriteAsync().Returns(Task.FromResult<Stream>(destination));
        Assert.True(await actions.ExportAsync(storage, report, sections));

        using var input = new MemoryStream(destination.ToArray());
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        Assert.Empty(zip.Comment);
        var contents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            AssertPrivateDataAbsent(entry.FullName);
            Assert.Empty(entry.Comment);
            using var reader = new StreamReader(entry.Open(), new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
            contents.Add(entry.FullName, await reader.ReadToEndAsync());
        }
        return contents;
    }

    private static void AssertPrivateDataAbsent(string text)
    {
        foreach (var marker in Markers)
            Assert.DoesNotContain(marker, text, StringComparison.OrdinalIgnoreCase);
    }
}
