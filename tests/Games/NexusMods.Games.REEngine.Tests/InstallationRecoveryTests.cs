using System.IO.Compression;
using NexusMods.Abstractions.Games;
using NexusMods.Games.DragonsDogma2;
using NexusMods.Sdk.Localization;
using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class InstallationRecoveryTests : IDisposable
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private readonly DirectoryInfo _sandbox = Directory.CreateTempSubdirectory("dd2-choice-");

    public void Dispose() => _sandbox.Delete(recursive: true);

    private (string Library, string Root) Install(string name, string build)
    {
        var library = _sandbox.CreateSubdirectory(name).FullName;
        var steam = Path.Join(library, "steamapps");
        var root = Directory.CreateDirectory(Path.Join(steam, "common", "SyntheticGame")).FullName;
        File.WriteAllText(Path.Join(root, "DD2.exe"), name);
        File.WriteAllText(Path.Join(root, "steam_api64.dll"), "inert marker");
        File.WriteAllText(Path.Join(root, "re_chunk_000.pak"), "inert layout");
        File.WriteAllText(Path.Join(steam, "appmanifest_2054970.acf"), $$"""
            "AppState" { "appid" "2054970" "StateFlags" "4" "installdir" "SyntheticGame" "buildid" "{{build}}" }
            """);
        return (library, root);
    }

    [Fact]
    public async Task LosingTheChosenRootNeverTransfersItsIdentityToTheSurvivingLibrary()
    {
        var a = Install("A", "11");
        var b = Install("B", "22");
        var archive = Path.Join(_sandbox.FullName, "inert.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            using var stream = zip.CreateEntry("reframework/autorun/Map.lua").Open();
            stream.Write("-- inert sample"u8);
        }

        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        var session = new DragonsDogma2Preview(DragonsDogma2Game.ReadOnlyPreview, () =>
        {
            if (Interlocked.Increment(ref calls) == 3)
            {
                entered.SetResult();
                if (!release.Wait(Deadline)) throw new TimeoutException();
            }

            return [a.Library, b.Library];
        });

        async Task<GameInspection> Inspect(string? root = null)
        {
            var next = session.State.Generation + 1;
            await session.CheckAsync(root, force: true).WaitAsync(Deadline);
            Assert.Equal(next, session.State.Generation);
            Assert.False(session.State.Reading);
            Assert.Null(session.State.Message);
            return Assert.IsType<GameInspection>(session.State.Result);
        }

        static string Build(GameInspection report) =>
            Assert.Single(report.Details, fact => fact.Name == "BuildID").Value;

        var choice = await Inspect();
        Assert.Null(choice.Selected);
        Assert.Equal(UiText.InspectChoose, choice.Status);
        Assert.Contains(a.Root, choice.Candidates);
        Assert.Contains(b.Root, choice.Candidates);
        var selected = await Inspect(b.Root);
        Assert.Equal(b.Root, selected.Selected);
        Assert.Equal("22", Build(selected));
        var first = await session.Archives.ReadAsync(archive, session.State.Generation, CancellationToken.None)
            .WaitAsync(Deadline);
        Assert.True(first.Complete);

        var moved = Path.Join(_sandbox.FullName, "offline");
        var stale = session.CheckAsync(force: true);
        try
        {
            await entered.Task.WaitAsync(Deadline);
            Assert.True(session.State.Reading);
            Assert.Null(session.State.Result);
            Directory.Move(b.Root, moved);
            var lost = await Inspect();
            Assert.Equal(a.Root, Assert.Single(lost.Candidates));
            Assert.Null(lost.Selected);
            Assert.Equal(UiText.InspectNoValue, Build(lost));
            Assert.Empty(lost.Fingerprints);
            Assert.Empty(session.State.History);
            var current = session.State;
            release.Set();
            await stale.WaitAsync(Deadline);
            Assert.Same(current, session.State);
        }
        finally
        {
            release.Set();
            await stale.WaitAsync(Deadline);
        }

        Directory.Move(moved, b.Root);
        var restored = await Inspect();
        Assert.Equal(UiText.InspectChanged, restored.Status);
        Assert.Null(restored.Selected);
        Assert.Contains(b.Root, restored.Candidates);
        Assert.Equal(UiText.InspectNoValue, Build(restored));
        var confirmed = await Inspect(b.Root);
        Assert.Equal(b.Root, confirmed.Selected);
        Assert.Equal("22", Build(confirmed));
        Assert.Equal(selected.Fingerprints.ToArray(), confirmed.Fingerprints.ToArray());
        var second = await session.Archives.ReadAsync(archive, session.State.Generation, CancellationToken.None)
            .WaitAsync(Deadline);
        Assert.True(second.Complete);
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(first.Sha256, second.Sha256);
    }
}
