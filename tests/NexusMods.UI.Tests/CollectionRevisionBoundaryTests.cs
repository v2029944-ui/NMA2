using NexusMods.Abstractions.Collections.Json;
using NexusMods.Abstractions.NexusWebApi.Types;
using NexusMods.App.UI.Pages.CollectionDownload;
using NexusMods.Sdk.NexusModsApi;
using static NexusMods.App.UI.Pages.CollectionDownload.CollectionRevisionDiff;

namespace NexusMods.UI.Tests;

public sealed class CollectionRevisionBoundaryTests
{
    [Fact]
    public void AllVariantsAreClassifiedWhenTheirEntirePageAppearsOrDisappears()
    {
        var game = GameDomain.From("cyberpunk2077");
        Mod Variant(uint file) => new()
        {
            DomainName = game,
            Name = $"Variant {file}",
            Source = new ModSource { Type = ModSourceType.NexusMods, ModId = ModId.From(9), FileId = FileId.From(file) },
        };
        CollectionRoot Manifest(params Mod[] mods) => new()
        {
            Info = new CollectionInfo { DomainName = game, Name = "Test" },
            Mods = mods,
            ModRules = [],
        };

        var both = Manifest(Variant(7), Variant(8));
        var added = Compare(Manifest(), both, CancellationToken.None).Changes;
        var removed = Compare(both, Manifest(), CancellationToken.None).Changes;

        Assert.All(added, change => Assert.Equal(ChangeKind.Added, change.Kind));
        Assert.All(removed, change => Assert.Equal(ChangeKind.Removed, change.Kind));
        Assert.Equal(new uint[] { 7, 8 }, added.Select(change => change.Target!.Mod.Source.FileId.Value));
        Assert.Equal(new uint[] { 7, 8 }, removed.Select(change => change.Previous!.Mod.Source.FileId.Value));
    }

    [Fact]
    public void InvalidChoiceCannotSilentlyDiscardAPreviousRevision()
    {
        var source = new CollectionRevisionReview.Source(default, default);
        var single = new CollectionRevisionReview.Plan([], source);
        Assert.Null(single.Previous(-1));
        Assert.Throws<InvalidDataException>(() => single.Previous(0));
        var pair = new CollectionRevisionReview.Plan([source], source);
        Assert.Same(source, pair.Previous(0));
        Assert.Throws<InvalidDataException>(() => pair.Previous(-1));
        Assert.Throws<InvalidDataException>(() => pair.Previous(1));
    }
}
