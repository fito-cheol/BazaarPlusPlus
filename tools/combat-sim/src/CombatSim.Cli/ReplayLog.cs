using CombatSim.Core;

namespace CombatSim.Cli;

/// <summary>규칙을 관찰하기 위한 사람용 기록. 쿨다운이 50ms씩 줄기만 하는 줄은 생략한다.</summary>
public static class ReplayLog
{
    public static IEnumerable<string> Render(BattleData battle, ActualBattle actual)
    {
        var names = battle.Cards.ToDictionary(c => c.Id, c => $"{(c.IsPlayer ? "P" : "O")}:{c.Name}#{c.Socket}");
        string Name(string? id) => id == null ? "-" : names.GetValueOrDefault(id, id);
        yield return $"winner={(actual.PlayerWon ? "P" : "O")} frames={actual.FrameCount} {battle.PlayerHero} vs {battle.OpponentHero} day={battle.Day}";
        foreach (var (side, attrs) in new[] { ("P", battle.Player), ("O", battle.Opponent) })
            yield return $"{side}: " + string.Join(" ", attrs.Where(a => a.Value != 0).Select(a => $"{a.Key}={a.Value}"));
        foreach (var card in battle.Cards.OrderBy(c => !c.IsPlayer).ThenBy(c => c.Type).ThenBy(c => c.Socket))
            yield return $"{Name(card.Id)} {card.Type} {card.Section} {card.Size} {card.Tier} {card.Enchant} [{string.Join(",", card.Tags)}] "
                + string.Join(" ", card.Attrs.Where(a => a.Value != 0 && !a.Key.EndsWith("Price")).Select(a => $"{a.Key}={a.Value}"));
        foreach (var frame in actual.Frames)
        {
            var deltas = frame.D
                .Where(d => !(d.Key.EndsWith(".Cooldown") && d.Value[0] - d.Value[1] == 50))
                .Select(d =>
                {
                    var dot = d.Key.LastIndexOf('.');
                    var owner = d.Key[..dot];
                    return $"{(owner.Length == 1 ? owner : Name(owner))}.{d.Key[(dot + 1)..]} {d.Value[0]}>{d.Value[1]}";
                }).ToList();
            if (frame.E.Count + frame.H.Count + deltas.Count == 0)
                continue;
            yield return $"@{frame.F}";
            foreach (var e in frame.E)
                yield return $"  {e.Kind} {Name(e.Source)}/{e.Effect} trig={Name(e.Trigger)} -> {string.Join(", ", e.Targets.Select(t => t.Length == 1 ? t : t[0] is '+' or '-' ? t[0] + Name(t[1..]) : Name(t)))}";
            if (frame.H.Count > 0)
                yield return "  H: " + string.Join(" | ", frame.H);
            foreach (var d in deltas)
                yield return "  " + d;
        }
    }
}
