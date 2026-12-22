using RunAi;
using Xunit;

namespace RunAi.Tests;

public class OpponentSpreadTests
{
    private static OpponentPool Pool() => new(
        new[] { (1, "a1"), (2, "b2"), (2, "c2"), (3, "d3"), (6, "e6") }.Select(x => new Opponent { Day = x.Item1, Label = x.Item2 }));

    [Fact]
    public void Same_seed_and_day_pick_the_same_opponent_within_the_day_range()
    {
        var pool = Pool();
        for (var seed = 1; seed <= 50; seed++)
        {
            var first = pool.Spread(2, 1, seed);
            Assert.Same(first, pool.Spread(2, 1, seed));
            Assert.InRange(first.Day, 1, 3);
        }
        // ±1일 상대 4명이 모두 나온다(한 명에 몰리지 않음).
        Assert.Equal(4, Enumerable.Range(1, 200).Select(seed => pool.Spread(2, 1, seed).Label).Distinct().Count());
    }

    [Fact]
    public void A_day_with_no_opponent_in_range_uses_the_nearest_day()
    {
        Assert.Equal(6, Pool().Spread(9, 1, 7).Day);
    }
}
