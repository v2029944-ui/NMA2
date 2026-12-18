using System.IO.Compression;
using System.Text;
using NexusMods.Abstractions.Logging;
using NLog;

namespace NexusMods.UI.Tests;

public class SupportReportTests
{
    private const string FixtureKey = "FixtureValueForPrivacyTest0123456789NotAnActualKey";

    [Fact]
    public void FinalLayoutRemovesCredentialsFromMessagesAndExceptions()
    {
        var layout = LogPrivacy.LayoutFor("${message:withexception=true}");
        var entry = new LogEventInfo(LogLevel.Error, "NexusMods.App", "request " + FixtureKey +
            " nxm://example/mods/1/files/2?key=short-value&expires=123")
        {
            Exception = new IOException("Authorization: Bearer short-bearer\napi_key=short-key"),
        };
        var line = layout.Render(entry);
        Assert.Contains("request", line);
        Assert.Contains("IOException", line);
        Assert.DoesNotContain("short-", line);
        Assert.DoesNotContain(FixtureKey, line);
        Assert.DoesNotMatch("[A-Za-z0-9]{40,}", line);
    }

    [Fact]
    public void ExportOnlyReadsLogTailAndNeverCopiesProfileNamesOrPaths()
    {
        const string logEntry = "00:02:10.251 [ERROR] (NexusMods.App.UI) ";
        const string userPath = @"C:\Users\Personal\MyProfiles\River";
        var log = "00:02:05.123 [TRACE] (NexusMods.App) oldest\n" + new string(' ', SupportBundle.MaxLogBytes)
                  + "\n" + logEntry + userPath + " " + FixtureKey + "\n" + "private-profile\n";
        var build = $"NMA2 0.5.3 win-x64\nSource {new string('a', 40)}\n{new string('B', 64)}  games.json\n"
                    + userPath + "\n" + FixtureKey;
        using var logStream = new MemoryStream(Encoding.UTF8.GetBytes(log));
        using var manifest = new MemoryStream(Encoding.UTF8.GetBytes(build));
        using var stream = new MemoryStream();
        var summary = SupportBundle.Describe(new Version(0, 5, 3), [new Version(1, 2, 3)],
            [("Cyberpunk 2077", 3, 1)], new IOException(FixtureKey + " " + userPath));
        SupportBundle.Write(stream, summary, logStream, manifest);
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        Assert.Equal(["BUILD-DATA.txt", "events.log", "summary.txt"], zip.Entries.Select(x => x.Name).Order());
        var entries = zip.Entries.ToDictionary(x => x.Name, x =>
        {
            using var reader = new StreamReader(x.Open());
            return reader.ReadToEnd();
        });
        Assert.Contains("NMA2 0.5.3 win-x64", entries["BUILD-DATA.txt"]);
        Assert.Contains("games.json", entries["BUILD-DATA.txt"]);
        Assert.Equal("00:02:10.251 [ERROR] App", entries["events.log"].Trim());
        Assert.Contains("Cyberpunk 2077  profiles 3  checkpoints 1", entries["summary.txt"]);
        Assert.Contains("GPU driver 1.2.3", entries["summary.txt"]);
        Assert.Contains("IOException", entries["summary.txt"]);
        Assert.All(entries.Values, text =>
        {
            Assert.DoesNotContain(FixtureKey, text);
            Assert.DoesNotContain(userPath, text);
            Assert.DoesNotContain("private-profile", text);
            Assert.DoesNotMatch("[A-Za-z0-9]{40,}", text);
        });
    }

    [Fact]
    public void ReportStillWorksWithoutLogOrBuildManifest()
    {
        using var stream = new MemoryStream();
        SupportBundle.Write(stream, "NMA2", null, null);
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("summary.txt"));
        Assert.Equal(0, zip.GetEntry("events.log")!.Length);
    }
}
