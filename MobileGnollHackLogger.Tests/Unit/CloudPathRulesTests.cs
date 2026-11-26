using MobileGnollHackLogger.Areas.API;

namespace MobileGnollHackLogger.Tests.Unit;

/// <summary>The path rules are the boundary between players' folders: each rejection has a passing neighbor.</summary>
public class CloudPathRulesTests
{
    [Theory]
    [InlineData("0", 0u)]
    [InlineData("1", 1u)]
    [InlineData("67305473", 67305473u)]
    [InlineData("4294967295", uint.MaxValue)]
    [InlineData("007", 7u)]
    public void TryParseVersionCompat_PlainDecimal_Parses(string text, uint expected)
    {
        Assert.True(CloudPathRules.TryParseVersionCompat(text, out uint value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData(" 1")]
    [InlineData("1 ")]
    [InlineData("0x1")]
    [InlineData("1.0")]
    [InlineData("4294967296")]
    [InlineData("１")]
    public void TryParseVersionCompat_AnythingElse_IsRejected(string? text)
    {
        Assert.False(CloudPathRules.TryParseVersionCompat(text, out _));
    }

    [Theory]
    [InlineData(CloudArea.SaveTransfer, 0u, "savetransfers")]
    [InlineData(CloudArea.SaveTransfer, 67305473u, "savetransfers-67305473")]
    [InlineData(CloudArea.Replay, 0u, "replays")]
    [InlineData(CloudArea.Replay, 67239936u, "replays-67239936")]
    [InlineData(CloudArea.Replay, uint.MaxValue, "replays-4294967295")]
    public void ContainerName_BuildsFromTheParsedNumber(CloudArea area, uint versionCompat, string expected)
    {
        Assert.Equal(expected, CloudPathRules.ContainerName(area, versionCompat));
    }

    [Theory]
    [InlineData(CloudArea.Replay, "replays", true)]
    [InlineData(CloudArea.Replay, "replays-1", true)]
    [InlineData(CloudArea.Replay, "replaysx", false)]
    [InlineData(CloudArea.Replay, "savetransfers-1", false)]
    [InlineData(CloudArea.SaveTransfer, "savetransfers-67305473", true)]
    public void IsContainerOfArea_MatchesBaseNameOrDashSuffix(CloudArea area, string container, bool expected)
    {
        Assert.Equal(expected, CloudPathRules.IsContainerOfArea(area, container));
    }

    [Theory]
    [InlineData("a", true)]
    [InlineData("Player_1", true)]
    [InlineData("A234567890123456789012345678901", true)]
    [InlineData("A2345678901234567890123456789012", false)]
    [InlineData("_Anonymous", false)]
    [InlineData("a b", false)]
    [InlineData("a/b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidUserName_FollowsTheLoginPattern(string? userName, bool expected)
    {
        Assert.Equal(expected, CloudPathRules.IsValidUserName(userName));
    }

    [Fact]
    public void IsValidPassword_OneTo63Characters()
    {
        Assert.False(CloudPathRules.IsValidPassword(null));
        Assert.False(CloudPathRules.IsValidPassword(""));
        Assert.True(CloudPathRules.IsValidPassword("x"));
        Assert.True(CloudPathRules.IsValidPassword(new string('x', 63)));
        Assert.False(CloudPathRules.IsValidPassword(new string('x', 64)));
    }

    [Theory]
    [InlineData("save.ghs")]
    [InlineData("Folder/save.ghs")]
    [InlineData("user/folder/file")]
    [InlineData("My Hero/save file.ghs")]
    [InlineData("Ägir/sävé#1%20.ghs")]
    [InlineData("名前/file")]
    [InlineData("a..b/c.")]
    [InlineData("...")]
    public void IsValidPath_Accepts(string path)
    {
        Assert.True(CloudPathRules.IsValidPath(path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/save.ghs")]
    [InlineData("folder/")]
    [InlineData("a//b")]
    [InlineData("a\\b")]
    [InlineData("a\u0000b")]
    [InlineData("a\u001Fb")]
    [InlineData("a\u007Fb")]
    [InlineData("a\tb")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("../other/x")]
    [InlineData("folder/../x")]
    [InlineData("folder/./x")]
    [InlineData("a/b/c/d")]
    public void IsValidPath_Rejects(string? path)
    {
        Assert.False(CloudPathRules.IsValidPath(path));
    }

    [Fact]
    public void IsValidPath_LengthLimit_Is512()
    {
        Assert.True(CloudPathRules.IsValidPath(new string('a', 512)));
        Assert.False(CloudPathRules.IsValidPath(new string('a', 513)));
    }

    [Fact]
    public void IsValidPath_ReplayWrite_AllowsOneSegmentOnly()
    {
        Assert.True(CloudPathRules.IsValidPath("replay.ghrec", maxSegments: 1));
        Assert.False(CloudPathRules.IsValidPath("other/replay.ghrec", maxSegments: 1));
    }

    [Fact]
    public void IsValidPath_SegmentLimit_ThreePassFourFail()
    {
        Assert.True(CloudPathRules.IsValidPath("a/b/c"));
        Assert.False(CloudPathRules.IsValidPath("a/b/c/d"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("folder/")]
    [InlineData("user/folder/")]
    [InlineData("a/b/c/")]
    [InlineData("My Hero/")]
    public void IsValidPrefix_Accepts(string? prefix)
    {
        Assert.True(CloudPathRules.IsValidPrefix(prefix));
    }

    [Theory]
    [InlineData("folder")]
    [InlineData("/")]
    [InlineData("/folder/")]
    [InlineData("a//")]
    [InlineData("../")]
    [InlineData("./")]
    [InlineData("a/../")]
    [InlineData("a\\b/")]
    [InlineData("a\u0001/")]
    [InlineData("a/b/c/d/")]
    public void IsValidPrefix_Rejects(string prefix)
    {
        Assert.False(CloudPathRules.IsValidPrefix(prefix));
    }

    [Fact]
    public void IsValidPrefix_LengthLimit_Is512()
    {
        Assert.True(CloudPathRules.IsValidPrefix(new string('a', 511) + "/"));
        Assert.False(CloudPathRules.IsValidPrefix(new string('a', 512) + "/"));
    }

    [Fact]
    public void UserBlobName_PrefixesTheUserFolder()
    {
        Assert.Equal("Player_1/Folder/save.ghs", CloudPathRules.UserBlobName("Player_1", "Folder/save.ghs"));
    }
}
