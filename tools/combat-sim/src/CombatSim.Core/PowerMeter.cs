using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CombatSim.Core;

/// <summary>
/// 그날 기준 상대의 세기. 공격력·방어력·방해력 계산에 쓰는 허수아비를 정한다.
/// </summary>
/// <param name="Day">날짜.</param>
/// <param name="OpponentHealth">공격력 계산의 허수아비 체력(그날 기록 상대 최대 체력 중앙값).</param>
/// <param name="PressureCurve">방어력 계산에서 허수아비가 주는 누적 피해(초 0..N). 그날 기록 상대의 누적 피해 중앙값 곡선.</param>
/// <param name="DummyCards">방해력 계산의 허수아비 카드 수.</param>
/// <param name="DummyCooldownMs">허수아비 카드 쿨다운.</param>
/// <param name="Basis">이 값을 어디서 정했는지(사람이 읽는 말).</param>
public sealed record PowerPressure(int Day, int OpponentHealth, double[] PressureCurve, int DummyCards, int DummyCooldownMs, string Basis);

/// <summary>힘 재기 결과. 시간은 초, 양은 체력 수치.</summary>
public sealed class PowerResult
{
    /// <summary>초별 누적 피해(0..Seconds) 평균: 전체, 직접, 화상, 독.</summary>
    public double[] Damage { get; init; } = [];
    public double[] Direct { get; init; } = [];
    public double[] Burn { get; init; } = [];
    public double[] Poison { get; init; } = [];
    /// <summary>허수아비 체력(그날 상대)을 다 깎는 데 걸린 시간. 30초 뒤는 마지막 10초 속도로 늘려 잡는다.</summary>
    public double KillSeconds { get; init; }
    /// <summary>정해진 세기로 때리는 허수아비를 상대로 버틴 시간.</summary>
    public double SurviveSeconds { get; init; }
    /// <summary>방어가 전혀 없는 같은 체력 보드가 버티는 시간.</summary>
    public double SurviveNoDefense { get; init; }
    /// <summary>버티는 동안 방어막이 막은 양, 회복, 재생(평균).</summary>
    public double Shielded { get; init; }
    public double Healed { get; init; }
    public double Regenerated { get; init; }
    /// <summary>30초(모래폭풍 시작) 시점 남은 체력 ÷ 시작 체력(평균, 0..1). 그 전에 쓰러지면 0. 실제 전투 길이 안에서 본 방어력.</summary>
    public double Health30 { get; init; }
    /// <summary>허수아비 카드 발동이 줄어든 비율(0..1)과 그 안에서 감속·빙결·파괴·그 밖 몫(합 = FireReduction).</summary>
    public double FireReduction { get; init; }
    public double BySlow { get; init; }
    public double ByFreeze { get; init; }
    public double ByDestroy { get; init; }
    public double ByOther { get; init; }
    /// <summary>15~20초 초당 피해 ÷ 앞 5초 초당 피해. 1보다 크면 오래 갈수록 강한 보드.</summary>
    public double Growth { get; init; }
    /// <summary>가상 판 AI용 매끄러운 값: log2(버틴 시간 ÷ 쓰러뜨리는 시간). 0보다 크면 그날 기준 상대보다 앞선다.</summary>
    public double Edge => Math.Log2(Math.Max(0.1, SurviveSeconds) / Math.Max(0.1, KillSeconds));
    /// <summary>계산이 정확하지 않은 카드(「N초 동안」 효과 등) 이름.</summary>
    public List<string> Approximate { get; init; } = [];
    /// <summary>계산 불가면 그 이유. 이때 다른 값은 비어 있다.</summary>
    public string? Error { get; init; }
    public double Milliseconds { get; set; }
}

/// <summary>카드 하나를 뺐을 때 줄어든 값.</summary>
public sealed record PowerContribution(string Id, string Name, string Template, string Type,
    Paired Damage20, Paired Health30, Paired Survive60, Paired FireReduction, string? Error, Paired? SurviveTop = null);

