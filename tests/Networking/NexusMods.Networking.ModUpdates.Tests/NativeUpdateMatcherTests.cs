using FluentAssertions;

namespace NexusMods.Networking.ModUpdates.Tests;

public class NativeUpdateMatcherTests
{
    [Theory]
    [InlineData("Ночной свет.zip", "1.2.9", "Ночной свет V2.7z", "1.2.10", true)]
    [InlineData("Night - textures", "1.0", "Night textures V2", "1.0", false)]
    [InlineData("Night for game 2.31", "2.1", "Night for 2.50", "2.2", true)]
    [InlineData("Roads Part 1", "1", "Roads Part 2", "2", false)]
    [InlineData("Dark EN", "1.1", "Dark RU", "1.2", false)]
    [InlineData("Small 2K", "1", "Small 4K", "2", false)]
    [InlineData("Light", "3", "Light v2", "2", false)]
    [InlineData("Один\0два", "1", "Один", "2", false)]
    public void OnlyAcceptLikelyUpdates(string a, string av, string b, string bv, bool expected)
    {
        UpdateMatcher.IsUpdate(a, av, b, bv).Should().Be(expected);
    }

    [Fact]
    public void VersionHistoryIncludesTheOlderName()
    {
        UpdateMatcher.IsSameFile("Night v2", "2.0", "Night", "1.0").Should().BeTrue();
        UpdateMatcher.IsUpdate("Night v2", "2.0", "Night", "1.0").Should().BeFalse();
    }
}
