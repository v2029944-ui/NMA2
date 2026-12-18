using NexusMods.App;

namespace NexusMods.UI.Tests;

public class SelfTestStartupTests
{
    [Theory]
    [InlineData("--self-test")]
    [InlineData("--self-test\r")]
    [InlineData("--self-test\r\n")]
    [InlineData("  --self-test\t")]
    public void SelfTestNeverForwardsToAnExistingInstance(string command)
    {
        var mode = StartupMode.Parse([command]);

        Assert.True(mode.SelfTest);
        Assert.True(mode.RunAsMain);
        Assert.True(mode.ShowUI);
        Assert.False(mode.ExecuteCli);
        Assert.Empty(mode.Args);
        Assert.Equal(command, Assert.Single(mode.OriginalArgs));
    }

    [Fact]
    public void OrdinaryArgumentsRetainWhitespaceAndTheirOrder()
    {
        string[] input = ["as-main", "read", " space in name ", "--self-test"];
        var mode = StartupMode.Parse(input);

        Assert.False(mode.SelfTest);
        Assert.True(mode.RunAsMain);
        Assert.False(mode.ShowUI);
        Assert.True(mode.ExecuteCli);
        Assert.Equal(new[] { "read", " space in name ", "--self-test" }, mode.Args);
        Assert.Equal(input, mode.OriginalArgs);
    }
}
