using System.Collections.Concurrent;
using CombatSim.Core;

namespace RunAi;

/// <summary>tools/combat-sim 엔진으로 전투를 계산한다. 엔진은 읽기만 하고 고치지 않는다.</summary>
public sealed class EngineFighter(GameData data) : IFighter
{
    private long _fights, _unsupported;
    public static readonly ConcurrentDictionary<string, int> Reasons = new();
    public long Fights => Interlocked.Read(ref _fights);
    public long Unsupported => Interlocked.Read(ref _unsupported);

    public BattleData Build(RunState s, Opponent o)
    {
        var battle = new BattleData
        {
            Id = "virtual", Day = s.Day, PlayerHero = s.Hero, OpponentHero = o.Hero,
            Player = new() { ["Health"] = s.HealthMax, ["HealthMax"] = s.HealthMax, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 },
            Opponent = new(o.Attributes),
            // AI 보드는 레벨표 체력과 등급 기본값이라 오라가 더해지지 않은 값이다.
            PlayerAttrsAreBase = true,
            OpponentAttrsAreBase = o.AttrsAreBase,
        };
        foreach (var c in s.Items.Where(i => i.Section == "Hand"))
            battle.Cards.Add(WithBonus(Opponent.MakeCard(data, c.Id, c.Template, c.Tier, true, "Hand", c.Socket), c));
        foreach (var c in s.SocketEffects)
            battle.Cards.Add(Opponent.MakeCard(data, c.Id, c.Template, c.Tier, true, "Hand", c.Socket));
        foreach (var c in s.Skills)
            battle.Cards.Add(Opponent.MakeCard(data, c.Id, c.Template, c.Tier, true, "Skill", -1));
        foreach (var c in o.Cards)
        {
            var copy = new CardData
            {
                Id = c.Id, Template = c.Template, Name = c.Name, Type = c.Type, IsPlayer = false, Section = c.Section,
                Socket = c.Socket, Size = c.Size, Tier = c.Tier, Enchant = c.Enchant, Tags = c.Tags, HiddenTags = c.HiddenTags,
                Heroes = c.Heroes, Attrs = new(c.Attrs), AttrsAreBase = c.AttrsAreBase,
            };
            battle.Cards.Add(copy);
        }
        return battle;
    }

    /// <summary>가상 판 카드의 영구 능력치 증가·인챈트를 엔진 카드에 싣는다(2026-12-23). 기본값에 더하고, 오라는 엔진이 더한다.
    /// 인챈트는 엔진이 능력·오라만 켜고 능력치·태그는 카드 자료에 들어 있다고 본다(상대 보드는 기록 값). 그래서 인챈트의 Attributes·Tags·HiddenTags를 여기서 더한다
    /// (엔진 Engine.Enchant가 전투 중 인챈트를 붙일 때 하는 것과 같은 더하기).</summary>
    private CardData WithBonus(CardData card, Card c)
    {
        foreach (var (k, v) in c.AttrBonus.Concat(c.DayBonus))
            card.Attrs[k] = card.Attrs.GetValueOrDefault(k) + v;
        if (c.Enchant != null && data.Card(c.Template).TryGetProperty("Enchantments", out var all) && all.ValueKind == System.Text.Json.JsonValueKind.Object
            && all.TryGetProperty(c.Enchant, out var e))
        {
            card.Enchant = c.Enchant;
            if (e.TryGetProperty("Attributes", out var attrs) && attrs.ValueKind == System.Text.Json.JsonValueKind.Object)
                foreach (var a in attrs.EnumerateObject())
                    if (a.Value.ValueKind == System.Text.Json.JsonValueKind.Number)
                        card.Attrs[a.Name] = card.Attrs.GetValueOrDefault(a.Name) + (int)a.Value.GetDouble();
            card.Tags = [.. card.Tags, .. GameData.Strs(e, "Tags").Where(t => !card.Tags.Contains(t))];
            card.HiddenTags = [.. card.HiddenTags, .. GameData.Strs(e, "HiddenTags").Where(t => !card.HiddenTags.Contains(t))];
        }
        return card;
    }

