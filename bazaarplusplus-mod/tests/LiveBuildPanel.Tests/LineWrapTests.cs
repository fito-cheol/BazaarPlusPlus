using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class LineWrapTests
{
    // The smallest window the user uses is 1106 wide: 90% = 995 px. 12 px per character here.
    private static float Width(string text) => text.Length * 12f;

    [Fact]
    public void LongLinesBreakAtTheJoinsWithinNinetyPercentOfTheWindow()
    {
        var line = "Jay Jay 추천 · 맞는 카드 53%, 새로고침 포함 78%, 다음 상점 평균 49% · 영웅 전체 기준 · Pyre: 무료, 맞는 카드 25% · 비교 못 함: Pip · " + new string('x', 30);
        var wrapped = LineWrap.Wrap(line, Width, 1106);
        Assert.All(wrapped.Split('\n'), part => Assert.True(Width(part) <= 1106 * 0.9 || !part.Contains(" · ")));
        Assert.True(wrapped.Split('\n').Length > 1);
        Assert.Equal(line, wrapped.Replace("\n", " · "));
    }

    [Fact]
    public void ShortLinesAndExistingBreaksStay()
    {
        Assert.Equal("a · b\nc", LineWrap.Wrap("a · b\nc", Width, 1106));
    }
}