/// <summary>시드별 짝 차이(뺀 보드 − 원래 보드)의 평균과 99.9% 구간(t). 한 화면에서 카드 17장 × 세 값을 함께 가르므로 넓게 잡는다. Known은 구간이 0을 지나지 않을 때 참.</summary>
public sealed record Paired(double Mean, double Low, double High, int N, bool AllZero = false)
{
    public static readonly Paired Empty = new(double.NaN, double.NaN, double.NaN, 0);
    public bool Known => N > 1 && (Low > 0 || High < 0);
    private static readonly double[] T9995 = [636.6, 31.6, 12.92, 8.61, 6.869, 5.959, 5.408, 5.041, 4.781, 4.587, 4.437, 4.318, 4.221, 4.140, 4.073, 4.015, 3.965, 3.922, 3.883, 3.850, 3.819, 3.792, 3.768, 3.745, 3.725, 3.707, 3.690, 3.674, 3.659];
    public static Paired Of(List<double> d)
    {
        var n = d.Count;
        if (n < 2)
            return new(n == 1 ? d[0] : double.NaN, double.NaN, double.NaN, n);
        var m = d.Average();
        var sd = Math.Sqrt(d.Sum(x => (x - m) * (x - m)) / (n - 1));
        var h = T9995[Math.Min(n - 2, T9995.Length - 1)] * sd / Math.Sqrt(n);
        return new(m, m - h, m + h, n, d.All(x => x == 0));
    }
}

/// <summary>
/// 내 보드 힘 재기(게임 밖 전용): 보드 하나를 허수아비 세 가지와 싸우게 해서 공격력·방어력·방해력을 사람이 아는 단위로 잰다.
/// - 공격력: 쓰러지지 않고 행동하지 않는 허수아비(체력 = 그날 상대). 초별 누적 피해(직접·화상·독)와 쓰러뜨리는 시간.
/// - 방어력: 그날 기록 상대의 누적 피해 중앙값 곡선대로 나를 때리는 허수아비. 버틴 시간, 막은 양, 방어 없는 보드와 차이.
/// - 방해력: 효과 없는 카드만 든 허수아비. 그 카드 발동이 몇 % 줄었나, 감속·빙결·파괴·그 밖으로 나눔.
/// 보드는 기본값 보드(<see cref="BaseBoard"/>, AttrsAreBase)로 받는다. 기록 전투는 <see cref="FromBattle"/>으로 만든다.
/// 게임 모드에 연결하지 않는다(정책: 전투 결과 계산 금지). 진행 중인 판은 읽지 않는다.
/// </summary>
public sealed class PowerMeter
{
    public const string DummyTemplate = "__power_dummy";
    /// <summary>능력·오라가 모두 빈 스킬. 스킬 기여를 잴 때 스킬을 없애지 않고 이것으로 바꿔 자리와 난수 차례를 지킨다.</summary>
    public const string BlankSkillTemplate = "__power_blank_skill";
    private const int Fps = 20;
    private readonly JsonDocument _cards;
    private readonly HashSet<string> _approxTemplates;

    /// <summary>카드 자료에 허수아비 카드 정의(효과 없음)를 더해 둔다. 카드 자료마다 한 번 만든다.</summary>
    public PowerMeter(JsonElement cards)
    {
        var node = JsonNode.Parse(cards.GetRawText())!.AsObject();
        // 이름이 「[」로 시작하면 엔진이 변신·생성 후보에서 뺀다(허수아비 카드가 후보에 끼지 않게).
        node[DummyTemplate] = JsonNode.Parse("{\"Type\":\"Item\",\"InternalName\":\"[power dummy]\",\"Size\":\"Small\",\"Tags\":[],\"HiddenTags\":[],\"Heroes\":[],\"Tiers\":{\"Bronze\":{\"AbilityIds\":[],\"AuraIds\":[],\"Attributes\":{}}},\"Abilities\":{},\"Auras\":{}}");
        var tiers = string.Join(",", new[] { "Bronze", "Silver", "Gold", "Diamond", "Legendary" }.Select(t => $"\"{t}\":{{\"AbilityIds\":[],\"AuraIds\":[],\"Attributes\":{{}}}}"));
        node[BlankSkillTemplate] = JsonNode.Parse("{\"Type\":\"Skill\",\"InternalName\":\"[power blank skill]\",\"Size\":\"Medium\",\"Tags\":[],\"HiddenTags\":[],\"Heroes\":[],\"Tiers\":{" + tiers + "},\"Abilities\":{},\"Auras\":{}}");
        _cards = JsonDocument.Parse(node.ToJsonString());
        _approxTemplates = [.. _cards.RootElement.EnumerateObject()
            .Where(p => p.Value.ValueKind == JsonValueKind.Object && p.Value.GetRawText().Contains("\"TCombatDuration\""))
            .Select(p => p.Name)];
    }

