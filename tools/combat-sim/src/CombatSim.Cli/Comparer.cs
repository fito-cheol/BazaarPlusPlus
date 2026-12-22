using System.Text.Json;
using CombatSim.Core;

namespace CombatSim.Cli;

/// <summary>
/// 기록의 무작위 결과(대상, 치명타)만 빌려 엔진을 돌리고, 규칙이 처음 어긋난 프레임을 찾는다.
/// 예측 점수를 낼 때는 쓰지 않는다.
/// </summary>
public sealed class Comparer(BattleData battle, ActualBattle actual, JsonElement cards, TransformAssumption? assumption = null) : IReplayOracle
{
    private static readonly string[] PlayerKeys =
        ["Health", "Shield", "Burn", "Poison", "HealthRegen", "HealthMax", "Rage", "Enraged", "Tempo"];

    private readonly Dictionary<string, int> _state = [];
    private readonly HashSet<string> _usedHealthLines = [];
    private readonly HashSet<int> _usedApplies = [];
    private readonly List<string> _trace = [];
    private Engine? _engine;

    public sealed record Divergence(int Frame, List<string> Differences, List<string> Trace, SimulationResult Result);

    public Divergence? FirstDivergence()
    {
        foreach (var (side, attributes) in new[] { ("P", battle.Player), ("O", battle.Opponent) })
            foreach (var (name, value) in attributes)
                _state[$"{side}.{name}"] = value;
        foreach (var card in battle.Cards)
            foreach (var (name, value) in card.Attrs)
                _state[$"{card.Id}.{name}"] = value;

        Divergence? found = null;
        Engine engine;
        try
        {
            engine = new Engine(battle, cards, 1)
            {
                Assumption = assumption ?? TransformAssumption.Default,
                Oracle = this,
                Trace = (frame, card, id, type, targets) =>
                    _trace.Add($"@{frame} {type} {card}/{id} -> {string.Join(",", targets.Select(Name))}"),
                FrameEnded = e =>
                {
                    if (found != null)
                        return;
                    var differences = Compare(e);
                    if (differences.Count > 0)
                        found = new Divergence(e.Frame, differences, _trace.Where(t => int.Parse(t[1..t.IndexOf(' ')]) >= e.Frame - 10).ToList(), null!);
                },
            };
        }
        catch (UnsupportedEffectException e)
        {
            _engine = null;
            return new Divergence(0, [e.Message], [], new SimulationResult(Outcome.Unsupported, 0, e.Message));
        }
        _engine = engine;
        var result = engine.Run();
        return found != null ? found with { Result = result }
            : result.Outcome == Outcome.Unsupported ? new Divergence(result.Frames, [result.Reason!], [], result)
            : null;
    }

    private string Name(string id) =>
        battle.Cards.FirstOrDefault(c => c.Id == id) is { } card ? $"{(card.IsPlayer ? "P" : "O")}:{card.Name}#{card.Socket}" : id;

    private List<string> Compare(Engine engine)
    {
        _usedHealthLines.Clear();
        _usedApplies.Clear();
        var differences = new List<string>();
        if (engine.Frame >= actual.Frames.Count)
            return ["기록이 먼저 끝남"];
        // 마지막 프레임에는 전투 뒤 정리가 섞여 있어 승패로만 확인한다.
        if (engine.Frame == actual.Frames.Count - 1)
            return [];
        foreach (var (key, change) in actual.Frames[engine.Frame].D)
            _state[key] = change[1];
        foreach (var player in new[] { engine.Player, engine.Opponent })
            foreach (var key in PlayerKeys)
                Check($"{player.Side}.{key}", player.V[Attr.Id(key)]);
        foreach (var card in engine.AllCards)
        {
            if (card.InStash)
                continue;
            for (var i = 0; i < Attr.Max; i++)
                if (card.Has[i] && !Attr.Name(i).EndsWith("Price"))
                    Check($"{card.Id}.{Attr.Name(i)}", card.V[i]);
        }
        return differences;

        void Check(string key, int value)
        {
            if (_state.TryGetValue(key, out var expected) && expected != value)
            {
                var dot = key.LastIndexOf('.');
                differences.Add($"{Name(key[..dot])}.{key[(dot + 1)..]} 실제 {expected} 계산 {value}");
            }
        }
    }

