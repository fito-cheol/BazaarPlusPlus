using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class OverlayDrawTests
{
    [Theory]
    [InlineData("판단 불가 · 카드가 더 모여야", 0, OverlayDrawKind.LineOnly, "line_only")]
    [InlineData(null, 3, OverlayDrawKind.BadgesOnly, "badges_only")]
    [InlineData("Buy Coral", 3, OverlayDrawKind.Both, "line_and_badges")]
    [InlineData(null, 0, OverlayDrawKind.None, "none")]
    [InlineData("", 0, OverlayDrawKind.None, "none")]
    public void LineIsDrawnWithOrWithoutBadges(string? line, int badges, OverlayDrawKind kind, string code)
    {
        Assert.Equal(kind, OverlayDraw.Decide(line, badges));
        Assert.Equal(code, OverlayDraw.Code(kind));
    }
}