    public JsonElement Cards => _cards.RootElement;

    /// <summary>기록 전투에서 한쪽 보드를 기본값 보드로 떼어 낸다(그쪽이 Player 자리). 오라는 원래 보드에서 구한 기본값 기준.</summary>
    public static BattleData FromBattle(BattleData battle, JsonElement cards, bool playerSide)
    {
        var based = BaseBoard.From(battle, cards);
        var mine = playerSide ? based.Player : based.Opponent;
        return new BattleData
        {
            Id = battle.Id, Day = battle.Day, RecordedAtMs = battle.RecordedAtMs,
            PlayerHero = playerSide ? battle.PlayerHero : battle.OpponentHero,
            Player = new Dictionary<string, int>(mine), PlayerAttrsAreBase = true,
            Cards = [.. based.Cards.Where(c => c.IsPlayer == playerSide).Select(c => CopyCard(c, true))],
        };
    }

    private static CardData Blank(CardData c)
    {
        var copy = CopyCard(c, true);
        copy.Template = BlankSkillTemplate;
        copy.Name = "[blank]";
        copy.Enchant = null;
        copy.Tags = [];
        copy.HiddenTags = [];
        copy.Attrs = [];
        return copy;
    }

    private static CardData CopyCard(CardData c, bool player) => new()
    {
        Id = c.Id, Template = c.Template, Name = c.Name, Type = c.Type, IsPlayer = player, Section = c.Section,
        Socket = c.Socket, Size = c.Size, Tier = c.Tier, Enchant = c.Enchant, Tags = [.. c.Tags],
        HiddenTags = [.. c.HiddenTags], Heroes = [.. c.Heroes], Attrs = new Dictionary<string, int>(c.Attrs), AttrsAreBase = c.AttrsAreBase,
    };

    private static Dictionary<string, int> DummyPlayer(int health) => new()
    {
        ["Health"] = health, ["HealthMax"] = health, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000,
    };

    /// <summary>보드(내 쪽이 Player 자리) 하나를 잰다. runs는 시드 수.</summary>
    public PowerResult Measure(BattleData board, PowerPressure p, int runs = 30, int seconds = 30, int seed0 = 1)
    {
        var watch = Stopwatch.StartNew();
        var approx = board.Cards.Where(c => _approxTemplates.Contains(c.Template)).Select(c => c.Name).Distinct().ToList();
        try
        {
            var attack = Attack(board, p, runs, seconds, seed0);
            var defense = Defense(board, p, runs, seed0);
            var disrupt = Disrupt(board, p, runs, 20, seed0);
            var dps5 = attack.Total[5] / 5;
            var dps20 = (attack.Total[20] - attack.Total[15]) / 5;
            return new PowerResult
            {
                Damage = attack.Total, Direct = attack.Direct, Burn = attack.Burn, Poison = attack.Poison,
                KillSeconds = attack.Kill,
                SurviveSeconds = defense.Survive, SurviveNoDefense = defense.NoDefense,
                Shielded = defense.Shielded, Healed = defense.Healed, Regenerated = defense.Regen, Health30 = defense.Health30,
                FireReduction = disrupt.Total, BySlow = disrupt.Slow, ByFreeze = disrupt.Freeze, ByDestroy = disrupt.Destroy, ByOther = disrupt.Other,
                Growth = dps5 > 0 ? dps20 / dps5 : (dps20 > 0 ? double.PositiveInfinity : 0),
                Approximate = approx,
                Milliseconds = watch.Elapsed.TotalMilliseconds,
            };
        }
        catch (UnsupportedEffectException e)
        {
            return new PowerResult { Error = e.Message, Approximate = approx, Milliseconds = watch.Elapsed.TotalMilliseconds };
        }
    }

