using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class ShopRulesTests
{
    private static IEnumerable<ShopFacts> AllFacts()
    {
        bool[] yn = { true, false };
        foreach (var gold in yn)
        foreach (var sample in yn)
        foreach (var cards in yn)
        foreach (var match in yn)
        foreach (var similar in yn)
        foreach (var share in yn)
        foreach (var hero in yn)
        foreach (var priced in yn)
        foreach (var afford in yn)
        foreach (var room in yn)
        foreach (var econ in ShopRules.Values["econ"])
        foreach (var next in yn)
        foreach (var merge in ShopRules.Values["merge"])
            yield return new ShopFacts(gold, sample, cards, match, similar, share, hero, priced, afford, room, econ, next, merge);
    }

    // The intended decision, written out on facts: the earlier code (ShopActionAdvisor at
    // 7f08e891) plus the card-count bands (FewCards) and the split below-threshold reasons.
    private static ShopActionKind Expected(ShopFacts f)
    {
        if (!f.Gold)
            return ShopActionKind.Unknown;
        var passes = f.Cards && f.Similar && f.Share && f.Hero;
        ShopActionKind normal =
            !f.Sample ? ShopActionKind.Unknown
            : !f.Match ? ShopActionKind.NoMatch
            : !f.Similar ? ShopActionKind.NotSimilar
            : !f.Share ? ShopActionKind.Weak
            : !f.Hero ? ShopActionKind.HeroFavored
            : !f.Priced ? ShopActionKind.Unknown
            : !f.Afford ? ShopActionKind.ShortGold
            : !f.Room ? ShopActionKind.NoRoom
            : ShopActionKind.Buy;
        if (passes && normal is ShopActionKind.Buy or ShopActionKind.ShortGold or ShopActionKind.NoRoom)
            return normal;
        // A merge that passes comes before the economy card (same reason as a new card).
        if (f.Merge == "buy")
            return ShopActionKind.Merge;
        if (f.Merge == "short")
            return ShopActionKind.MergeShortGold;
        if (f.Econ == "buy")
            return ShopActionKind.EconomyBuy;
        if (!f.Cards)
            return ShopActionKind.FewCards;
        var save = normal is ShopActionKind.Weak or ShopActionKind.NoMatch or ShopActionKind.HeroFavored && f.Similar && f.Next;
        return f.Econ == "none" && save ? ShopActionKind.SaveGold : normal;
    }

    // Facts the code can produce: share and hero need a match; share needs a threshold (cards);
    // afford and room need a price; a price needs a match; without gold nothing else is read.
    private static bool Possible(ShopFacts f) =>
        (f.Match || !f.Share && !f.Hero) && (f.Cards || !f.Share) && (f.Priced || !f.Afford && !f.Room) && (f.Match || !f.Priced)
        && (f.Gold || f.Econ == "none" && !f.Afford && f.Merge == "none");

    [Fact]
    public void EmbeddedTableLoads()
    {
        Assert.Null(ShopRules.Error);
        Assert.NotNull(ShopRules.Current);
        Assert.Null(ShopRules.Current!.BuyThreshold(1));
        Assert.Equal(50, ShopRules.Current.BuyThreshold(2));
        Assert.Equal(30, ShopRules.Current.BuyThreshold(4));
        Assert.Equal(20, ShopRules.Current.BuyThreshold(5));
        Assert.Equal(20, ShopRules.Current.BuyThreshold(40));
        Assert.Equal(6, ShopActionAdvisor.LastEconomyDay);
        Assert.Equal(3, ShopActionAdvisor.SaveShops);
        Assert.Equal(0.27, ShopActionAdvisor.SaveChance);
        Assert.Equal(TenWinFitAdvisor.NearestCount, ShopRules.Current!.Threshold("nearest_count"));
        Assert.Equal(TenWinFitAdvisor.MinimumMedianShared, ShopRules.Current.Threshold("minimum_median_shared"));
    }

    [Fact]
    public void EveryCombinationMatchesARowAndAgreesWithTheOldCode()
    {
        var table = ShopRules.Current!;
        var checkedCount = 0;
        foreach (var facts in AllFacts())
        {
            var rule = table.Pick(facts);
            Assert.NotNull(rule);
            if (!Possible(facts))
                continue;
            checkedCount++;
            Assert.True(Expected(facts) == rule!.Kind, $"{facts} → {rule.Id} {rule.Kind}, expected {Expected(facts)}");
        }
        Assert.True(checkedCount > 100);
    }

    [Fact]
    public void NoRowIsShadowed()
    {
        var table = ShopRules.Current!;
        var used = AllFacts().Where(Possible).Select(f => table.Pick(f)!.Id).ToHashSet();
        Assert.Equal(table.Rules.Select(r => r.Id).OrderBy(x => x), used.OrderBy(x => x));
    }

    [Theory]
    [InlineData("[규칙]\nid | 이름 | gold | 추천 | 근거\nS01 | x | maybe | Unknown | y\n")]
    [InlineData("[규칙]\nid | 이름 | gold | sample | match | similar | passes | priced | afford | room | econ | next | 추천 | 근거\nS01 | x | N | | | | | | | | | | Sometimes | y\n")]
    [InlineData("[규칙]\nid | 이름 | gold | sample | match | similar | passes | priced | afford | room | econ | next | 추천 | 근거\nS01 | x | N | | | | | | | | | | Unknown | y\n")]
    public void InvalidTablesAreRejected(string text) => Assert.Throws<FormatException>(() => ShopRules.Parse(text));
}
