using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class EnvironmentProbeBindingTests
{
    [Fact]
    public async Task StoreIdentityIsRecheckedBeforeTheFirstAutomaticOrManualRead()
    {
        var folder = Directory.CreateTempSubdirectory("re-store-binding-");
        try
        {
            var original = folder.CreateSubdirectory("Original").FullName;
            var replacement = folder.CreateSubdirectory("Replacement").FullName;
            var definition = new ReInstallDefinition("sample", "1", 77, "game.exe", [], []);
            File.WriteAllBytes(Path.Combine(replacement, "game.exe"), "replacement"u8.ToArray());
            var reference = await ReEnvironmentProbe.InspectAsync(definition, new ReDiscoveryRequest([], original));
            Assert.NotNull(reference.Selected?.Selection);

            // A different object now occupies the path reported by the store. There is no earlier UI selection.
            var stale = new ReSteamCandidate(replacement, 77, 96, [42])
            {
                RootIdentity = reference.Selected.Selection.Identity,
            };
            var automatic = await ReEnvironmentProbe.InspectAsync(definition, new ReDiscoveryRequest([stale]));
            var manual = await ReEnvironmentProbe.InspectAsync(definition, new ReDiscoveryRequest([stale], replacement));
            foreach (var report in new[] { automatic, manual })
            {
                Assert.Equal(ReEvidenceStatus.Changed, report.SelectionStatus);
                Assert.Null(report.Selected);
                var untrusted = Assert.Single(report.Candidates);
                Assert.Equal(ReEvidenceStatus.Changed, untrusted.InstallationStatus);
                Assert.Null(untrusted.Executable.Sha256);
                Assert.False(untrusted.Decisions.Lua.IsCompatible);
            }

            var actual = Assert.Single(automatic.Candidates).Selection;
            Assert.NotNull(actual);
            Assert.NotEqual(stale.RootIdentity, actual.Identity);
            var fresh = stale with { RootIdentity = actual.Identity };
            var accepted = await ReEnvironmentProbe.InspectAsync(definition, new ReDiscoveryRequest([fresh]));
            Assert.Equal(ReEvidenceStatus.Observed, accepted.SelectionStatus);
            Assert.Equal(actual, accepted.Selected?.Selection);
            Assert.NotNull(accepted.Selected!.Executable.Sha256);

            foreach (var sources in new[] { new[] { stale, fresh }, new[] { fresh, stale } })
            {
                var duplicate = await ReEnvironmentProbe.InspectAsync(definition, new ReDiscoveryRequest([.. sources]));
                Assert.Equal(ReEvidenceStatus.Changed, duplicate.SelectionStatus);
                Assert.Null(duplicate.Selected);
                Assert.Null(Assert.Single(duplicate.Candidates).Executable.Sha256);
            }
        }
        finally
        {
            folder.Refresh();
            Assert.Equal(Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())), folder.Parent?.FullName);
            Assert.StartsWith("re-store-binding-", folder.Name);
            Assert.False(folder.Attributes.HasFlag(FileAttributes.ReparsePoint));
            folder.Delete(recursive: true);
        }
    }
}
