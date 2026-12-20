using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using NexusMods.Abstractions.Collections;
using NexusMods.Abstractions.Collections.Json;
using NexusMods.Abstractions.NexusModsLibrary;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.App.UI.Pages.CollectionDownload;
using NexusMods.MnemonicDB.Abstractions;
using NexusModsLibrary = NexusMods.Networking.NexusWebApi.NexusModsLibrary;
using NexusMods.Sdk.Localization;
using NexusMods.Sdk.NexusModsApi;
using NexusMods.UI.Tests.Framework;
using static NexusMods.App.UI.Pages.CollectionDownload.CollectionRevisionDiff;

namespace NexusMods.UI.Tests;

[Collection("NMA2 batch database")]
public sealed class CollectionRevisionReviewTests(AvaloniaApp app)
{
    private static readonly GameDomain Game = GameDomain.From("cyberpunk2077");

    private static Mod Nexus(uint id, uint file, string name, bool optional = false, bool custom = false) => new()
    {
        DomainName = Game,
        Source = new ModSource { Type = ModSourceType.NexusMods, ModId = ModId.From(id), FileId = FileId.From(file) },
        Name = name,
        Version = "1.0",
        Optional = optional,
        Choices = custom ? new Choices { Type = ChoicesType.fomod } : null,
        Instructions = custom ? "local setup" : "",
    };

    private static CollectionRoot Manifest(Mod[] mods, params ModRule[] rules) => new()
    {
        Info = new CollectionInfo { Name = "Review", DomainName = Game },
        Mods = mods,
        ModRules = rules,
    };

    private static ModRule Rule(VortexModRuleType type) => new()
    {
        Type = type,
        Source = new VortexModReference { Tag = "A" },
        Other = new VortexModReference { Tag = "B" },
    };

    [Fact]
    public void DistinguishesRenamesFileIdsPositionsOptionsAndPolicyChanges()
    {
        var before = Manifest(
            [Nexus(1, 10, "A"), Nexus(2, 30, "B"), Nexus(3, 40, "C"), Nexus(4, 50, "D")],
            Rule(VortexModRuleType.Before), Rule(VortexModRuleType.Conflicts));
        var after = Manifest(
            [Nexus(1, 10, "new A"), Nexus(5, 60, "B"), Nexus(3, 40, "C"), Nexus(2, 31, "B", true, true)],
            Rule(VortexModRuleType.After), Rule(VortexModRuleType.Conflicts));
        var diff = Compare(before, after, CancellationToken.None);
        Assert.Equal(5, diff.Changes.Count);
        var changed = Assert.Single(diff.Changes, row => row.Kind == ChangeKind.Updated);
        Assert.Equal(2, changed.Previous!.Position);
        Assert.Equal(4, changed.Target!.Position);
        Assert.Contains(UiText.OptionalModsTab, changed.Details);
        Assert.Contains(UiText.ReviewUiManual, changed.Details);
        Assert.Contains(UiText.ReviewUiFomod, changed.Details);
        Assert.Contains(changed.Details, value => value.Contains(UiText.ReviewUiPosition, StringComparison.Ordinal));
        Assert.Equal("new A", Assert.Single(diff.Changes, row => row.Kind == ChangeKind.Renamed).Target!.Mod.Name);
        Assert.Equal("B", Assert.Single(diff.Changes, row => row.Kind == ChangeKind.Added).Target!.Mod.Name);
        Assert.Equal("D", Assert.Single(diff.Changes, row => row.Kind == ChangeKind.Removed).Previous!.Mod.Name);
        Assert.Equal("C", Assert.Single(diff.Changes, row => row.Kind == ChangeKind.Unchanged).Target!.Mod.Name);
        Assert.Equal(2, diff.Rules.Count);
        Assert.Contains(diff.Rules, text => text.Contains(UiText.ReviewUiBefore, StringComparison.Ordinal));
        Assert.Contains(diff.Rules, text => text.Contains(UiText.ReviewUiAfter, StringComparison.Ordinal));
        var lines = string.Join('\n', diff.Lines());
        Assert.Contains("#30", lines);
        Assert.Contains("#31", lines);
        Assert.Equal("A", before.Mods[0].Name);
    }

