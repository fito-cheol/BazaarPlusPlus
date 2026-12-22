using RunAi;
using Xunit;

namespace RunAi.Tests;

public class CompactTests
{
    private static Card C(string id, int size, string section, int socket) => new() { Id = id, Size = size, Section = section, Socket = socket };

    [Fact]
    public void Free_slots_that_are_not_together_are_gathered_for_the_recommended_card()
    {
        // 손 10칸: 2칸 카드 셋(0·3·6)과 1칸 카드(9) → 빈칸 2·5·8은 3칸이지만 이어져 있지 않다. 창고는 가득.
        var s = new RunState { Level = 4 };
        s.Items.AddRange([C("a", 2, "Hand", 0), C("b", 2, "Hand", 3), C("c", 2, "Hand", 6), C("d", 1, "Hand", 9)]);
        for (var k = 0; k < Rules.StashSockets; k++)
            s.Items.Add(C($"s{k}", 1, "Stash", k));
        Assert.True(Rules.FreeSpan(s, "Hand", 3, null) < 0);
        var plan = LookaheadAgent.Compact(s, 3, 3, 0);
        Assert.NotNull(plan);
        Assert.True(Placement.Apply(s, plan.Value.Plan));
        Assert.Equal(7, Rules.FreeSpan(s, "Hand", 3, null));
        Assert.Equal([0, 2, 4, 6], s.Items.Where(i => i.Section == "Hand").OrderBy(i => i.Socket).Select(i => i.Socket));
    }

    [Fact]
    public void Nothing_to_gather_when_a_span_exists_or_slots_are_too_few()
    {
        var s = new RunState { Level = 4 };
        s.Items.Add(C("a", 2, "Hand", 0));
        Assert.Null(LookaheadAgent.Compact(s, 3, 8, 10));
        var full = new RunState { Level = 4 };
        full.Items.AddRange([C("a", 2, "Hand", 0), C("b", 2, "Hand", 3), C("c", 2, "Hand", 6), C("d", 2, "Hand", 8)]);
        for (var k = 0; k < Rules.StashSockets; k++)
            full.Items.Add(C($"s{k}", 1, "Stash", k));
        Assert.Null(LookaheadAgent.Compact(full, 3, 2, 0));
    }
}
