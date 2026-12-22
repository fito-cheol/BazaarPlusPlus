using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

// Late shops (74-83 gold) are not in the recorded runs: made-up cases around the two conditions.
public sealed class GoldCheckTests
{
    private static readonly Guid Card = Guid.NewGuid();

    private static ShopAction Save(string rule) =>
        new ShopAction(ShopActionKind.SaveGold, rule == "S24" ? null : new TenWinFit(Card, 2, 10), 12, null, null, null, 10, Array.Empty<Guid>(), null, null, null)
        {
            Rule = rule,
            Similar = true,
            Threshold = 20,
            NextShops = 0.12,
            SaveShopsCount = 3,
        };

    private static NextShopOdds.Result Next(double goldNow, double anyGold, int? dearest, double? reroll = null, int? cost = null) =>
        new(0.12, 0.05, 0.2, 10, 0) { GoldNow = goldNow, AnyGold = anyGold, MaxWantedPrice = dearest, Reroll = reroll, RerollCost = cost };

    private static string Line(ShopAction action) => ShopActionAdvisor.Describe(action, id => "Card")[0];

    [Fact]
    public void GoldAtTheDearestPriceGoesBackToCannotJudgeWithTheThreeShopFact()
    {
        var action = ShopActionAdvisor.GoldCheck(Save("S24"), Next(0.12, 0.12, 80), 80);
        Assert.Equal(ShopActionKind.NoMatch, action.Kind);
        Assert.Equal("S41", action.Rule);
        Assert.Equal("Cannot judge · no shop card appears in similar ten-win builds · no need to save gold · fitting card within the next 3 shops about 32%", Line(action));
    }

    [Fact]
    public void EachSaveGoldRuleKeepsItsOwnCannotJudgeLine()
    {
        var weak = ShopActionAdvisor.GoldCheck(Save("S25"), Next(0.12, 0.12, 80), 80);
        Assert.Equal(ShopActionKind.Weak, weak.Kind);
        Assert.StartsWith("Cannot judge · top pick Card is used by only 2 of the 10 closest ten-win builds (needs 2)", Line(weak));
        Assert.Contains("no need to save gold", Line(weak));
        var hero = ShopActionAdvisor.GoldCheck(Save("S26"), Next(0.12, 0.12, 80), 80);
        Assert.Equal(ShopActionKind.HeroFavored, hero.Kind);
        Assert.StartsWith("Cannot judge · top pick Card is used more by the whole hero", Line(hero));
        Assert.DoesNotContain("Suggest", Line(weak) + Line(hero));
    }

    [Fact]
    public void OneGoldBelowTheDearestPriceStaysSaveGold()
    {
        var save = Save("S24");
        Assert.Same(save, ShopActionAdvisor.GoldCheck(save, Next(0.12, 0.12, 80), 79));
        Assert.StartsWith("Suggest: save gold", Line(save));
    }

    [Fact]
    public void AGoldLimitedAverageStaysSaveGoldEvenWithMuchGold()
    {
        var save = Save("S24");
        Assert.Same(save, ShopActionAdvisor.GoldCheck(save, Next(0.06, 0.12, 40), 83));
        Assert.True(ShopActionAdvisor.GoldCheck(save, Next(0.08, 0.12, 40), 83).GoldNotNeeded);
    }

    [Fact]
    public void WithARerollTheRerollChanceIsTheOnlyNumber()
    {
        var action = ShopActionAdvisor.GoldCheck(Save("S24"), Next(0.12, 0.12, 40, 0.18, 2), 74);
        Assert.Equal("S40", action.Rule);
        Assert.EndsWith("no need to save gold · reroll (2 gold): fitting card about 18%", Line(action));
        Assert.DoesNotContain("shops", Line(action));
    }

    [Fact]
    public void ARerollThatLeavesNothingAffordableGoesToTheThreeShopLine()
    {
        var action = ShopActionAdvisor.GoldCheck(Save("S24"), Next(0.12, 0.12, 40, 0, 2), 74);
        Assert.Equal("S41", action.Rule);
        Assert.DoesNotContain("reroll", Line(action));
    }

    [Fact]
    public void LinesFitTwoLinesAt1080pAndTheThreeShopChanceGoesFirst()
    {
        // Korean-length lines at the LineWrapTests width (12 px a character), 1920 wide window.
        foreach (var rule in new[] { "S24", "S25", "S26" })
        foreach (var next in new[] { Next(0.12, 0.12, 40), Next(0.12, 0.12, 40, 0.18, 2) })
        {
            var line = Line(ShopActionAdvisor.GoldCheck(Save(rule), next, 74));
            Assert.True(LineWrap.Wrap(line, t => t.Length * 12f, 1920).Split('\n').Length <= 2, line);
            Assert.Contains("no need to save gold", line);
        }
    }

    [Fact]
    public void UnknownGoldOrPriceStaysSaveGold()
    {
        var save = Save("S24");
        Assert.Same(save, ShopActionAdvisor.GoldCheck(save, Next(0.12, 0.12, 40), null));
        Assert.Same(save, ShopActionAdvisor.GoldCheck(save, Next(0.12, 0.12, null), 80));
        Assert.Same(save, ShopActionAdvisor.GoldCheck(save, null, 80));
    }
}
