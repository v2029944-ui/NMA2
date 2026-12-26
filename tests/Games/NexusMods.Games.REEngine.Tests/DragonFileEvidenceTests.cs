using NexusMods.Abstractions.Games;
using NexusMods.Games.DragonsDogma2;
using NexusMods.Sdk.Localization;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class DragonFileEvidenceTests
{
    [Fact]
    public async Task FindingARequiredLibraryDoesNotReportAFoundGameWithoutTheExecutable()
    {
        var root = Directory.CreateTempSubdirectory("dd2-file-evidence-");
        try
        {
            const string marker = "steam_api64.dll";
            File.WriteAllText(Path.Join(root.FullName, marker), "marker");
            var preview = new DragonsDogma2Preview(DragonsDogma2Game.ReadOnlyPreview, () => []);
            await preview.CheckAsync(root.FullName, force: true).WaitAsync(TimeSpan.FromSeconds(30));

            var report = Assert.IsType<GameInspection>(preview.State.Result);
            Assert.Equal(UiText.InspectMissingFile, report.Status);
            Assert.Equal(UiText.InspectMissingFile, Assert.Single(report.Details, d => d.Name == "DD2.exe").Value);
            Assert.Equal(UiText.InspectFilePresent, Assert.Single(report.Details, d => d.Name == marker).Value);
            Assert.DoesNotContain(report.Details, d => d.Value == UiText.InspectDetected);
            Assert.Equal("marker", File.ReadAllText(Path.Join(root.FullName, marker)));
            Assert.Single(root.EnumerateFileSystemInfos());
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
