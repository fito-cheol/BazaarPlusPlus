using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class MerchantOddsTests
{
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static MerchantCard Card(int n, params int[] tiers) => new(G(n), tiers);

    [Fact]
    public void UniformWithinTierWeightedByDayTable()
    {
        // Silver 75%: 1 of 2 silver cards wanted; Gold 25%: the single gold card wanted.
        var group = new MerchantGroup(1, new[] { Card(1, 1), Card(2, 1), Card(3, 2) });
        var p = MerchantOdds.PerSlot(new[] { group }, new[] { 0, 0.75, 0.25, 0 }, new[] { G(1), G(3) });
        Assert.Equal(0.75 * 0.5 + 0.25, p!.Value, 6);
    }

    [Fact]
    public void TiersTheGroupCannotOfferAreRenormalised()
    {
        var group = new MerchantGroup(1, new[] { Card(1, 1), Card(2, 1) });
        Assert.Equal(0.5, MerchantOdds.PerSlot(new[] { group }, new[] { 0, 0.5, 0.5, 0 }, new[] { G(1) })!.Value, 6);
    }

    [Fact]
    public void GroupsWeighAndSlotsCombine()
    {
        var groups = new[]
        {
            new MerchantGroup(3, new[] { Card(1, 0) }),
            new MerchantGroup(1, new[] { Card(2, 0) }),
        };
        var tiers = new double[] { 1, 0, 0, 0 };
        Assert.Equal(0.75, MerchantOdds.PerSlot(groups, tiers, new[] { G(1) })!.Value, 6);
        Assert.Equal(1 - 0.25 * 0.25 * 0.25, MerchantOdds.AtLeastOne(groups, tiers, new[] { G(1) }, 3)!.Value, 6);
    }

    [Fact]
    public void NothingOfferableIsUnknown()
    {
        var group = new MerchantGroup(1, new[] { Card(1, 3) });
        Assert.Null(MerchantOdds.PerSlot(new[] { group }, new[] { 1.0, 0, 0, 0 }, new[] { G(1) }));
        Assert.Null(MerchantOdds.PerSlot(new[] { group }, new[] { 1.0, 0, 0 }, new[] { G(1) }));
    }
}
