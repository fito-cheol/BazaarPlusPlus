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
        foreach (var match in yn)
        foreach (var similar in yn)
        foreach (var passes in yn)
        foreach (var priced in yn)
        foreach (var afford in yn)
        foreach (var room in yn)
        foreach (var econ in ShopRules.Values["econ"])
        foreach (var next in yn)
            yield return new ShopFacts(gold, sample, match, similar, passes, priced, afford, room, econ, next);
    }

    // The decision as the code made it before the table (ShopActionAdvisor at 7f08e891), on facts.
    private static ShopActionKind Before(ShopFacts f)
    {
        if (!f.Gold)
            return ShopActionKind.Unknown;
        ShopActionKind normal =
            !f.Sample ? ShopActionKind.Unknown
            : !f.Match ? ShopActionKind.NoMatch
            : !f.Similar ? ShopActionKind.NotSimilar
            : !f.Passes ? ShopActionKind.Weak
            : !f.Priced ? ShopActionKind.Unknown
            : !f.Afford ? ShopActionKind.ShortGold
            : !f.Room ? ShopActionKind.NoRoom
            : ShopActionKind.Buy;
        if (normal is ShopActionKind.Buy or ShopActionKind.ShortGold or ShopActionKind.NoRoom)
            return normal;
        var save = normal is ShopActionKind.Weak or ShopActionKind.NoMatch && f.Similar && f.Next ? ShopActionKind.SaveGold : normal;
        return f.Econ switch
        {
            "buy" => ShopActionKind.EconomyBuy,
            "nofit" => normal,
            _ => save,
        };
    }

    // Facts the code can produce: passes needs similar and a match; afford and room need a price.
    private static bool Possible(ShopFacts f) =>
        (!f.Passes || f.Similar && f.Match) && (f.Priced || !f.Afford && !f.Room) && (f.Match || !f.Priced) && (f.Gold || f.Econ == "none")
        && (f.Gold || !f.Afford);

    [Fact]
    public void EmbeddedTableLoads()
    {
        Assert.Null(ShopRules.Error);
        Assert.NotNull(ShopRules.Current);
        Assert.Equal(30, ShopActionAdvisor.MinimumPercent);
        Assert.Equal(6, ShopActionAdvisor.LastEconomyDay);
        Assert.Equal(0.26, ShopActionAdvisor.SaveMargin);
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
            Assert.True(Before(facts) == rule!.Kind, $"{facts} → {rule.Id} {rule.Kind}, before {Before(facts)}");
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
