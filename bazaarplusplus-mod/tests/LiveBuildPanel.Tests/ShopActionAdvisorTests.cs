using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class ShopActionAdvisorTests
{
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static readonly Guid A = G(1),
        Good = G(2),
        Weak = G(3),
        Junk = G(4),
        None = G(5);

    // 30 builds hold A: 20 also Good, 10 also Weak.
    private static readonly IReadOnlyCollection<Guid>[] Builds = Enumerable
        .Range(0, 20)
        .Select(_ => (IReadOnlyCollection<Guid>)new[] { A, Good })
        .Concat(Enumerable.Range(0, 10).Select(_ => (IReadOnlyCollection<Guid>)new[] { A, Weak }))
        .ToArray();

    private static ShopAction Run(int? gold, int? free, ShopActionCard[] shop, ShopActionCard[]? owned = null, Guid[]? keep = null)
    {
        owned ??= new[] { new ShopActionCard(A, 2) };
        var fits = TenWinFitAdvisor.Rank(Builds, owned.Select(c => c.TemplateId), shop.Select(c => c.TemplateId));
        return ShopActionAdvisor.Recommend(fits, owned, shop, gold, free, keep);
    }

    [Fact]
    public void BuysTheBadgeTopCardWhenAffordableAndPlaceable()
    {
        var action = Run(10, 2, new[] { new ShopActionCard(Weak, 3), new ShopActionCard(Good, 6) });
        Assert.Equal(ShopActionKind.Buy, action.Kind);
        Assert.Equal(Good, action.Card!.TemplateId);
        Assert.Equal(Good, action.Top!.TemplateId);
        Assert.Equal(4, action.GoldLeft);
        Assert.Equal(67, action.Card.Percent);
    }

    [Fact]
    public void SaysTheTopIsShortAndMovesToTheNextAffordableCard()
    {
        var action = Run(4, 2, new[] { new ShopActionCard(Weak, 3), new ShopActionCard(Good, 6) });
        Assert.Equal(ShopActionKind.Buy, action.Kind);
        Assert.Equal(Weak, action.Card!.TemplateId);
        Assert.Equal(2, action.TopShort);
        var text = ShopActionAdvisor.Describe(action, id => id == Good ? "Good" : "Weak", "3");
        Assert.StartsWith("#1 Good is 2 gold short", text);
    }

    [Fact]
    public void SellsOnlyCardsOutsideTheReferenceBuild()
    {
        var owned = new[] { new ShopActionCard(A, 9), new ShopActionCard(Junk, 3) };
        var shop = new[] { new ShopActionCard(Good, 6) };
        var action = Run(4, 1, shop, owned, keep: new[] { A, Good });
        Assert.Equal(ShopActionKind.SellThenBuy, action.Kind);
        Assert.Equal(Junk, action.Sell);
        Assert.Equal(1, action.GoldLeft);

        var noSell = Run(4, 1, shop, new[] { new ShopActionCard(A, 9) }, keep: new[] { A, Good });
        Assert.Equal(ShopActionKind.NothingWorth, noSell.Kind);
    }

    [Fact]
    public void NoRoomOrUnknownRoomMeansNoBuy()
    {
        var shop = new[] { new ShopActionCard(Good, 1) };
        Assert.Equal(ShopActionKind.NothingWorth, Run(9, 0, shop).Kind);
        Assert.True(Run(9, 0, shop).TopNoRoom);
        Assert.Equal(ShopActionKind.NothingWorth, Run(9, null, shop).Kind);
        Assert.Equal(ShopActionKind.NothingWorth, Run(9, 1, new[] { new ShopActionCard(Good, 1, 2) }).Kind);
    }

    [Fact]
    public void OwnedDuplicateIsAnUpgradeNotABuy()
    {
        var action = Run(9, 0, new[] { new ShopActionCard(A, 3) });
        Assert.Equal(ShopActionKind.Upgrade, action.Kind);
        Assert.Equal(A, action.Card!.TemplateId);
    }

    [Fact]
    public void NeverRerollsAndUnreadableGoldCannotJudge()
    {
        Assert.Equal(ShopActionKind.NothingWorth, Run(50, 3, new[] { new ShopActionCard(None, 1) }).Kind);
        Assert.Equal(ShopActionKind.Unknown, Run(null, 3, new[] { new ShopActionCard(Good, 1) }).Kind);
        Assert.Equal(ShopActionKind.Unknown, Run(9, 3, new[] { new ShopActionCard(Good, null) }).Kind);
    }

    [Fact]
    public void DescribeIsOneLineWithoutWinRate()
    {
        var action = Run(10, 2, new[] { new ShopActionCard(Good, 6) });
        var text = ShopActionAdvisor.Describe(action, _ => "Trumpet", "3");
        Assert.DoesNotContain("\n", text);
        Assert.Contains("Trumpet", text);
        Assert.Contains("slot 3", text);
        Assert.Contains("67% of similar ten-win builds", text);
    }
}