    /// <summary>
    /// 엔진 한 번 + 변신 처리. 변신이 일어난 시드는 모르는 가정 8조합(TransformAssumption.All)을 같은 시드로 모두 돌린다.
    /// 조합끼리 승패가 갈리거나 하나라도 막히면 그 전투는 계산 불가로 본다(시드 단위, 엔진의 WinRange보다 엄격함).
    /// 갈리지 않으면 기본 조합 결과를 쓴다.
    /// </summary>
    private SimulationResult Sim(BattleData battle, int seed) => Sim(battle, seed, out _, out _);

    private SimulationResult Sim(BattleData battle, int seed, out double foeHealth) => Sim(battle, seed, out foeHealth, out _);

    /// <summary>Sim과 같고, 기본 조합 계산이 끝났을 때 상대 체력 비율(0~1)도 낸다(계산 불가면 NaN).</summary>
    private SimulationResult Sim(BattleData battle, int seed, out double foeHealth, out double myHealth)
    {
        foeHealth = double.NaN;
        myHealth = double.NaN;
        SimulationResult r;
        try
        {
            var engine = new Engine(battle, data.Cards, seed);
            r = engine.Run();
            foeHealth = Math.Clamp(engine.Opponent.V[Attr.Health] / Math.Max(1.0, engine.Opponent.V[Attr.HealthMax]), 0, 1);
            myHealth = Math.Clamp(engine.Player.V[Attr.Health] / Math.Max(1.0, engine.Player.V[Attr.HealthMax]), 0, 1);
        }
        catch (UnsupportedEffectException e)
        {
            r = new SimulationResult(Outcome.Unsupported, 0, e.Message);
        }
        if (!r.Transformed || r.Outcome == Outcome.Unsupported)
            return r;
        var wins = r.Outcome == Outcome.PlayerWins;
        var single = false;
        // 같은 시드에서 결과에 닿은 가정 칸(AssumptionReads)이 모두 같은 가정은 이미 돌린 결과를 그대로 쓴다(결과가 같아 판정도 같음).
        var done = new List<(TransformAssumption A, SimulationResult R)> { (TransformAssumption.Default, r) };
        SimulationResult Run(TransformAssumption a)
        {
            foreach (var (b, res) in done)
                if (a.SameOn(b, res.AssumptionReads))
                    return res;
            var fresh = Engine.Simulate(battle, data.Cards, seed, a);
            done.Add((a, fresh));
            return fresh;
        }
        foreach (var a in TransformAssumption.All)
        {
            var x = Run(a);
            if (x.Outcome == Outcome.Unsupported)
                return x;
            if ((x.Outcome == Outcome.PlayerWins) != wins)
                return new SimulationResult(Outcome.Unsupported, r.Frames, "변신 가정에 따라 승패가 갈림");
            // 물려받을 등급이 새 카드에 없을 때: 「가장 가까운 등급」(A, 위 결과)과 「그 등급을 가진 후보로 다시 뽑기」(B)를 모두 본다.
            if (x.TierRedraw)
            {
                var y = Run(a with { RedrawMissingTier = true });
                if (y.Outcome == Outcome.Unsupported)
                    return y;
                if ((y.Outcome == Outcome.PlayerWins) != wins)
                    return new SimulationResult(Outcome.Unsupported, r.Frames, "변신 가정에 따라 승패가 갈림");
            }
            else if (x.TierSingle)
                single = true;
        }
        // 바뀔 카드가 하나로 정해져 B가 성립하지 않는 경우(Virus·Blender 등)는 A 하나로 판정하고 따로 센다.
        if (single)
        {
            SingleTierFights.AddOrUpdate("등급 가정 하나", 1, (_, n) => n + 1);
            return r with { TierSingle = true };
        }
        return r with { TierSingle = false };
    }

    /// <summary>실제 전투를 막은 카드(그 카드 하나를 빼면 같은 이유로 막히지 않는 카드)와 이유별 횟수.</summary>
    public static readonly ConcurrentDictionary<string, int> BlockingCards = new();

