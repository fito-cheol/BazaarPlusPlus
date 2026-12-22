using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class ShopActionAdvisorTests
{
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static readonly Guid A = G(1),
        Good = G(2),
        Weak = G(3),
        Rare = G(4),
        Coin = G(5),
        Other = G(6);

    private static IEnumerable<IReadOnlyCollection<Guid>> N(int count, params Guid[] cards) =>
        Enumerable.Range(0, count).Select(_ => (IReadOnlyCollection<Guid>)cards);

    // Owning A leaves 31 builds: Good 20 (65%, hero 20%), Weak 10 (32%, hero 40%), Rare 1 (3%).
    private static readonly IReadOnlyCollection<Guid>[] Builds = N(20, A, Good)
        .Concat(N(10, A, Weak))
        .Concat(N(1, A, Rare))
        .Concat(N(30, Weak))
        .Concat(N(39, Other))
        .ToArray();

    private static ShopAction Run(int? gold, int? free, params ShopOffer[] shop) =>
        ShopActionAdvisor.Recommend(Builds, new[] { A }, shop, gold, free, null, null);

    private static string Text(ShopAction action) =>
        string.Join("\n", ShopActionAdvisor.Describe(action, id => id == Good ? "Good" : id == Coin ? "Coin" : "Card"));

    [Fact]
    public void BuysTheBestCardAboveThresholdWithGoldAndRoom()
    {
        var action = Run(10, 2, new ShopOffer(Weak, 3), new ShopOffer(Good, 6));
        Assert.Equal(ShopActionKind.Buy, action.Kind);
        Assert.Equal(Good, action.Card!.TemplateId);
        Assert.Equal(4, action.GoldLeft);
        Assert.Contains("this build 65% · whole hero 20%", Text(action));
    }

    [Fact]
    public void ShortGoldNamesTheCardAndNeverSells()
    {
        var action = Run(4, 2, new ShopOffer(Weak, 3), new ShopOffer(Good, 6));
        Assert.Equal(ShopActionKind.ShortGold, action.Kind);
        Assert.StartsWith("Good fits but is 2 gold short", Text(action));
    }

    [Fact]
    public void NoRoomSaysHowManySlots()
    {
        var action = Run(10, 0, new ShopOffer(Good, 6, 2));
        Assert.Equal(ShopActionKind.NoRoom, action.Kind);
        Assert.Equal(2, action.Short);
    }

    [Fact]
    public void BelowHeroShareCannotJudge() =>
        Assert.Equal(ShopActionKind.Weak, Run(10, 2, new ShopOffer(Weak, 3)).Kind);

    [Fact]
    public void BelowTenPercentCannotJudge()
    {
        var action = Run(10, 2, new ShopOffer(Rare, 3));
        Assert.Equal(ShopActionKind.Weak, action.Kind);
        Assert.StartsWith("Cannot judge · best card is used by only 3%", Text(action));
    }

    [Fact]
    public void EconomyCardIsFlaggedNotRanked()
    {
        var action = Run(10, 2, new ShopOffer(Coin, 1, Economy: true), new ShopOffer(Good, 6));
        Assert.Equal(Good, action.Card!.TemplateId);
        Assert.Equal(new[] { Coin }, action.Economy);
        Assert.Contains("Coin: economy card", Text(action));
    }

    [Fact]
    public void WarnsToClearSlotsForTomorrowsItems()
    {
        var shop = new[] { new ShopOffer(Good, 6) };
        var action = ShopActionAdvisor.Recommend(Builds, new[] { A }, shop, 10, 2, new TomorrowItems(2, false, 1), null);
        Assert.Equal(1, action.ClearForTomorrow);
        Assert.Contains("2 items tomorrow · 1 free → clear 1", Text(action));
        Assert.Contains("1 card(s) also give items each hour", Text(action));

        var unknown = ShopActionAdvisor.Recommend(Builds, new[] { A }, shop, 10, 2, new TomorrowItems(0, true, 0), null);
        Assert.Contains("tomorrow's item count unknown", Text(unknown));
    }

    [Fact]
    public void TomorrowCountsSlotsAndNamesUnknownSizes()
    {
        // 2 items: one medium (2 slots), one of unknown size (1 slot) → 3 slots; 2 free, buy 1 → clear 2.
        var items = new TomorrowItems(2, false, 0, Slots: 3, SizeUnknown: 1);
        var action = ShopActionAdvisor.Recommend(Builds, new[] { A }, new[] { new ShopOffer(Good, 6) }, 10, 2, items, null);
        Assert.Equal(2, action.ClearForTomorrow);
        Assert.Contains("clear 2 (1 of unknown size, counted as 1 slot)", Text(action));
    }

    [Fact]
    public void JulesGoldTargetOnlyWarns()
    {
        Assert.Equal(20, ShopActionAdvisor.GoldTarget("Jules", 4));
        Assert.Null(ShopActionAdvisor.GoldTarget("Vanessa", 4));
        var action = ShopActionAdvisor.Recommend(Builds, new[] { A }, new[] { new ShopOffer(Good, 6) }, 10, 2, null, 20);
        Assert.Equal(ShopActionKind.Buy, action.Kind);
        Assert.Contains("16 below the guide's 20-gold target", Text(action));
    }

    [Fact]
    public void AtMostTwoLinesWithLegendAndNoWinRate()
    {
        var lines = ShopActionAdvisor.Describe(Run(10, 2, new ShopOffer(Good, 6)), _ => "X");
        Assert.True(lines.Count <= 2);
        Assert.All(lines, line => Assert.DoesNotContain("\n", line));
        Assert.Contains("% = share of similar ten-win builds", lines[1]);
        Assert.DoesNotContain("win rate", string.Join(" ", lines));
    }

    [Fact]
    public void UnreadableGoldOrSlotsCannotJudge()
    {
        Assert.Equal(ShopActionKind.Unknown, Run(null, 2, new ShopOffer(Good, 6)).Kind);
        Assert.Equal(ShopActionKind.Unknown, Run(10, null, new ShopOffer(Good, 6)).Kind);
    }
}
