namespace RunAi;

/// <summary>
/// 손·보관함 배치 찾기. 손 아이템 순서 바꾸기, 손↔보관함 맞바꾸기, 보관함→손 넣기, 손→보관함 빼기를
/// 이웃으로 두고 평가값이 오르는 동안 가장 좋은 이웃으로 옮긴다(언덕 오르기, 최대 Rounds번).
/// 결과는 「계획」 문자열(id:구역:칸;…)과 사람이 따라 할 옮기기 순서로 낸다.
/// </summary>
public static class Placement
{
    public const int Rounds = 3;

    public sealed record Result(string Plan, List<string> Moves, double Before, double After);

    /// <summary>평가가 null(계산 불가)인 배치는 건너뛴다. 지금 배치가 계산 불가면 계산 가능한 것 중 최선을 고른다.</summary>
    public static Result? Improve(RunState s, Func<RunState, double?> evaluate)
    {
        var hand = s.Items.Where(i => i.Section == "Hand").OrderBy(i => i.Socket).Select(i => i.Id).ToList();
        var stash = s.Items.Where(i => i.Section == "Stash").OrderBy(i => i.Socket).Select(i => i.Id).ToList();
        var before = evaluate(s);
        double? best = before;
        var bestHand = hand;
        var bestStash = stash;
        var changed = false;
        for (var round = 0; round < Rounds; round++)
        {
            var improved = false;
            foreach (var (h, st) in Neighbours(s, bestHand, bestStash))
            {
                var c = Packed(s, h, st);
                if (c == null)
                    continue;
                var v = evaluate(c);
                if (v == null || (best != null && v <= best + 1e-9))
                    continue;
                best = v;
                bestHand = h;
                bestStash = st;
                improved = true;
            }
            if (!improved)
                break;
            changed = true;
        }
        if (!changed || best == null)
            return null;
        var final = Packed(s, bestHand, bestStash)!;
        return new Result(PlanOf(final), MovesOf(s, final), before ?? double.NaN, best.Value);
    }

    private static IEnumerable<(List<string> Hand, List<string> Stash)> Neighbours(RunState s, List<string> hand, List<string> stash)
    {
        for (var i = 0; i < hand.Count; i++)
            for (var j = i + 1; j < hand.Count; j++)
            {
                var h = hand.ToList();
                (h[i], h[j]) = (h[j], h[i]);
                yield return (h, stash);
            }
        for (var i = 0; i < hand.Count; i++)
            for (var j = 0; j < stash.Count; j++)
            {
                var h = hand.ToList();
                var st = stash.ToList();
                (h[i], st[j]) = (st[j], h[i]);
                yield return (h, st);
            }
        foreach (var x in stash)
            for (var pos = 0; pos <= hand.Count; pos++)
            {
                var h = hand.ToList();
                h.Insert(pos, x);
                yield return (h, stash.Where(y => y != x).ToList());
            }
        foreach (var x in hand)
            yield return (hand.Where(y => y != x).ToList(), [.. stash, x]);
    }

    /// <summary>손은 열린 칸 왼쪽부터, 보관함은 0번부터 빈틈 없이 채운다. 칸이 모자라면 null.</summary>
    public static RunState? Packed(RunState s, List<string> hand, List<string> stash)
    {
        var c = s.Clone();
        var byId = c.Items.ToDictionary(i => i.Id);
        var open = Rules.UnlockedSockets(c.Level);
        var at = open[0];
        foreach (var id in hand)
        {
            var it = byId[id];
            if (at + it.Size - 1 > open[^1])
                return null;
            it.Section = "Hand";
            it.Socket = at;
            at += it.Size;
        }
        at = 0;
        foreach (var id in stash)
        {
            var it = byId[id];
            if (at + it.Size > Rules.StashSockets)
                return null;
            it.Section = "Stash";
            it.Socket = at;
            at += it.Size;
        }
        return c;
    }

    public static string PlanOf(RunState s) =>
        string.Join(";", s.Items.Select(i => $"{i.Id}:{i.Section}:{i.Socket}"));

    /// <summary>계획을 적용한다. 칸이 겹치거나 열린 칸 밖이면 false(상태는 그대로).</summary>
    public static bool Apply(RunState s, string plan)
    {
        var parts = plan.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split(':')).ToList();
        if (parts.Count != s.Items.Count || parts.Any(p => p.Length != 3))
            return false;
        var byId = s.Items.ToDictionary(i => i.Id);
        var used = new HashSet<(string, int)>();
        var open = Rules.UnlockedSockets(s.Level).ToHashSet();
        foreach (var p in parts)
        {
            if (!byId.TryGetValue(p[0], out var it) || p[1] is not ("Hand" or "Stash") || !int.TryParse(p[2], out var socket))
                return false;
            for (var k = 0; k < it.Size; k++)
            {
                var x = socket + k;
                if ((p[1] == "Hand" ? !open.Contains(x) : x < 0 || x >= Rules.StashSockets) || !used.Add((p[1], x)))
                    return false;
            }
        }
        foreach (var p in parts)
        {
            byId[p[0]].Section = p[1];
            byId[p[0]].Socket = int.Parse(p[2]);
        }
        return true;
    }

    /// <summary>사람이 따라 할 순서: 먼저 손에서 빼고, 손 안에서 옮기고, 마지막에 보관함에서 넣는다.</summary>
    public static List<string> MovesOf(RunState from, RunState to)
    {
        var moves = new List<(int Order, string Text)>();
        foreach (var a in from.Items)
        {
            var b = to.Items.First(i => i.Id == a.Id);
            if (a.Section == b.Section && a.Socket == b.Socket)
                continue;
            var where = b.Section == "Hand" ? $"손 {b.Socket}번 칸" : $"보관함 {b.Socket}번 칸";
            var order = (a.Section, b.Section) switch
            {
                ("Hand", "Stash") => 0,
                ("Hand", "Hand") => 1,
                ("Stash", "Stash") => 2,
                _ => 3,
            };
            moves.Add((order, $"{a.Name}: {(a.Section == "Hand" ? "손" : "보관함")} {a.Socket}번 → {where}"));
        }
        return moves.OrderBy(m => m.Order).Select(m => m.Text).ToList();
    }
}