    /// <summary>
    /// 기록에는 인챈트 이름이 없다. 그 프레임에 바뀐 속성과 가장 잘 맞는 인챈트를 고른다.
    /// 값이 안 바뀌는 인챈트(효과만 추가)는 뒤에 그 카드에서 나온 효과 종류로 구분한다.
    /// </summary>
    public string? Enchantment(int frame, Card card, IReadOnlyList<string> names, JsonElement definitions)
    {
        // 계산이 기록보다 길어지면 빌려 올 값이 없다.
        if (frame >= actual.Frames.Count)
            return null;
        var changed = actual.Frames[frame].D.Keys.Where(k => k.StartsWith(card.Id + "."))
            .Select(k => k[(card.Id.Length + 1)..]).ToHashSet();
        var later = actual.Frames.Skip(frame).SelectMany(f => f.E)
            .Where(e => e.Source == card.Id && e.Effect == "e1" && e.Kind != "Aura").Select(e => "TAction" + e.Kind).ToHashSet();
        return names.Where(n => definitions.TryGetProperty(n, out _)).MaxBy(name =>
        {
            var e = definitions.GetProperty(name);
            var auras = e.GetProperty("Auras").EnumerateObject().Select(a => a.Value.GetProperty("Action"))
                .Where(a => a.TryGetProperty("AttributeType", out _)).Select(a => a.GetProperty("AttributeType").GetString()!);
            var set = e.GetProperty("Attributes").EnumerateObject()
                .Where(a => a.Value.GetDouble() != 0).Select(a => a.Name).Concat(auras).ToHashSet();
            var abilities = e.GetProperty("Abilities").EnumerateObject()
                .Select(a => Compiler.Type(a.Value.GetProperty("Action"))).ToHashSet();
            return set.Count(changed.Contains) - (2 * set.Count(x => !changed.Contains(x)))
                + (later.Overlaps(abilities) ? 5 : 0);
        });
    }

    /// <summary>
    /// 효과 없이 Tempo가 1 오른 첫 프레임에서 시작 위상을 거꾸로 구한다.
    /// </summary>
    public int? TempoPhase(string side)
    {
        foreach (var frame in actual.Frames.Skip(1).Take(21))
            if (frame.D.TryGetValue(side + ".Tempo", out var change) && change[1] - change[0] == 1
                && !frame.E.Any(e => e.Kind == "PlayerTempoApply"))
                return (frame.F - 1) * 50;
        return null;
    }

    /// <summary>기록에 나온 효과끼리는 기록 순서로 놓고, 기록에 없는 효과는 제자리에 둔다.</summary>
    public List<PendingEffect> Order(int frame, List<PendingEffect> due)
    {
        if (frame >= actual.Frames.Count)
            return due;
        var order = new Dictionary<(string?, string?), int>();
        foreach (var e in actual.Frames[frame].E)
            order.TryAdd((e.Source, e.Effect), order.Count);
        int? Rank(PendingEffect x) => order.TryGetValue((x.Ability.Card.Id, x.Ability.Id), out var r) ? r : null;
        var known = new Queue<PendingEffect>(due.Where(x => Rank(x) != null).OrderBy(Rank));
        return due.Select(x => Rank(x) == null ? x : known.Dequeue()).ToList();
    }

    public List<string>? Targets(int frame, string cardId, string abilityId)
    {
        if (frame >= actual.Frames.Count)
            return null;
        var events = actual.Frames[frame].E.Where(e => e.Source == cardId && e.Effect == abilityId && e.Kind != "Aura").ToList();
        return events.Count == 0 ? null : events.SelectMany(e => e.Targets).Distinct().ToList();
    }

