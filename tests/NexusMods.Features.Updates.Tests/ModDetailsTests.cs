using System.Text;
using FluentAssertions;

namespace NexusMods.Features.Updates.Tests;

public class ModDetailsTests
{
    [Theory]
    [InlineData("TweakXL-4197-1-11-4-1751245300.zip", "TweakXL", "1.11.4")]
    [InlineData("Подсветка v1.3.2.7z", "Подсветка", "1.3.2")]
    [InlineData("Night 4K 2.13.4.zip", "Night 4K", "2.13.4")]
    [InlineData("City v1.0.1 RU.zip", "City RU", "1.0.1")]
    [InlineData("A character 2077.zip", "A character 2077", "")]
    [InlineData("Mистические огни.zip", "Mистические огни", "")]
    public void RecognizesArchiveNames(string input, string name, string version)
    {
        var data = ModDetails.FromName(input);
        data.Name.Should().Be(name);
        data.Version.Should().Be(version);
    }

    [Fact]
    public void DoesNotMistakeOtherLanguagesResolutionsPagesOrPreviewsForAnUpdate()
    {
        var current = ModDetails.FromName("Мод 4K v1.9.0 RU.zip");
        ModDetails.FromName("Мод 4K v1.11.0 RU.zip").NewerThan(current).Should().BeTrue();
        ModDetails.FromName("Мод 2K v2.0.0 RU.zip").NewerThan(current).Should().BeFalse();
        ModDetails.FromName("Мод 4K v1.11.0 EN.zip").NewerThan(current).Should().BeFalse();
        ModDetails.FromName("Мод 4K v1.11.0-beta RU.zip").NewerThan(current).Should().BeFalse();
        ModDetails.FromName("TweakXL-3145-1-11-4-1751320000.zip")
            .NewerThan(ModDetails.FromName("TweakXL-4197-1-11-3-1750300000.zip")).Should().BeFalse();
        ModDetails.FromPage("1", "Стекло", "Стекло 2K", "1.5.6")
            .NewerThan(ModDetails.FromPage("1", "Стекло", "Стекло 4K", "1.5.5")).Should().BeFalse();
    }

    [Fact]
    public void UsesManifestIdAndNotOnlyTheDisplayName()
    {
        var one = ModDetails.Manifest(Encoding.UTF8.GetBytes("""{"UniqueID":"Example.Lights","Name":"Фонари","Version":"1.0.0"}"""),
            "Mods/Example/manifest.json", "file.zip")!;
        var two = ModDetails.Manifest(Encoding.UTF8.GetBytes("""{"uniqueid":"example.Lights","Name":"Ночь","Version":"1.1.0"}"""),
            "Mod/manifest.json", "changed.zip")!;
        two.NewerThan(one).Should().BeTrue();
        var red = ModDetails.Manifest(Encoding.UTF8.GetBytes("""{"name":"Фонари","version":"2.0.0"}"""),
            "mods/Example/info.json", "file.zip")!;
        red.NewerThan(one).Should().BeFalse();
        red.Name.Should().Be("Фонари");
    }

    [Fact]
    public void BrowserDownloadsAreMatchedToTheOfferedFile()
    {
        const string archive = "TweakXL-4197-1-11-4-1751245300.zip";
        ModDetails.MatchesDownload(archive, 1100, 4197, "TweakXL", "1.11.4", 1100).Should().BeTrue();
        ModDetails.MatchesDownload(archive, 1100, 4197, "TweakXL", "1.11.3", 1100).Should().BeFalse();
        ModDetails.MatchesDownload(archive, 1100, 4197, "TweakXL 4K", "1.11.4", 1100).Should().BeFalse();
        ModDetails.MatchesDownload(archive, 1100, 1, "TweakXL", "1.11.4", 1100).Should().BeFalse();
        ModDetails.MatchesDownload(archive, 1000, 4197, "TweakXL", "1.11.4", 1100).Should().BeFalse();
    }
}