    /// <summary>
    /// 막힌 실제 전투에서 카드를 하나씩 빼고 같은 시드로 다시 돌려, 빼면 같은 이유로 막히지 않는 카드를 찾는다(변신 조합 갈림이면 빼면 변신이 없어지는 카드).
    /// 판이 이미 끝난 뒤에만 돌아 판의 결정에는 영향이 없다. 이름 뒤 (나)/(상대)로 어느 쪽 카드인지 적는다.
    /// </summary>
    private List<string> Culprits(RunState s, Opponent o, int seed, string? reason)
    {
        var found = new List<string>();
        var split = reason == "변신 가정에 따라 승패가 갈림";
        try
        {
            var full = Build(s, o);
            foreach (var card in full.Cards.ToList())
            {
                var battle = Build(s, o);
                battle.Cards.RemoveAll(c => c.Id == card.Id && c.IsPlayer == card.IsPlayer);
                // 변신 조합 갈림은 거의 모든 카드가 승패에 닿으므로, 빼면 변신이 일어나지 않는 카드(변신을 일으키는 쪽)만 센다.
                var blocked = split
                    ? Engine.Simulate(battle, data.Cards, seed, TransformAssumption.All[0]).Transformed
                    : Sim(battle, seed) is { Outcome: Outcome.Unsupported } r && r.Reason == reason;
                if (!blocked)
                    found.Add($"{(string.IsNullOrEmpty(card.Name) ? card.Template : card.Name)}({(card.IsPlayer ? "나" : "상대")})");
            }
        }
        catch
        {
        }
        return found;
    }

    /// <summary>변신 등급을 가정 하나(A)로만 판정한 계산 수(앞보기 평가와 실제 전투를 합침).</summary>
    public static readonly ConcurrentDictionary<string, int> SingleTierFights = new();

    /// <summary>실제 전투에서 막은 이유(앞보기 평가는 따로 센다).</summary>
    public static readonly ConcurrentDictionary<string, int> FightReasons = new();

    /// <summary>엔진을 한 번 돌린다. Won=null이면 계산 불가이고 Reason에 막은 효과가 있다.</summary>
    public FightOutcome Once(RunState s, Opponent o, int seed)
    {
        SimulationResult r;
        try
        {
            r = Sim(Build(s, o), seed);
        }
        catch (Exception e)
        {
            var why = "예외 " + e.GetType().Name;
            Reasons.AddOrUpdate(why, 1, (_, n) => n + 1);
            return new(null, why);
        }
        if (r.Outcome == Outcome.Unsupported)
        {
            var why = r.Reason ?? "?";
            Reasons.AddOrUpdate(why, 1, (_, n) => n + 1);
            return new(null, why);
        }
        // 시간 초과는 패배로 본다(추정: 실제 게임은 모래폭풍으로 결국 끝남).
        return new(r.Outcome == Outcome.PlayerWins, r.Transformed && r.TierSingle ? "등급 가정 하나" : null);
    }

    /// <summary>실제 전투 중 양쪽 보드(내 손·스킬, 상대 카드)에 「N초 동안」(TCombatDuration) 효과가 든 카드가 있던 전투 수.</summary>
    public static int TimedFights;
    private static readonly ConcurrentDictionary<string, bool> _timed = new();
    private bool HasTimed(string template) =>
        _timed.GetOrAdd(template, t => data.HasCard(t) && data.Card(t).GetRawText().Contains("\"TCombatDuration\"", StringComparison.Ordinal));