    public bool Crit(int frame, string side, string kind, double amount, double critAmount, double current, string sourceId)
    {
        if (frame >= actual.Frames.Count)
            return false;
        var record = actual.Frames[frame];
        var status = kind switch
        {
            "TActionPlayerBurnApply" => "Burn",
            "TActionPlayerPoisonApply" => "Poison",
            "TActionPlayerRegenApply" => "HealthRegen",
            _ => null,
        };
        if (status != null)
        {
            if (!record.D.TryGetValue($"{side}.{status}", out var change))
                return false;
            // 한 프레임에 같은 상태 부여가 여러 번 나면 끝값에 다 합쳐져 있다.
            // 기록에서 이 카드의 부여 뒤에 남은 부여의 양을 더해, 치명타/아님 중 끝값에 더 가까운 쪽을 고른다. 같으면 치명타가 아니다.
            var name = status == "HealthRegen" ? "Regen" : status;
            var applies = record.E.Select((e, i) => (e, i))
                .Where(x => x.e.Kind == $"Player{name}Apply" && x.e.Targets.Contains(side)).ToList();
            var own = applies.FirstOrDefault(x => x.e.Source == sourceId && !_usedApplies.Contains(x.i));
            if (own.e != null)
                _usedApplies.Add(own.i);
            var attribute = Attr.Id(name + "ApplyAmount");
            // 치명타 확률이 100% 이상이면 두 배로, 치명타가 없는 카드는 그대로 센다.
            var rest = applies.Where(x => own.e == null || x.i > own.i).Where(x => x.e != own.e).Select(x => x.e)
                .Select(e => e.Source != null && _engine?.Find(e.Source) is { } card && card.Has[attribute]
                    ? (Amount: card.V[attribute], Sure: !card.CanCrit || card.V[Attr.CritChance] <= 0 || card.V[Attr.CritChance] >= 100, Double: card.CanCrit && card.V[Attr.CritChance] >= 100)
                    : (Amount: -1, Sure: false, Double: false))
                .ToList();
            var remaining = change[1] - current;
            if (rest.Any(x => x.Amount < 0))
                return remaining >= critAmount;
            var fixedPart = rest.Where(x => x.Sure).Sum(x => x.Double ? 2 * x.Amount : x.Amount);
            var open = rest.Where(x => !x.Sure).Sum(x => x.Amount);
            double Miss(double value) => Math.Min(
                Math.Abs(remaining - value - fixedPart - open), Math.Abs(remaining - value - fixedPart - (2 * open)));
            return Miss(critAmount) < Miss(amount);
        }
        var type = kind switch { "TActionPlayerDamage" => "Damage", "TActionPlayerHeal" => "Heal", _ => "Shield" };
        var lines = record.H.Select((h, i) => (Key: $"{frame}:{i}", Parts: h.Split(' ')))
            .Where(x => x.Parts[0] == side && x.Parts[1] == type && x.Parts.Contains("crit") && !_usedHealthLines.Contains(x.Key))
            .ToList();
        // 피해는 방어막과 체력 두 줄로 나뉘어 기록될 수 있다.
        var total = lines.Sum(x => Math.Abs(int.Parse(x.Parts[3])));
        var exact = lines.FirstOrDefault(x => Math.Abs(int.Parse(x.Parts[3])) == critAmount);
        if (exact.Key != null)
        {
            _usedHealthLines.Add(exact.Key);
            return true;
        }
        if (type == "Damage" && total == critAmount)
            return true;
        var plain = record.H.Select((h, i) => (Key: $"{frame}:{i}", Parts: h.Split(' ')))
            .FirstOrDefault(x => x.Parts[0] == side && x.Parts[1] == type && !x.Parts.Contains("crit")
                && !_usedHealthLines.Contains(x.Key) && Math.Abs(int.Parse(x.Parts[3])) == amount);
        if (plain.Key != null)
        {
            _usedHealthLines.Add(plain.Key);
            return false;
        }
        return type == "Damage" && total >= critAmount;
    }
}