    [Fact]
    public void MissingExternalIdentityAndRepeatedVariantsAreNeverPairedByName()
    {
        var external = new Mod
        {
            DomainName = Game,
            Name = "X",
            Source = new ModSource { Type = ModSourceType.Direct, Url = new Uri("https://example.invalid/a?key=private") },
        };
        var before = Manifest([external, Nexus(1, 10, "Same"), Nexus(1, 11, "Same")]);
        var after = Manifest([external, Nexus(1, 10, "Same"), Nexus(1, 12, "Same")]);
        var diff = Compare(before, after, CancellationToken.None);
        Assert.Equal(4, diff.Changes.Count(entry => entry.Kind == ChangeKind.Uncertain));
        Assert.Equal(10u, Assert.Single(diff.Changes, entry => entry.Kind == ChangeKind.Unchanged).Target!.Mod.Source.FileId.Value);
        var text = string.Join('\n', diff.Lines());
        Assert.Contains(UiText.ReviewUiUncertain, text);
        Assert.DoesNotContain("private", text);
        Assert.DoesNotContain("example.invalid", text);
        Assert.Throws<OperationCanceledException>(() => Compare(before, after, new CancellationToken(true)));
        var other = new CollectionRoot { Info = new CollectionInfo { Name = "Other", DomainName = GameDomain.From("skyrimse") } };
        Assert.Throws<InvalidDataException>(() => Compare(before, other, CancellationToken.None));
    }

    [Fact]
    public async Task SavedManifestCanBeInspectedOfflineButNotReusedAfterReplacement()
    {
        using var fixture = new NmaFixture();
        await using var provider = CollectionRepeatTests.ServicesFor(fixture);
        var (file, revision) = await CollectionRepeatTests.Import(provider, fixture, omitLast: false);
        var database = provider.GetRequiredService<IConnection>();
        var review = new CollectionRevisionReview(database, provider.GetRequiredService<NexusModsLibrary>(), revision, file);
        var plan = review.Prepare(null, CancellationToken.None);
        Assert.Empty(plan.Choices);
        Assert.Contains(UiText.ReviewUiSaved, plan.Target.Label);
        var rows = await review.ReadAsync(plan, -1, CancellationToken.None);
        Assert.Contains(rows, value => value.Contains("part-01", StringComparison.Ordinal));
        Assert.Equal(rows, await review.ReadAsync(plan, -1, CancellationToken.None));
        Assert.Empty(NexusCollectionLoadoutGroup.All(database.Db));
        using var tx = database.BeginTransaction();
        tx.Add(file.Id, NexusModsCollectionLibraryFile.CollectionRevisionNumber, RevisionNumber.From(2));
        await tx.Commit();
        Assert.Throws<InvalidDataException>(() => review.Revalidate(plan, -1));
        Assert.Throws<InvalidDataException>(() => review.Prepare(null, CancellationToken.None));
        Assert.Empty(NexusCollectionLoadoutGroup.All(database.Db));
    }

    [Fact]
    public async Task RevisionWindowDoesNotAuthorizeOpeningUntilThePreviewIsReady()
    {
        await using var host = await app.GetMainWindow().WaitAsync(TimeSpan.FromSeconds(30));
        await WindowHost.OnUi(async () =>
        {
            var ready = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            var window = new CollectionReviewWindow("Collection", ["v1"], "v2", true, (_, token) => ready.Task.WaitAsync(token));
            var answer = window.ShowDialog<bool>(host.Window);
            try
            {
                await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                var open = Assert.Single(window.GetVisualDescendants().OfType<Button>(), b => Equals(b.Content, UiText.ReviewUiOpenTarget));
                Assert.False(open.IsEnabled);
                Assert.False(answer.IsCompleted);
                ready.SetResult(["A", "B"]);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                while (!open.IsEnabled) await Task.Delay(10, timeout.Token);
                Assert.Equal(2, Assert.Single(window.GetVisualDescendants().OfType<ListBox>()).ItemCount);
                Assert.False(answer.IsCompleted);
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(await answer.WaitAsync(timeout.Token));
            }
            finally
            {
                if (window.IsVisible) window.Close();
            }
        });
    }
}
