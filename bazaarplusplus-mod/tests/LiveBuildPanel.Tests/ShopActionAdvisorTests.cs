using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class ShopActionAdvisorTests
{
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static readonly Guid A = G(1),
        Good = G(2),
        Weak = G(3),
        Junk = G(4);

    private static IReadOnlyList<BoardValueBuild> Builds(int count, int tenWins, int runs, params Guid[] cards) =>
        Enumerable.Range(0, count).Select(_ => new BoardValueBuild(cards, tenWins, runs)).ToArray();

    private static IReadOnlyList<BoardValueBuild> Corpus() =>
        Builds(6, 8, 10, A, Good).Concat(Builds(6, 2, 10, A, Weak)).Concat(Builds(6, 1, 10, A)).ToArray();

    [Fact]
    public void ValuePoolsRunsOfBuildsHoldingEveryOwnedCard()
    {
        var value = ShopActionAdvisor.Value(Corpus(), new[] { A, Good });
        Assert.Equal(6, value.BuildCount);
        Assert.Equal(80, value.Percent);
        Assert.Equal(37, ShopActionAdvisor.Value(Corpus(), new[] { A }).Percent); // 66/180
    }

    [Fact]
    public void BuysTheAffordableCardThatRaisesValueMost()
    {
        var action = ShopActionAdvisor.Recommend(
            Corpus(),
            new[] { new ShopActionCard(A, 2) },
            new[] { new ShopActionCard(Weak, 3), new ShopActionCard(Good, 6) },
            10,
            1
        );
        Assert.Equal(ShopActionKind.Buy, action.Kind);
        Assert.Equal(Good, action.Buy);
        Assert.Equal(4, action.GoldLeft);
        Assert.Equal(80, action.After.Percent);
    }

    [Fact]
    public void NeverSuggestsAnUnaffordableCardAndSellsWhenThatPaysForIt()
    {
        var owned = new[] { new ShopActionCard(A, 2), new ShopActionCard(Junk, 3) };
        var action = ShopActionAdvisor.Recommend(Corpus(), owned, new[] { new ShopActionCard(Good, 6) }, 4, null);
        Assert.Equal(ShopActionKind.SellThenBuy, action.Kind);
        Assert.Equal(Junk, action.Sell);
        Assert.Equal(1, action.GoldLeft);

        var broke = ShopActionAdvisor.Recommend(Corpus(), new[] { new ShopActionCard(A, null) }, new[] { new ShopActionCard(Good, 6) }, 4, null);
        Assert.Equal(ShopActionKind.Leave, broke.Kind);
    }

    [Fact]
    public void RerollsWhenNothingHelpsAndRerollIsAffordable()
    {
        var shop = new[] { new ShopActionCard(Junk, 1) };
        var reroll = ShopActionAdvisor.Recommend(Corpus(), new[] { new ShopActionCard(A, 2) }, shop, 5, 2);
        Assert.Equal(ShopActionKind.Reroll, reroll.Kind);
        Assert.Equal(3, reroll.GoldLeft);

        var leave = ShopActionAdvisor.Recommend(Corpus(), new[] { new ShopActionCard(A, 2) }, shop, 1, 2);
        Assert.Equal(ShopActionKind.Leave, leave.Kind);
    }

    [Fact]
    public void SmallSampleIsNotSuggested()
    {
        var builds = Builds(2, 10, 10, A, Good).Concat(Builds(6, 1, 10, A)).ToArray();
        var action = ShopActionAdvisor.Recommend(builds, new[] { new ShopActionCard(A, 2) }, new[] { new ShopActionCard(Good, 1) }, 9, null);
        Assert.Equal(ShopActionKind.Leave, action.Kind);
    }

    [Fact]
    public void DescribeIsOneLineWithGoldLeft()
    {
        var action = new ShopAction(ShopActionKind.Buy, Good, 6, null, 4, new BoardValue(1, 10, 6), new BoardValue(8, 10, 6));
        var text = ShopActionAdvisor.Describe(action, _ => "Trumpet", "3");
        Assert.DoesNotContain("\n", text);
        Assert.Contains("Trumpet", text);
        Assert.Contains("→ 3", text);
        Assert.Contains("10%→80%", text);
    }
}