    /// <summary>
    /// 카드(아이템·스킬)를 하나씩 빼고 다시 잰다. 기본값 보드 위에서 빼므로 그 카드의 오라도 같이 빠진다.
    /// 카드를 빼면 난수 차례가 바뀌어 잡음이 생기므로, 같은 시드끼리 짝을 지어 (뺀 보드 − 원래 보드)의 평균과 99.9% 구간을 낸다.
    /// 구간이 0을 지나면 「차이를 알 수 없음」이다.
    /// </summary>
    public List<PowerContribution> Contributions(BattleData board, PowerPressure p, int runs = 15, PowerPressure? hard = null)
    {
        var full = Enumerable.Range(1, runs).Select(k => Measure(board, p, 1, seed0: k)).ToList();
        var fullHard = hard == null ? null : Enumerable.Range(1, runs).Select(k => Measure(board, hard, 1, seed0: k).SurviveSeconds).ToList();
        var list = new List<PowerContribution>();
        foreach (var card in board.Cards.Where(c => c.Section != "Stash" && (c.Type is "Item" or "Skill")))
        {
            var less = new BattleData
            {
                Id = board.Id, Day = board.Day, RecordedAtMs = board.RecordedAtMs, PlayerHero = board.PlayerHero,
                Player = new Dictionary<string, int>(board.Player), PlayerAttrsAreBase = board.PlayerAttrsAreBase,
                // 스킬은 빈 스킬로 바꿔 자리와 난수 차례를 지키고, 아이템은 뺀다(아이템은 자리가 보드 모양을 바꾼다).
                Cards = card.Type == "Skill"
                    ? [.. board.Cards.Select(c => c == card ? Blank(c) : CopyCard(c, true))]
                    : [.. board.Cards.Where(c => c != card).Select(c => CopyCard(c, true))],
            };
            var rs = Enumerable.Range(1, runs).Select(k => Measure(less, p, 1, seed0: k)).ToList();
            Paired? top = null;
            if (hard != null && fullHard != null)
                top = Paired.Of(Enumerable.Range(1, runs).Select(k => Measure(less, hard, 1, seed0: k).SurviveSeconds).Zip(fullHard, (a, b) => a - b).ToList());
            var error = rs.Concat(full).FirstOrDefault(r => r.Error != null)?.Error;
            if (error != null)
            {
                list.Add(new PowerContribution(card.Id, card.Name, card.Template, card.Type, Paired.Empty, Paired.Empty, Paired.Empty, Paired.Empty, error));
                continue;
            }
            Paired Diff(Func<PowerResult, double> f) => Paired.Of(rs.Zip(full, (a, b) => f(a) - f(b)).ToList());
            list.Add(new PowerContribution(card.Id, card.Name, card.Template, card.Type,
                Diff(r => r.Damage[Math.Min(20, r.Damage.Length - 1)]), Diff(r => r.Health30), Diff(r => Math.Min(r.SurviveSeconds, 60)), Diff(r => r.FireReduction), null, top));
        }
        return list;
    }

    private sealed record AttackCurves(double[] Total, double[] Direct, double[] Burn, double[] Poison, double Kill);

    private BattleData Versus(BattleData board, Dictionary<string, int> foe, IEnumerable<CardData> foeCards) => new()
    {
        Id = board.Id, Day = board.Day, RecordedAtMs = board.RecordedAtMs, PlayerHero = board.PlayerHero,
        Player = new Dictionary<string, int>(board.Player), PlayerAttrsAreBase = board.PlayerAttrsAreBase,
        Opponent = foe, OpponentAttrsAreBase = true,
        Cards = [.. board.Cards.Select(c => CopyCard(c, true)), .. foeCards],
    };

