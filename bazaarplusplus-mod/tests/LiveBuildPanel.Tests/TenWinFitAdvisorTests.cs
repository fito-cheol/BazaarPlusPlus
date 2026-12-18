using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class TenWinFitAdvisorTests
{
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static readonly Guid Owned = G(1),
        Owned2 = G(2),
        Good = G(3),
        Bad = G(4),
        Other = G(5);

    private static IReadOnlyList<IReadOnlyCollection<Guid>> Repeat(
        int count,
        params Guid[] items
    ) => Enumerable.Range(0, count).Select(_ => (IReadOnlyCollection<Guid>)items).ToArray();

    [Fact]
    public void RanksShopItemsByShareOfBuildsWithAllOwnedItems()
    {
        var builds = Repeat(15, Owned, Good)
            .Concat(Repeat(5, Owned, Bad))
            .Concat(Repeat(30, Bad, Other))
            .ToArray();

        var result = TenWinFitAdvisor.Rank(builds, new[] { Owned }, new[] { Bad, Good });

        Assert.Equal(TenWinFitBasis.AllOwned, result.Basis);
        Assert.Equal(20, result.SampleCount);
        Assert.Equal(Good, result.Fits[0].TemplateId);
        Assert.Equal(75, result.Fits[0].Percent);
        Assert.Equal(25, result.Fits[1].Percent);
    }

    [Fact]
    public void FallsBackToHalfOwnedThenHero()
    {
        // Only 5 builds hold both owned items; 25 hold at least one.
        var builds = Repeat(5, Owned, Owned2, Good)
            .Concat(Repeat(20, Owned, Bad))
            .Concat(Repeat(10, Other))
            .ToArray();

        var half = TenWinFitAdvisor.Rank(builds, new[] { Owned, Owned2 }, new[] { Good, Bad });
        Assert.Equal(TenWinFitBasis.HalfOwned, half.Basis);
        Assert.Equal(25, half.SampleCount);
        Assert.Equal(Bad, half.Fits[0].TemplateId);

        var hero = TenWinFitAdvisor.Rank(builds, new[] { G(9) }, new[] { Other });
        Assert.Equal(TenWinFitBasis.Hero, hero.Basis);
        Assert.Equal(35, hero.SampleCount);
        Assert.Equal(29, hero.Fits[0].Percent);
    }

    [Fact]
    public void EmptyInputsGiveZeroWithoutThrowing()
    {
        var result = TenWinFitAdvisor.Rank(
            Array.Empty<IReadOnlyCollection<Guid>>(),
            Array.Empty<Guid>(),
            new[] { Good, Guid.Empty, Good }
        );
        Assert.Equal(TenWinFitBasis.Hero, result.Basis);
        Assert.Single(result.Fits);
        Assert.Equal(0, result.Fits[0].Percent);
    }
}