    /// <summary>실제 전투. 계산 불가면 승패를 지어내지 않고 판단 불가를 돌려준다.</summary>
    public FightOutcome Fight(RunState s, Opponent o, Random rng)
    {
        Interlocked.Increment(ref _fights);
        if (s.Items.Where(i => i.Section == "Hand").Select(i => i.Template).Concat(s.Skills.Select(k => k.Template))
            .Concat(o.Cards?.Select(c => c.Template) ?? []).Any(HasTimed))
            Interlocked.Increment(ref TimedFights);
        var seed = rng.Next();
        var result = Once(s, o, seed);
        if (result.Won == null)
        {
            Interlocked.Increment(ref _unsupported);
            FightReasons.AddOrUpdate(result.Reason ?? "?", 1, (_, n) => n + 1);
            var culprits = Culprits(s, o, seed, result.Reason);
            foreach (var c in culprits)
                BlockingCards.AddOrUpdate($"{c} — {result.Reason}", 1, (_, n) => n + 1);
            if (culprits.Count > 0)
                return result with { Reason = $"{result.Reason} [막은 카드: {string.Join(", ", culprits)}]" };
        }
        return result;
    }

    /// <summary>진 전투 점수에 더하는 「상대에게 입힌 체력 비율」의 무게(RUNAI_MARGIN, 천분율, 기본 0). 0.7 미만만 받는다.</summary>
    public static readonly double MarginWeight = Math.Min(0.69, (int.TryParse(Environment.GetEnvironmentVariable("RUNAI_MARGIN"), out var m) ? m : 0) / 1000.0);

    /// <summary>
    /// 앞보기용 점수: 이기면 1, 지면 버틴 시간 비율의 0.3배(30초 = 0.3). 모두 지는 보드끼리도 비교되게 한다.
    /// 상대·시드 중 하나라도 계산 불가면 점수를 만들지 않는다(Score=null, Reason=막은 효과).
    /// </summary>
    public (double? Score, string? Reason) Evaluate(RunState s, IReadOnlyList<Opponent> opponents, int seeds, int baseSeed)
    {
        var d = EvaluateFull(s, opponents, seeds, baseSeed);
        return (d.Score, d.Reason);
    }

    /// <summary>
    /// Evaluate와 같은 전투로 낸 점수와 함께 승 비율, 이긴 전투의 내 남은 체력 비율 평균, 진 전투에서 상대에게 입힌 체력 비율 평균(없으면 NaN).
    /// 승률이 같은 후보끼리 가를 때만 쓴다(RUNAI_TIEBREAK).
    /// </summary>
    public EvalDetail EvaluateFull(RunState s, IReadOnlyList<Opponent> opponents, int seeds, int baseSeed)
    {
        double sum = 0, wins = 0, myHp = 0, foeDmg = 0;
        var total = 0;
        var losses = 0;
        for (var i = 0; i < opponents.Count; i++)
            for (var k = 0; k < seeds; k++)
            {
                SimulationResult r;
                double foe;
                try
                {
                    r = Sim(Build(s, opponents[i]), baseSeed + i * 7919 + k, out foe, out var mine);
                    if (r.Outcome == Outcome.PlayerWins && !double.IsNaN(mine))
                        myHp += mine;
                }
                catch (Exception e)
                {
                    return new EvalDetail(null, "예외 " + e.GetType().Name);
                }
                if (r.Outcome == Outcome.Unsupported)
                    return new EvalDetail(null, r.Reason ?? "?");
                total++;
                if (r.Outcome == Outcome.PlayerWins)
                    wins++;
                else
                {
                    losses++;
                    foeDmg += double.IsNaN(foe) ? 0 : 1 - foe;
                }
                // 진 전투: 버틴 시간 × 0.3에 MarginWeight × (상대에게 입힌 체력 비율)을 더한다. 진 전투 점수는 0.3 + MarginWeight < 1로 이긴 전투(1)를 넘지 않는다.
                sum += r.Outcome == Outcome.PlayerWins ? 1
                    : 0.3 * Math.Min(1.0, r.Frames / 600.0) + (MarginWeight > 0 && !double.IsNaN(foe) ? MarginWeight * (1 - foe) : 0);
            }
        return total == 0 ? new EvalDetail(null, "상대 없음")
            : new EvalDetail(sum / total, null, wins / total, wins > 0 ? myHp / wins : double.NaN, losses > 0 ? foeDmg / losses : double.NaN);
    }

