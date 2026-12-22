using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class EconomyValueTests
{
    // Money Tree rows use the management correction (Spare Change sold the same day adds +2/4/6/8
    // to the tree's sell price per change): 3/6/9/12 a day, break-even 1/1/1.33/2.
    // Answer key: the 15 rows of tools/strategy-knowledge/economy-cards.jsonl (8a0827dc) that have
    // breakeven_days. Gains were read from card data by the same rule as ShopCardTraits (0 mismatches).
    public static readonly object[][] Table =
    {
        new object[] { "e-0028 Cash Register Bronze", 4, 2, EconomyEarn.WalletPerDay, 3, 0.67 },
        new object[] { "e-0029 Cash Register Silver", 8, 4, EconomyEarn.WalletPerDay, 6, 0.67 },
        new object[] { "e-0030 Cash Register Gold", 16, 8, EconomyEarn.WalletPerDay, 9, 0.89 },
        new object[] { "e-0031 Cash Register Diamond", 32, 16, EconomyEarn.WalletPerDay, 12, 1.33 },
        new object[] { "e-0032 Caviar Silver", 4, 2, EconomyEarn.SellPerDay, 1, 2.0 },
        new object[] { "e-0033 Caviar Gold", 8, 4, EconomyEarn.SellPerDay, 2, 2.0 },
        new object[] { "e-0034 Caviar Diamond", 16, 8, EconomyEarn.SellPerDay, 3, 2.67 },
        new object[] { "e-0035 Chimeric Egg Bronze", 2, 1, EconomyEarn.SellPerDay, 4, 0.25 },
        new object[] { "e-0036 Chimeric Egg Silver", 4, 2, EconomyEarn.SellPerDay, 4, 0.5 },
        new object[] { "e-0037 Chimeric Egg Gold", 8, 4, EconomyEarn.SellPerDay, 4, 1.0 },
        new object[] { "e-0038 Chimeric Egg Diamond", 16, 8, EconomyEarn.SellPerDay, 4, 2.0 },
        new object[] { "e-0108 Money Tree Bronze", 6, 3, EconomyEarn.WalletPerDay, 3, 1.0 },
        new object[] { "e-0109 Money Tree Silver", 12, 6, EconomyEarn.WalletPerDay, 6, 1.0 },
        new object[] { "e-0110 Money Tree Gold", 24, 12, EconomyEarn.WalletPerDay, 9, 1.33 },
        new object[] { "e-0111 Money Tree Diamond", 48, 24, EconomyEarn.WalletPerDay, 12, 2.0 },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void BreakevenMatchesTheTable(string row, int buy, int sell, EconomyEarn earn, int gain, double days)
    {
        Assert.False(string.IsNullOrEmpty(row));
        Assert.Equal(days, EconomyValue.Breakeven(buy, sell, new EconomyGain(earn, gain))!.Value, 2);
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
