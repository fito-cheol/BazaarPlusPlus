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
    public void RanksShopItemsOverTheFortyClosestBuilds()
    {
        var builds = Repeat(25, Owned, Owned2, Good)
            .Concat(Repeat(15, Owned, Owned2, Bad))
            .Concat(Repeat(30, Bad, Other))
            .ToArray();

        var result = TenWinFitAdvisor.Rank(builds, new[] { Owned, Owned2 }, new[] { Bad, Good });

        Assert.Equal(TenWinFitBasis.Nearest, result.Basis);
        Assert.Equal(40, result.SampleCount);
        Assert.Equal(Good, result.Fits[0].TemplateId);
        Assert.Equal(62, result.Fits[0].Percent); // 62.5, banker rounding
        Assert.Equal(38, result.Fits[1].Percent);
    }

    [Fact]
    public void RareSharedCardsWeighMoreThanCommonOnes()
    {
        var rare = G(6);
        // Rare+Owned (score log 4 + log 1.6) beats Owned+Owned2 (log 1.6 + log 2.67).
        var builds = Repeat(20, rare, Owned, Good)
            .Concat(Repeat(30, Owned, Owned2, Bad))
            .Concat(Repeat(30, Other))
            .ToArray();

        var result = TenWinFitAdvisor.Rank(builds, new[] { rare, Owned, Owned2 }, new[] { Good, Bad });

        Assert.Equal(TenWinFitBasis.Nearest, result.Basis);
        Assert.Equal(20, result.Fits.Single(fit => fit.TemplateId == Good).MatchCount);
        Assert.Equal(20, result.Fits.Single(fit => fit.TemplateId == Bad).MatchCount);
    }

    [Fact]
    public void FallsBackToHeroWhenClosestBuildsShareUnderTwoCards()
    {
        var builds = Repeat(10, Owned, Good).Concat(Repeat(60, Owned2, Bad)).ToArray();

        var hero = TenWinFitAdvisor.Rank(builds, new[] { Owned, Owned2 }, new[] { Good, Bad });

        Assert.Equal(TenWinFitBasis.Hero, hero.Basis);
        Assert.Equal(70, hero.SampleCount);
        Assert.Equal(86, hero.Fits[0].Percent);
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