    /// <summary>
    /// 진단용: 상대·시드마다 기본 변신 가정 하나로 돌려 승 비율, 앞보기 점수(이기면 1, 지면 버틴 시간 × 0.3),
    /// 끝날 때 체력 차이(내 체력/최대 − 상대 체력/최대, −1~1)의 평균을 낸다. 계산 불가 전투는 빼고 센다.
    /// </summary>
    public (double Win, double Score, double Margin, int N) Margin(RunState s, IReadOnlyList<Opponent> opponents, int seeds, int baseSeed)
    {
        double win = 0, score = 0, margin = 0;
        var n = 0;
        for (var i = 0; i < opponents.Count; i++)
            for (var k = 0; k < seeds; k++)
            {
                try
                {
                    var e = new Engine(Build(s, opponents[i]), data.Cards, baseSeed + i * 7919 + k);
                    var r = e.Run();
                    if (r.Outcome == Outcome.Unsupported)
                        continue;
                    double Ratio(CombatSim.Core.Player p) => Math.Max(0, p.V[Attr.Health]) / Math.Max(1.0, p.V[Attr.HealthMax]);
                    var won = r.Outcome == Outcome.PlayerWins;
                    win += won ? 1 : 0;
                    score += won ? 1 : 0.3 * Math.Min(1.0, r.Frames / 600.0);
                    margin += Ratio(e.Player) - Ratio(e.Opponent);
                    n++;
                }
                catch
                {
                }
            }
        return n == 0 ? (double.NaN, double.NaN, double.NaN, 0) : (win / n, score / n, margin / n, n);
    }

    /// <summary>
    /// 현재 보드 승률: 상대 여럿 × 시드 여럿의 승 비율과 95% 구간(상대 단위 부트스트랩).
    /// 계산 불가 전투가 하나라도 있으면 승률을 만들지 않고 막은 이유와 비율만 낸다.
    /// </summary>
    public WinEstimate WinRate(RunState s, IReadOnlyList<Opponent> opponents, int seeds, int baseSeed)
    {
        var perOpponent = new List<double>();
        int blocked = 0, total = 0;
        string? reason = null;
        for (var i = 0; i < opponents.Count; i++)
        {
            int wins = 0, n = 0;
            for (var k = 0; k < seeds; k++)
            {
                total++;
                var r = Once(s, opponents[i], baseSeed + i * 7919 + k);
                if (r.Won is not { } won)
                {
                    blocked++;
                    reason ??= r.Reason;
                    continue;
                }
                n++;
                wins += won ? 1 : 0;
            }
            if (n == seeds)
                perOpponent.Add((double)wins / n);
        }
        if (blocked > 0 || perOpponent.Count == 0)
            return new WinEstimate(null, null, null, opponents.Count, seeds, (double)blocked / Math.Max(1, total), reason);
        var mean = perOpponent.Average();
        var rng = new Random(baseSeed);
        var boots = new double[2000];
        for (var b = 0; b < boots.Length; b++)
        {
            double sum = 0;
            for (var j = 0; j < perOpponent.Count; j++)
                sum += perOpponent[rng.Next(perOpponent.Count)];
            boots[b] = sum / perOpponent.Count;
        }
        Array.Sort(boots);
        return new WinEstimate(mean, boots[49], boots[1949], opponents.Count, seeds, 0, null);
    }
}

/// <summary>현재 보드 승률 추정. Mean이 null이면 판단 불가.</summary>
public sealed record WinEstimate(double? Mean, double? Low, double? High, int Opponents, int Seeds, double Blocked, string? Reason)
{
    public override string ToString() => Mean is { } m
        ? $"{m:P0}({Low:P0}~{High:P0}, 상대 {Opponents}×{Seeds})"
        : $"판단 불가({Reason}, 막힘 {Blocked:P0})";
}

/// <summary>앞보기 평가 하나: 점수(막히면 null)와 승 비율·이긴 전투 남은 체력·진 전투 입힌 피해.</summary>
public sealed record EvalDetail(double? Score, string? Reason, double Win = double.NaN, double MyHp = double.NaN, double FoeDmg = double.NaN);
