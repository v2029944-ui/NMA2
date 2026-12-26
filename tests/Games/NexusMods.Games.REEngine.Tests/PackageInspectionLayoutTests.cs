using System.Globalization;
using Xunit;
using static NexusMods.Games.REEngine.RePackageIssueCode;
using static NexusMods.Games.REEngine.Tests.PackageInspectionData;

namespace NexusMods.Games.REEngine.Tests;

public sealed class PackageInspectionLayoutTests
{
    [Fact]
    public void OnlyOneCommonWrapperIsRemovedAndEveryEntryParticipates()
    {
        var plain = Inspect(Item(Main), Item("README.txt"));
        var wrapped = Inspect(Folder("Pilot/"), Folder("Pilot/framework/scripts"), Item(@"Pilot\framework\scripts\Pilot.lua"),
            Item("Pilot/README.txt"), Item("Pilot/LICENSE.txt"));
        Assert.False(plain.HasBlockingIssues);
        Assert.False(wrapped.HasBlockingIssues);
        Assert.Null(plain.Wrapper);
        Assert.Equal("Pilot", wrapped.Wrapper);
        Assert.Equal(Main, Assert.Single(wrapped.Items, i => i.Role == RePackageRole.Lua).Destination);
        Assert.Equal(2, wrapped.Items.Count(i => i.Role == RePackageRole.Directory));
        Assert.Equal(2, wrapped.Items.Count(i => i.Role == RePackageRole.Metadata));
        Assert.All(wrapped.Items.Where(i => i.Role != RePackageRole.Lua), i => Assert.Null(i.Destination));

        foreach (var plan in new[]
                 {
                     Inspect(Item("Pilot/" + Main), Item("README.txt")),
                     Inspect(Item("Pilot/" + Main), Folder("Other/")),
                     Inspect(Item("Pilot/" + Main), Item("Other/" + Main)),
                     Inspect(Item("A/B/" + Main)),
                     Inspect(Item("framework/" + Main)),
                     Inspect(Item("scripts/Pilot.lua")),
                     Inspect(Item("Pilot.lua")),
                 })
        {
            Assert.True(plan.HasBlockingIssues);
            Assert.Null(plan.Wrapper);
            Assert.All(plan.Items, i => Assert.Null(i.Destination));
        }
    }

    [Fact]
    public void NestedScriptsRequireAnExactDependencyRuleAndOneEntryPoint()
    {
        var main = Item(Main);
        var dependency = Item("framework/scripts/Pilot/lib.lua");
        var rules = Game with { LuaLayouts = [new ReLuaLayout("Pilot.lua", ["Pilot/lib.lua"])] };
        var confirmed = RePackageInspector.Inspect(rules, Tree(main, dependency), Local);
        Assert.False(confirmed.HasBlockingIssues);
        Assert.Contains(confirmed.Issues, i => i.Code == LuaExecution && i.Severity == RePackageSeverity.Warning);
        Assert.All(confirmed.Items, i => Assert.Equal(i.Entry.Name, i.Destination));
        Assert.Contains(Inspect(main, dependency).Issues, i => i.Code == LuaLayout);
        Assert.Contains(RePackageInspector.Inspect(rules, Tree(dependency), Local).Issues, i => i.Code == LuaLayout);
        var extra = RePackageInspector.Inspect(rules, Tree(main, dependency, Item("framework/scripts/Pilot/other.lua")), Local);
        Assert.True(extra.HasBlockingIssues);
        Assert.Contains(extra.Issues, i => i.Code == LuaLayout);
        var alternatives = Inspect(main, Item("framework/scripts/Option.lua"));
        Assert.Contains(alternatives.Issues, i => i.Code == Ambiguous && i.Entry != null && i.Other != null);
    }

    [Fact]
    public void ReorderingAndChangingCultureNeverChangeTheMeaningOfThePlan()
    {
        var prior = CultureInfo.CurrentCulture;
        var entries = new[] { Item(Main), Item("framework/scripts/iris.lua"), Item("README.TXT"), Ini("NAME=Iris"), Item("assets/icon.bmp") };
        var baseline = Summarize(Inspect(entries));
        try
        {
            foreach (var culture in new[] { "ru-RU", "en-US", "tr-TR" })
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
                var tree = Tree(entries.Reverse().ToArray()) with { Sha256 = new string('C', 64) };
                Assert.Equal(baseline, Summarize(RePackageInspector.Inspect(Game, tree, Local)));
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = prior;
        }

        static string[] Summarize(RePackagePlan plan) =>
        [
            plan.Metadata.Name ?? string.Empty,
            .. plan.Items.Select(i => $"{i.Entry.Name}|{i.Role}|{i.Destination}"),
            .. plan.Issues.Select(i => $"{i.Code}|{i.Severity}|{i.Entry?.Name}|{i.Other?.Name}"),
        ];
    }

