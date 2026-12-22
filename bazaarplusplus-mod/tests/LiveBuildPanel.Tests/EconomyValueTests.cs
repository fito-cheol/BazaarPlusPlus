using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class EconomyValueTests
{
    // Answer key: the 15 break-even rows of tools/strategy-knowledge/economy-cards.jsonl (f8f4d3df,
    // Money Tree corrected to 1/1/1.33/2) plus Masterpiece 3 rows (hour starts). Effects are each
    // card's real abilities from GameData.db, extracted by the same rule as ShopCardTraits.Gain,
    // including the abilities that must not block a number (Chimeric Egg's item on sale, Money
    // Tree's change on level-up, both Ignored).
    public static readonly object[][] Table =
    {
        new object[] { "e-0028 Cash Register Bronze", 4, 2, 0.67, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.ItemsAtDay, 1, 3, new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5")) } },
        new object[] { "e-0029 Cash Register Silver", 8, 4, 0.67, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.ItemsAtDay, 2, 3, new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5")) } },
        new object[] { "e-0030 Cash Register Gold", 16, 8, 0.89, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.ItemsAtDay, 3, 3, new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5")) } },
        new object[] { "e-0031 Cash Register Diamond", 32, 16, 1.33, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.ItemsAtDay, 4, 3, new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5")) } },
        new object[] { "e-0032 Caviar Silver", 4, 2, 2.0, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.SellPriceAtDay, 1) } },
        new object[] { "e-0033 Caviar Gold", 8, 4, 2.0, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.SellPriceAtDay, 2) } },
        new object[] { "e-0034 Caviar Diamond", 16, 8, 2.67, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.SellPriceAtDay, 3) } },
        new object[] { "e-0035 Chimeric Egg Bronze", 2, 1, 0.25, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.SellPriceAtDay, 4), new EconomyEffect(EconomyEffectKind.Ignored) } },
        new object[] { "e-0036 Chimeric Egg Silver", 4, 2, 0.5, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.SellPriceAtDay, 4), new EconomyEffect(EconomyEffectKind.Ignored) } },
        new object[] { "e-0037 Chimeric Egg Gold", 8, 4, 1.0, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.SellPriceAtDay, 4), new EconomyEffect(EconomyEffectKind.Ignored) } },
        new object[] { "e-0038 Chimeric Egg Diamond", 16, 8, 2.0, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.SellPriceAtDay, 4), new EconomyEffect(EconomyEffectKind.Ignored) } },
        new object[] { "e-0097 Masterpiece Silver", 8, 4, 2.0, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.SellPriceAtHour, 2) } },
        new object[] { "e-0098 Masterpiece Gold", 16, 8, 2.67, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.SellPriceAtHour, 3) } },
        new object[] { "e-0099 Masterpiece Diamond", 32, 16, 4.0, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.SellPriceAtHour, 4) } },
        new object[] { "e-0108 Money Tree Bronze", 6, 3, 1.0, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.Ignored), new EconomyEffect(EconomyEffectKind.ItemsAtDay, 1, 1, new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5")), new EconomyEffect(EconomyEffectKind.SellBonusWhenSold, 2, Item: new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5")) } },
        new object[] { "e-0109 Money Tree Silver", 12, 6, 1.0, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.Ignored), new EconomyEffect(EconomyEffectKind.ItemsAtDay, 2, 1, new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5")), new EconomyEffect(EconomyEffectKind.SellBonusWhenSold, 4, Item: new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5")) } },
        new object[] { "e-0110 Money Tree Gold", 24, 12, 1.33, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.Ignored), new EconomyEffect(EconomyEffectKind.ItemsAtDay, 3, 1, new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5")), new EconomyEffect(EconomyEffectKind.SellBonusWhenSold, 6, Item: new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5")) } },
        new object[] { "e-0111 Money Tree Diamond", 48, 24, 2.0, new EconomyEffect[] { new EconomyEffect(EconomyEffectKind.Ignored), new EconomyEffect(EconomyEffectKind.ItemsAtDay, 4, 1, new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5")), new EconomyEffect(EconomyEffectKind.SellBonusWhenSold, 8, Item: new Guid("f212afe2-08d1-40e3-978b-762d345bc7e5")) } },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void GainFromRealEffectsMatchesTheTable(string row, int buy, int sell, double expected, EconomyEffect[] effects)
    {
        var gain = EconomyValue.GainOf(effects);
        Assert.True(gain != null, row);
        Assert.Equal(expected, EconomyValue.Breakeven(buy, sell, gain)!.Value, 2);
        Assert.Equal(row.Contains("Money Tree"), gain!.SellItems);
        Assert.Equal(row.Contains("Masterpiece"), gain.Earn == EconomyEarn.SellPerHour);
    }

    [Fact]
    public void MoneyAndOtherDailyItemsGiveNoNumber()
    {
        Assert.Null(EconomyValue.GainOf(new[] { new EconomyEffect(EconomyEffectKind.SellPriceAtDay, 2), new EconomyEffect(EconomyEffectKind.Unknown) }));
        Assert.Null(EconomyValue.GainOf(new[] { new EconomyEffect(EconomyEffectKind.Ignored) }));
        // A sale bonus for some other item than the card's daily item does not count.
        var bonus = new EconomyEffect(EconomyEffectKind.SellBonusWhenSold, 2, Item: Guid.NewGuid());
        Assert.Null(EconomyValue.GainOf(new[] { new EconomyEffect(EconomyEffectKind.ItemsAtDay, 1, 1, Guid.NewGuid()), bonus }));
    }

    [Fact]
    public void DaysAreRoundedUpToWholeDays()
    {
        Assert.Equal("buy Caviar · breaks even in 2 day(s)", EconomyValue.Describe("Caviar", 4, 2, new EconomyGain(EconomyEarn.SellPerDay, 1)));
        Assert.Equal("buy Cash Register · breaks even in 1 day(s)", EconomyValue.Describe("Cash Register", 4, 2, new EconomyGain(EconomyEarn.WalletPerDay, 3)));
    }

    [Fact]
    public void MasterpieceIsCountedInHourStarts()
    {
        Assert.Equal(
            "buy Masterpiece · sell price +2 each hour start · even after 2",
            EconomyValue.Describe("Masterpiece", 8, 4, new EconomyGain(EconomyEarn.SellPerHour, 2))
        );
        Assert.True(EconomyValue.HeldInCard(new EconomyGain(EconomyEarn.SellPerHour, 2)));
        Assert.False(EconomyValue.HeldInCard(new EconomyGain(EconomyEarn.WalletPerDay, 3)));
    }

    [Fact]
    public void MoneyTreeSaysTheConditionAndHowManyChangeItems()
    {
        var gain = new EconomyGain(EconomyEarn.WalletPerDay, 3) { Items = 1, SellItems = true };
        Assert.Equal("buy Money Tree · selling the change daily, breaks even in 1 day(s)", EconomyValue.Describe("Money Tree", 6, 3, gain));
    }

    [Fact]
    public void NoFixedGainNoNumber() => Assert.Null(EconomyValue.Describe("Ledger", 8, 4, null));
}
