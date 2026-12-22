using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

// Late shops (74-83 gold) are not in the recorded runs: made-up cases around the two conditions.
public sealed class GoldCheckTests
{
    private static readonly ShopAction Save = new ShopAction(ShopActionKind.SaveGold, null, 0, null, null, null, 0, Array.Empty<Guid>(), null, null, null)
    {
        Rule = "S25",
        NextShops = 0.12,
        SaveShopsCount = 3,
    };

    private static NextShopOdds.Result Next(double goldNow, double anyGold, int? dearest, double? reroll = null, int? cost = null) =>
        new(0.12, 0.05, 0.2, 10, 0) { GoldNow = goldNow, AnyGold = anyGold, MaxWantedPrice = dearest, Reroll = reroll, RerollCost = cost };

    [Fact]
    public void GoldAtTheDearestPriceIsEnoughAndShowsTheThreeShopChance()
    {
        var action = ShopActionAdvisor.GoldCheck(Save, Next(0.12, 0.12, 80), 80);
        Assert.Equal(ShopActionKind.GoldEnough, action.Kind);
        Assert.Equal("S41", action.Rule);
        var line = string.Join("\n", ShopActionAdvisor.Describe(action, id => id.ToString()));
        Assert.Contains("Suggest: don't buy, move on · fitting card within the next 3 shops about 32% · affordable with the gold now", line);
        Assert.DoesNotContain("reroll", line);
    }

    [Fact]
    public void OneGoldBelowTheDearestPriceStaysSaveGold()
    {
        var action = ShopActionAdvisor.GoldCheck(Save, Next(0.12, 0.12, 80), 79);
        Assert.Same(Save, action);
    }

    [Fact]
    public void AGoldLimitedAverageStaysSaveGoldEvenWithMuchGold()
    {
        Assert.Same(Save, ShopActionAdvisor.GoldCheck(Save, Next(0.06, 0.12, 40), 83));
        Assert.Equal(ShopActionKind.GoldEnough, ShopActionAdvisor.GoldCheck(Save, Next(0.08, 0.12, 40), 83).Kind);
    }

    [Fact]
    public void WithARerollTheRerollChanceIsTheOnlyNumber()
    {
        var action = ShopActionAdvisor.GoldCheck(Save, Next(0.12, 0.12, 40, 0.18, 2), 74);
        Assert.Equal("S40", action.Rule);
        var line = string.Join("\n", ShopActionAdvisor.Describe(action, id => id.ToString()));
        Assert.Contains("Suggest: don't buy · reroll (2 gold): fitting card about 18%", line);
        Assert.DoesNotContain("shops", line);
    }

    [Fact]
    public void ARerollThatLeavesNothingAffordableGoesToTheThreeShopLine()
    {
        var action = ShopActionAdvisor.GoldCheck(Save, Next(0.12, 0.12, 40, 0, 2), 74);
        Assert.Equal("S41", action.Rule);
        Assert.DoesNotContain("reroll", string.Join("\n", ShopActionAdvisor.Describe(action, id => id.ToString())));
    }

    [Fact]
    public void BothLinesFitTwoLinesAt1080p()
    {
        // Korean lines at the LineWrapTests width (12 px a character), 1920 wide window.
        foreach (var line in new[]
        {
            "추천: 사지 않고 다음으로 · 앞으로 상점 3곳 안에 맞는 카드 약 32% · 지금 골드로 살 수 있음",
            "추천: 사지 않기 · 새로고침(2골드)하면 맞는 카드 약 18%",
        })
            Assert.True(LineWrap.Wrap(line, t => t.Length * 12f, 1920).Split('\n').Length <= 2);
    }

    [Fact]
    public void UnknownGoldOrPriceStaysSaveGold()
    {
        Assert.Same(Save, ShopActionAdvisor.GoldCheck(Save, Next(0.12, 0.12, 40), null));
        Assert.Same(Save, ShopActionAdvisor.GoldCheck(Save, Next(0.12, 0.12, null), 80));
        Assert.Same(Save, ShopActionAdvisor.GoldCheck(Save, null, 80));
    }
}