    private AttackCurves Attack(BattleData board, PowerPressure p, int runs, int seconds, int seed0)
    {
        double[] total = new double[seconds + 1], direct = new double[seconds + 1], burn = new double[seconds + 1], poison = new double[seconds + 1];
        var kills = new List<double>();
        var battle = Versus(board, DummyPlayer(p.OpponentHealth), []);
        for (var run = 0; run < runs; run++)
        {
            double d = 0, b = 0, po = 0;
            var curve = new double[seconds + 1];
            var parts = new double[3, seconds + 1];
            double? kill = null;
            var engine = new Engine(battle, Cards, run + seed0)
            {
                OpponentImmortal = true,
                Measured = (pl, kind, amount) =>
                {
                    if (pl.IsPlayer)
                        return;
                    if (kind == "direct") d += amount;
                    else if (kind == "burn") b += amount;
                    else if (kind == "poison") po += amount;
                },
                FrameEnded = e =>
                {
                    var dealt = d - e.SandstormDamage + b + po;
                    if (kill == null && dealt >= p.OpponentHealth)
                        kill = (e.Frame + 1) / (double)Fps;
                    if ((e.Frame + 1) % Fps != 0)
                        return;
                    var s = (e.Frame + 1) / Fps;
                    curve[s] = dealt;
                    (parts[0, s], parts[1, s], parts[2, s]) = (d - e.SandstormDamage, b, po);
                    if (s >= seconds)
                        throw new Stop();
                },
            };
            try
            {
                var result = engine.Run();
                if (result.Outcome == Outcome.Unsupported)
                    throw new UnsupportedEffectException(result.Reason ?? "계산 불가");
            }
            catch (Stop)
            {
            }
            // 내가 먼저 쓰러져 끝난 경우 마지막 값을 이어 쓴다.
            for (var s = 1; s <= seconds; s++)
                if (curve[s] < curve[s - 1])
                {
                    curve[s] = curve[s - 1];
                    for (var k = 0; k < 3; k++)
                        parts[k, s] = parts[k, s - 1];
                }
            for (var s = 0; s <= seconds; s++)
            {
                total[s] += curve[s] / runs;
                direct[s] += parts[0, s] / runs;
                burn[s] += parts[1, s] / runs;
                poison[s] += parts[2, s] / runs;
            }
            if (kill == null)
            {
                var rate = (curve[seconds] - curve[Math.Max(0, seconds - 10)]) / 10;
                kill = rate > 0 ? seconds + (p.OpponentHealth - curve[seconds]) / rate : 999;
            }
            kills.Add(Math.Min(999, kill.Value));
        }
        kills.Sort();
        return new AttackCurves(total, direct, burn, poison, kills[kills.Count / 2]);
    }

    /// <summary>곡선의 t초 값(사이는 직선, 끝 뒤는 마지막 5초 기울기로 늘림).</summary>
    public static double CurveAt(double[] curve, double t)
    {
        var n = curve.Length - 1;
        if (t <= 0)
            return 0;
        if (t >= n)
            return curve[n] + (t - n) * Math.Max(0, (curve[n] - curve[Math.Max(0, n - 5)]) / Math.Min(5, n));
        var i = (int)t;
        return curve[i] + (t - i) * (curve[i + 1] - curve[i]);
    }

    private sealed record DefenseValues(double Survive, double NoDefense, double Shielded, double Healed, double Regen, double Health30);

    private DefenseValues Defense(BattleData board, PowerPressure p, int runs, int seed0)
    {
        const int limit = 120;
        var battle = Versus(board, DummyPlayer(1_000_000), []);
        var survive = new List<double>();
        double shielded = 0, healed = 0, regen = 0, startHealth = 0, health30 = 0;
        for (var run = 0; run < runs; run++)
        {
            double sh = 0, he = 0, re = 0, dealt = 0, died = limit;
            var engine = new Engine(battle, Cards, run + seed0)
            {
                OpponentImmortal = true,
                Measured = (pl, kind, amount) =>
                {
                    if (!pl.IsPlayer)
                        return;
                    if (kind == "absorbed") sh += amount;
                    else if (kind == "heal") he += amount;
                    else if (kind == "regen") re += amount;
                },
                FrameEnded = e =>
                {
                    if (e.Frame == 0)
                        startHealth = e.Player.V[Attr.Health];
                    var t = (e.Frame + 1) / (double)Fps;
                    if (e.Frame + 1 == 30 * Fps)
                        health30 += Math.Max(0, e.Player.V[Attr.Health]) / Math.Max(1.0, startHealth) / runs;
                    var due = CurveAt(p.PressureCurve, t);
                    var hit = (int)Math.Floor(due - dealt);
                    if (hit > 0)
                    {
                        dealt += hit;
                        e.DealDamage(e.Player, hit);
                    }
                    if (e.Player.V[Attr.Health] <= 0)
                    {
                        died = t;
                        throw new Stop();
                    }
                    if (t >= limit)
                        throw new Stop();
                },
            };
            try
            {
                var result = engine.Run();
                if (result.Outcome == Outcome.Unsupported)
                    throw new UnsupportedEffectException(result.Reason ?? "계산 불가");
                if (result.Outcome != Outcome.Unsupported && died == limit)
                    died = result.Frames / (double)Fps;
            }
            catch (Stop)
            {
            }
            survive.Add(died);
            (shielded, healed, regen) = (shielded + sh / runs, healed + he / runs, regen + re / runs);
        }
        survive.Sort();
        // 방어 없는 같은 체력 보드: 곡선이 시작 체력에 닿는 시간.
        double lo = 0, hi = limit;
        for (var i = 0; i < 40; i++)
        {
            var mid = (lo + hi) / 2;
            if (CurveAt(p.PressureCurve, mid) >= startHealth) hi = mid; else lo = mid;
        }
        return new DefenseValues(survive[survive.Count / 2], hi, shielded, healed, regen, health30);
    }

