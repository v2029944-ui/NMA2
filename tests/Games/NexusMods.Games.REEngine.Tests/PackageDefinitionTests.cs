using Xunit;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PackageDefinitionTests
{
    private static readonly ReGameDefinition First = new("Example.One", "first/scripts", "content");
    private static readonly ReGameDefinition Second = new("Example.Two", "second/hooks", null);

    [Fact]
    public async Task SharedEntriesUseOnlyTheSelectedDefinitionInEitherOrderAndConcurrently()
    {
        var script = new RePackageEntry(0, "Мост.LuA", ReEntryKind.File, 2, new string('a', 64));
        var container = new RePackageEntry(1, "Theme.pak", ReEntryKind.File, 42, new string('b', 64));
        var tree = new RePackageTree(new string('c', 64), [script, container], true);

        (string? Script, string? Container) Map(ReGameDefinition definition) =>
            (definition.Map(RePackageRole.Lua, tree.Entries[0].Name),
                definition.Map(RePackageRole.Pak, tree.Entries[1].Name));

        Assert.True(First.IsValid);
        Assert.True(Second.IsValid);
        Assert.NotEqual(First.Key, Second.Key);
        (string? Script, string? Container) first = ("first/scripts/Мост.LuA", "content/Theme.pak");
        (string? Script, string? Container) second = ("second/hooks/Мост.LuA", null);
        Assert.Equal(first, Map(First));
        Assert.Equal(second, Map(Second));
        Assert.Equal(second, Map(Second));
        Assert.Equal(first, Map(First));

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var results = new[] { Second, First, First, Second }.Select(async definition =>
        {
            await start.Task;
            return Map(definition);
        }).ToArray();
        start.SetResult();
        Assert.Equal(new[] { second, first, first, second }, await Task.WhenAll(results));
        Assert.True(tree.Complete);
        Assert.Equal(new string('c', 64), tree.Sha256);
        Assert.Equal("Мост.LuA", tree.Entries[0].Name);
        Assert.Equal("Theme.pak", tree.Entries[1].Name);
    }

    [Fact]
    public void MissingAndUnknownRulesNeverInferDestinations()
    {
        Assert.Null(Second.Map(RePackageRole.Pak, "Theme.pak"));
        Assert.Null(First.Map(RePackageRole.Metadata, "readme.txt"));
        Assert.Null(First.Map(RePackageRole.Unknown, "mod.lua"));
        Assert.Null(First.Map((RePackageRole)300, "mod.lua"));
        Assert.Null(First.Map(RePackageRole.Lua, "plugin.dll"));
        Assert.Null(First.Map(RePackageRole.Pak, "plugin.lua"));
        Assert.Equal("first/scripts/Part/dep.lua", First.Map(RePackageRole.Lua, "Part/dep.lua"));
    }

    [Fact]
    public void InvalidDefinitionsRejectAllDestinationsEvenAfterCopying()
    {
        ReGameDefinition[] invalid =
        [
            First with { Key = " " },
            First with { Key = "Example.One " },
            First with { Key = "Ex\0ample.One" },
            First with { LuaRoot = string.Empty },
            First with { LuaRoot = "/absolute" },
            First with { PakRoot = "drive:stream" },
            First with { PakRoot = "content/" },
            First with { PakRoot = "FIRST/scripts" },
            First with { PakRoot = "first" },
            First with { PakRoot = "First/Scripts/more" },
            First with { LuaRoot = "café", PakRoot = "cafe\u0301" },
        ];
        foreach (var definition in invalid)
        {
            Assert.False(definition.IsValid);
            Assert.Null(definition.Map(RePackageRole.Lua, "script.lua"));
            Assert.Null(definition.Map(RePackageRole.Pak, "skin.pak"));
        }

        Assert.True((First with { PakRoot = "First/Scripts2" }).IsValid);
        Assert.Equal("content/skin.pak", First.Map(RePackageRole.Pak, "skin.pak"));
    }

    [Fact]
    public void MappingRefusesInvalidComponentsWithoutRewritingTheInput()
    {
        string[] unsafeNames =
        [
            "", "/a.lua", @"C:\a.lua", @"..\a.lua", "../a.lua", "a//b.lua", "a/./b.lua", "a /b.lua",
            "a./b.lua", "a:stream.lua", "a|b.lua", "a\u0001b.lua", "a\u202Eb.lua", "a\ud800.lua",
            "CoN.lua", "COM1.lua", "LPT².txt/x.lua", "conout$.lua", "nul .lua",
        ];
        foreach (var name in unsafeNames)
            Assert.Null(First.Map(RePackageRole.Lua, name));

        Assert.Equal("first/scripts/com10.lua", First.Map(RePackageRole.Lua, "com10.lua"));
        Assert.Equal("first/scripts/🚀.lua", First.Map(RePackageRole.Lua, "🚀.lua"));
    }

    [Fact]
    public void MappingChecksTheFullDestinationAtTheLengthAndDepthLimits()
    {
        var definition = Second with { LuaRoot = "x" };
        var longestName = new string('a', 251) + ".lua";
        Assert.Equal("x/" + longestName, definition.Map(RePackageRole.Lua, longestName));
        Assert.Null(definition.Map(RePackageRole.Lua, "a" + longestName));
        var prefix = string.Concat(Enumerable.Repeat("p/", 30));
        Assert.Equal("x/" + prefix + "a.lua", definition.Map(RePackageRole.Lua, prefix + "a.lua"));
        Assert.Null(definition.Map(RePackageRole.Lua, "p/" + prefix + "a.lua"));
        var boundary = string.Concat(Enumerable.Repeat(new string('d', 255) + "/", 3)) + longestName[1..];
        Assert.Equal(1024, ("x/" + boundary).Length);
        Assert.Equal("x/" + boundary, definition.Map(RePackageRole.Lua, boundary));
        Assert.Null(definition.Map(RePackageRole.Lua, boundary.Insert(boundary.LastIndexOf('/') + 1, "z")));
    }

    [Fact]
    public void PartialSnapshotsPreserveDistinctEvidenceAndDoNotReadCovers()
    {
        var description = "name=Example"u8.ToArray();
        var entries = new List<RePackageEntry>
        {
            new(0, "modinfo.ini", ReEntryKind.File, description.Length, new string('b', 64))
            {
                DescriptionBytes = description,
                PackedSize = 10,
            },
            new(1, "modinfo.ini", ReEntryKind.File, 9, null)
            {
                Flags = ReEntryTraits.AmbiguousName | ReEntryTraits.Incomplete,
            },
            new(2, "icon.png", ReEntryKind.File, 55, new string('c', 64))
            {
                ReadCoverAsync = _ => throw new InvalidOperationException("The snapshot must not decode a cover."),
            },
            new(3, "assets/", ReEntryKind.Directory, 0, null),
        };
        var tree = new RePackageTree(null, entries, false);
        entries.Clear();

        Assert.False(tree.Complete);
        Assert.Null(tree.Sha256);
        Assert.Equal(4, tree.Entries.Count);
        var first = tree.Entries[0];
        var second = tree.Entries[1];
        Assert.Equal(0, first.Ordinal);
        Assert.Equal(1, second.Ordinal);
        Assert.Equal("modinfo.ini", first.Name);
        Assert.Equal(first.Name, second.Name);
        Assert.Equal(ReEntryKind.File, first.Kind);
        Assert.Equal(new string('b', 64), first.Sha256);
        Assert.Equal(10L, first.PackedSize);
        Assert.Equal((long)description.Length, first.Size);
        Assert.Equal(description, first.DescriptionBytes.GetValueOrDefault().ToArray());
        Assert.Equal(ReEntryTraits.AmbiguousName | ReEntryTraits.Incomplete, second.Flags);
        Assert.Null(second.Sha256);
        Assert.NotNull(tree.Entries[2].ReadCoverAsync);
        Assert.Equal(ReEntryKind.Directory, tree.Entries[3].Kind);
    }
}
