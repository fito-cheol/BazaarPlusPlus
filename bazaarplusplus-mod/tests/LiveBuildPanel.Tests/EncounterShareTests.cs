using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class EncounterShareTests
{
    [Fact]
    public void Shop_expectation_matches_hand_count()
    {
        // Two equal cards worth 0.5 and 0, 2 slots: max is 0.5 unless both slots draw the 0 card (1/4).
        Assert.Equal(0.375, EncounterShare.WithReplacement(new[] { (1.0, 0.5), (1.0, 0.0) }, 2), 9);
        // Weights are normalised and a negative value counts 0.
        Assert.Equal(0.3, EncounterShare.WithReplacement(new[] { (3.0, 1.0), (7.0, -2.0) }, 1), 9);
    }

    [Fact]
    public void Free_pick_expectation_matches_hand_count()
    {
        // 2 of {0.6, 0.3, 0}: pairs (0.6,0.3) (0.6,0) (0.3,0) give 0.6, 0.6, 0.3.
        Assert.Equal(0.5, EncounterShare.WithoutReplacement(new[] { 0.6, 0.3, 0.0 }, 2), 9);
        Assert.Equal(0.6, EncounterShare.WithoutReplacement(new[] { 0.6, 0.3, 0.0 }, 3), 9);
    }
}
