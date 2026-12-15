using FluentAssertions;
using NexusMods.Games.RedEngine.Cyberpunk2077;
using NexusMods.Paths;

namespace NexusMods.Games.RedEngine.Tests;

public class LaunchArgumentsTests
{
    [Fact]
    public void OnlyAddFlagWithRedmods()
    {
        RunCyberpunk2077Game.SelectArguments(null, false).Should().BeEmpty();
        RunCyberpunk2077Game.SelectArguments(null, true).Should().Equal("-modded");
        RunCyberpunk2077Game.SelectArguments(["-skipStartScreen"], true).Should().Equal("-skipStartScreen", "-modded");
        RunCyberpunk2077Game.SelectArguments(["-MODDED"], true).Should().Equal("-MODDED");
        RunCyberpunk2077Game.SelectArguments(["-custom"], false).Should().Equal("-custom");
    }

    [Fact]
    public void DeploymentQuotesBothPathsWithSpaces()
    {
        var parent = FileSystem.Shared.GetKnownPath(KnownPath.EntryDirectory);
        var root = parent.Combine("Мои игры/Cyberpunk 2077");
        var list = parent.Combine("Мои моды/order list.txt");
        RedModDeployTool.BuildDeployArguments(root, list).Should().Be($"deploy -force -root=\"{root}\" -modlist=\"{list}\"");
    }
}
