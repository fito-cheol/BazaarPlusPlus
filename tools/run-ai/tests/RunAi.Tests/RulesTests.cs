using RunAi;
using Xunit;

namespace RunAi.Tests;

/// <summary>게임 자료 없이 고정하는 규칙.</summary>
public class PureRuleTests
{
    [Fact]
    public void Wilson_interval_matches_known_values()
    {
        var (lo, hi) = Stats.Wilson(8, 8);
        Assert.InRange(lo, 0.67, 0.68);
        Assert.Equal(1.0, hi, 3);
        var (lo2, hi2) = Stats.Wilson(0, 0);
        Assert.Equal((0.0, 1.0), (lo2, hi2));
    }

    [Theory]
    [InlineData(1, 4)]
    [InlineData(2, 6)]
    [InlineData(3, 8)]
    [InlineData(4, 10)]
    [InlineData(12, 10)]
    public void Hand_sockets_open_two_per_level_up_to_ten(int level, int count) =>
        Assert.Equal(count, Rules.UnlockedSockets(level).Length);

    [Fact]
    public void Free_span_skips_occupied_and_locked_sockets()
    {
        var s = new RunState { Level = 1 };
        s.Items.Add(new Card { Size = 2, Section = "Hand", Socket = 3 });
        Assert.Equal(5, Rules.FreeSpan(s, "Hand", 2, null));
        Assert.Equal(-1, Rules.FreeSpan(s, "Hand", 3, null));
        Assert.Equal(0, Rules.FreeSpan(s, "Stash", 3, null));
    }

    [Fact]
    public void Clone_does_not_share_items()
    {
        var s = new RunState();
        s.Items.Add(new Card { Tier = 0 });
        var c = s.Clone();
        c.Items[0].Tier = 2;
        Assert.Equal(0, s.Items[0].Tier);
    }
}