    [Fact]
    public void SameSnapshotUsesOnlyItsCurrentGameAndExplicitMapping()
    {
        var tree = Tree(Item(Main));
        var other = new ReGameDefinition("other", "scripts", null) { RulesVersion = "2", AdditionalLuaRoots = [Game.LuaRoot] };
        var plan = RePackageInspector.Inspect(other, tree, Local);
        Assert.Equal("other", plan.GameKey);
        Assert.Equal("2", plan.RulesVersion);
        Assert.Equal("scripts/Pilot.lua", Assert.Single(plan.Items).Destination);
        Assert.False(plan.HasBlockingIssues);
        foreach (var invalid in new ReGameDefinition?[]
                 {
                     null, Game with { RulesVersion = null }, other with { AdditionalLuaRoots = ["scripts/child"] },
                     other with { AdditionalLuaRoots = ["alias", "ALIAS"] }, Game with { AdditionalLuaRoots = ["addons"] },
                     Game with { LuaLayouts = [new ReLuaLayout("Pilot.lua", ["../unknown.lua"])] },
                 })
        {
            var denied = RePackageInspector.Inspect(invalid, tree, Local);
            Assert.True(denied.HasBlockingIssues);
            Assert.Contains(denied.Issues, i => i.Code == RulesMissing);
            Assert.Null(Assert.Single(denied.Items).Destination);
        }

        var original = RePackageInspector.Inspect(Game, tree, Local);
        Assert.Equal(Main, Assert.Single(original.Items).Destination);
        Assert.False(original.HasBlockingIssues);
        Assert.True(RePackageInspector.Inspect(other, Tree(Item("addons/style.pak")), Local).HasBlockingIssues);
    }

    [Fact]
    public void BlockersRemainAttachedToTheResponsibleItemInAMixedPackage()
    {
        foreach (var (name, code) in new[]
                 {
                     ("dinput8.dll", NativeBlocked), ("plugins/mod.exe", NativeBlocked), ("setup.bat", NativeBlocked),
                     ("fomod/ModuleConfig.xml", NativeBlocked), ("installer.ps1", NativeBlocked), ("extras.7z", Nested),
                     ("addons/BASE_01.pak.patch", Protected), ("assets/base_01.pak", Protected),
                     ("framework/data/preferences.json", Unknown), ("natives/STM/resource.bin", Unknown), ("style.pak", Unknown),
                 })
        {
            var plan = Inspect(Item(Main), Item(name));
            Assert.True(plan.HasBlockingIssues);
            Assert.True(plan.HasLua);
            Assert.Contains(plan.Issues, i => i.Code == code && i.Entry?.Name == name);
            Assert.Null(Assert.Single(plan.Items, i => i.Entry.Name == name).Destination);
        }

        var protectedGame = Game with { ProtectedFileSha256 = [new string('A', 64)] };
        var renamed = Item("addons/renamed.pak") with { Sha256 = new string('a', 64) };
        var blocked = RePackageInspector.Inspect(protectedGame, Tree(Item(Main), renamed), Local);
        Assert.Contains(blocked.Issues, i => i.Code == Protected && i.Entry?.Name == renamed.Name);
        Assert.False(blocked.HasPak);
    }

    [Fact]
    public void PakSuffixAndScriptSupportNeverProveTheContainerOrTheirCombination()
    {
        var plan = Inspect(Item(Main), Item("addons/style.pak"));
        Assert.True(plan.HasBlockingIssues);
        Assert.True(plan.HasPak);
        Assert.True(plan.HasLua);
        Assert.Equal("addons/style.pak", Assert.Single(plan.Items, i => i.Role == RePackageRole.Pak).Destination);
        Assert.Contains(plan.Issues, i => i.Code == Mixed);
        Assert.Contains(plan.Issues, i => i.Code == PakContent);
        Assert.Contains(plan.Issues, i => i.Code == PakInvalid);
        Assert.True(Inspect(Item("addons/style.pak", 0)).HasBlockingIssues);
        Assert.Contains(Inspect(Item("LICENSE.txt")).Issues, i => i.Code == NoPayload);
    }
}
