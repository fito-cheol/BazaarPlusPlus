using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.Localization;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class FirstShopFactsTests
{
    public FirstShopFactsTests() => L.Install(() => "en", () => BppChineseLocaleMode.Mainland);

    [Fact]
    public void ShowsSharesSlotsAndGoldLeft()
    {
        // The user's screen: Coral, Beach Ball, Bilge Worm, 4 open slots, 15 gold, 8 gold in all.
        var text = FirstShopFacts.Describe(
            new[] { new FirstShopCard("Coral", 3, 2, 1), new FirstShopCard("Beach Ball", 12, 4, 2), new FirstShopCard("Bilge Worm", 7, 2, 1) },
            15,
            4
        );
        Assert.Equal("whole hero: Beach Ball 12%, Bilge Worm 7%, Coral 3% · 4 open slot(s) · all 3: 4 slot(s), 8 gold, 7 left", text);
    }

    [Fact]
    public void ShortGoldSaysHowMuchAndNamesTheTopThree()
    {
        var text = FirstShopFacts.Describe(
            new[] { new FirstShopCard("A", 1, 5, 1), new FirstShopCard("B", 9, 5, 1), new FirstShopCard("C", 4, 5, 1), new FirstShopCard("D", 6, 5, 1) },
            15,
            4
        );
        Assert.Equal("whole hero: B 9%, D 6%, C 4% · 4 open slot(s) · all 4 need 20 gold, 5 short", text);
    }

    [Fact]
    public void UnknownPriceOrGoldLeavesTheTotalsOut()
    {
        Assert.Equal("whole hero: A 5% · all 1: 1 slot(s), 3 gold", FirstShopFacts.Describe(new[] { new FirstShopCard("A", 5, 3, 1) }, null, null));
        Assert.Equal("whole hero: A 5%", FirstShopFacts.Describe(new[] { new FirstShopCard("A", 5, null, 1) }, 9, null));
    }
}