    private sealed record DisruptValues(double Total, double Slow, double Freeze, double Destroy, double Other);

    /// <summary>허수아비 카드 구성: 작은 카드와 중간 카드를 번갈아, 모두 같은 쿨다운, 효과 없음.</summary>
    public static List<CardData> DummyCardsFor(PowerPressure p)
    {
        var list = new List<CardData>();
        var socket = 0;
        for (var i = 0; i < p.DummyCards && socket < 10; i++)
        {
            var size = i % 2 == 0 ? "Small" : "Medium";
            var width = size == "Small" ? 1 : 2;
            if (socket + width > 10)
                break;
            list.Add(new CardData
            {
                Id = $"dummy{i}", Template = DummyTemplate, Name = "허수아비 카드", Type = "Item", IsPlayer = false, Socket = socket, Size = size,
                Attrs = new() { ["CooldownMax"] = p.DummyCooldownMs, ["Cooldown"] = p.DummyCooldownMs, ["Multicast"] = 1 }, AttrsAreBase = true,
            });
            socket += width;
        }
        return list;
    }

    private DisruptValues Disrupt(BattleData board, PowerPressure p, int runs, int seconds, int seed0)
    {
        var dummies = DummyCardsFor(p);
        if (dummies.Count == 0)
            return new DisruptValues(0, 0, 0, 0, 0);
        double Fires(BattleData b, int seed, double[]? lost)
        {
            var fires = 0;
            var engine = new Engine(b, Cards, seed)
            {
                OpponentImmortal = true,
                Observed = ev =>
                {
                    if (ev.Kind == "CardFired" && ev.Source is { Owner.IsPlayer: false })
                        fires++;
                },
                FrameEnded = e =>
                {
                    if (lost != null)
                        foreach (var c in e.AllCards.Where(c => !c.Owner.IsPlayer))
                        {
                            // 잃은 프레임을 「발동 몇 번 분량」으로: 파괴 1, 빙결 1, 감속 0.5(감속은 시간이 절반 속도로 감).
                            var share = 1.0 / Math.Max(1, c.V[Attr.CooldownMax] / 50.0);
                            if (!c.Alive) lost[2] += share;
                            else if (c.V[Attr.Freeze] > 0) lost[1] += share;
                            else if (c.V[Attr.Slow] > 0) lost[0] += share * 0.5;
                        }
                    if (e.Frame + 1 >= seconds * Fps)
                        throw new Stop();
                },
            };
            try
            {
                var result = engine.Run();
                if (result.Outcome == Outcome.Unsupported)
                    throw new UnsupportedEffectException(result.Reason ?? "계산 불가");
            }
            catch (Stop)
            {
            }
            return fires;
        }
        var foe = DummyPlayer(1_000_000);
        var alone = new BattleData
        {
            Id = board.Id, Day = board.Day, Player = DummyPlayer(1_000_000), PlayerAttrsAreBase = true,
            Opponent = new(foe), OpponentAttrsAreBase = true, Cards = [.. dummies.Select(c => CopyCard(c, false))],
        };
        double baseline = 0, with = 0;
        var lostSum = new double[3];
        for (var run = 0; run < runs; run++)
        {
            baseline += Fires(alone, run + seed0, null);
            with += Fires(Versus(board, new(foe), dummies.Select(c => CopyCard(c, false))), run + seed0, lostSum);
        }
        if (baseline <= 0)
            return new DisruptValues(0, 0, 0, 0, 0);
        var total = Math.Max(0, 1 - with / baseline);
        var parts = lostSum.Select(x => x / baseline).ToArray();
        var named = parts.Sum();
        // 나눈 몫의 합이 실제로 준 비율보다 크면 비율대로 줄인다.
        if (named > total && named > 0)
            parts = [.. parts.Select(x => x * total / named)];
        return new DisruptValues(total, parts[0], parts[1], parts[2], Math.Max(0, total - parts.Sum()));
    }

    private sealed class Stop : Exception;
}
