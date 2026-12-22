namespace RunAi;

/// <summary>
/// 규칙과 가상 전투를 이용한 짧은 앞보기 AI.
/// 판 가치 V = 그날 근처 앞보기용 상대들과 싸운 점수(승 1, 패는 버틴 시간 비율×0.3) + 골드·레벨 작은 가산.
/// 상점·보상은 한 수 앞(사면 V가 얼마나 바뀌나), 만남 고르기는 그 만남을 해 보고 이어지는 상점·보상을
/// 같은 방식으로 끝까지 고른 뒤의 V를 2번 평균한다. AI는 실제로 싸울 상대를 보지 않는다(Pool은 앞보기용 상대만). 계산 불가면 숫자를 만들지 않고 판단 불가로 둔다.
/// </summary>
public sealed class LookaheadAgent(Rules rules, EngineFighter fighter, TenWinStats stats) : IAgent
{
    public static OpponentPool Pool = new([]);

    public int Opponents { get; init; } = Knob("RUNAI_OPPONENTS", 4);
    public int Seeds { get; init; } = Knob("RUNAI_SEEDS", 2);
    public int Rollouts { get; init; } = Knob("RUNAI_ROLLOUTS", 2);
    public double FitWeight { get; init; } = Knob("RUNAI_FIT_PCT", 3) / 100.0;
    public double GoldWeight { get; init; } = Knob("RUNAI_GOLD_PERMILLE", 3) / 1000.0;
    public bool SellBlocked { get; init; } = Knob("RUNAI_SELL_BLOCKED", 0) == 1;

    /// <summary>개발용 조정 손잡이. 시험용 측정은 기본값(코드에 적힌 값)으로만 한다.</summary>
    private static int Knob(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var v) ? v : fallback;

    public string Name => "ai" + Environment.GetEnvironmentVariable("RUNAI_TAG");

    private readonly Dictionary<string, (double? Score, string? Reason)> _cache = [];
    private int _rerolls;
    private string _shopKey = "";

    /// <summary>판단할 수 없을 때 돌려주는 행동. Runner가 그 판을 판단 불가로 끝낸다.</summary>
    public static readonly GameAction Undecided = new("Undecided");

    public (GameAction, string) Choose(RunState s, IReadOnlyList<GameAction> legal, Random rng)
    {
        if (_cache.Count > 20000)
            _cache.Clear();
        var key = $"{s.Day}/{s.Hour}/{s.Encounter}";
        if (key != _shopKey)
        {
            _shopKey = key;
            _rerolls = 0;
        }
        // 정리: 손에 빈 칸이 있으면 보관함 아이템을 꺼낸다.
        if (legal.FirstOrDefault(a => a.Kind == "Unstash") is { } unstash)
            return (unstash, $"손에 빈 칸이 있어 보관함의 {s.Items[unstash.Index].Name}을 꺼냄");
        // 비교 실험용(기본 꺼짐): 엔진이 계산 못 하는 보드면 계산 가능해지는 손 아이템을 판다. 실제 실력과 무관한 엔진 사정이라 기본값으로 쓰지 않는다.
        if (SellBlocked && s.Phase == Phase.Choice && Evaluate(s, Opponents, Seeds).Value == null)
        {
            var sell = legal.Where(a => a.Kind == "Sell" && s.Items[a.Index].Section == "Hand")
                .Select(a => { var c = s.Clone(); rules.Apply(c, a, NoFight.Instance, new Random(1)); return (a, v: Evaluate(c, Opponents, Seeds).Value); })
                .Where(x => x.v != null).OrderByDescending(x => x.v).FirstOrDefault();
            if (sell.a != null)
                return (sell.a, $"[계산 불가 회피] {s.Items[sell.a.Index].Name}을 팔아 보드를 계산 가능하게 함");
        }
        return s.Phase switch
        {
            Phase.Choice => ChooseEncounter(s, legal, rng),
            _ => ChooseTake(s, legal, rng, Opponents, Seeds),
        };
    }

    /// <summary>판 가치. 계산 불가면 Value=null(숫자를 만들지 않음)과 막은 효과. 같은 보드는 캐시한다.</summary>
    public (double? Value, string? Reason) Evaluate(RunState s, int opponents, int seeds)
    {
        var board = string.Join(",", s.Items.Where(i => i.Section == "Hand").OrderBy(i => i.Socket).Select(i => $"{i.Template[..8]}{i.Tier}@{i.Socket}"))
            + "|" + string.Join(",", s.Skills.Select(i => $"{i.Template[..8]}{i.Tier}").Order()) + $"|{s.HealthMax}|{s.Day}|{opponents}x{seeds}";
        if (!_cache.TryGetValue(board, out var detail))
        {
            detail = fighter.Evaluate(s, Pool.NearDay(s.Day, opponents), seeds, 1000 + s.Day);
            _cache[board] = detail;
        }
        if (detail.Score is not { } score)
            return (null, detail.Reason);
        var stashValue = s.Items.Where(i => i.Section == "Stash").Sum(i => (i.Tier + 1) * i.Size) * 0.002;
        return (score + s.Gold * GoldWeight + s.Level * 0.01 + stashValue + s.Pending.Count * 0.02, null);
    }

    private (GameAction, string) ChooseTake(RunState s, IReadOnlyList<GameAction> legal, Random rng, int opponents, int seeds)
    {
        var (baseValue, baseWhy) = Evaluate(s, opponents, seeds);
        var owned = s.Items.Select(i => i.Template).ToList();
        GameAction? best = null;
        var bestValue = double.NegativeInfinity;
        var blocked = new List<string>();
        var takes = legal.Where(a => a.Kind is "Buy" or "Pick").ToList();
        foreach (var a in takes)
        {
            var clone = s.Clone();
            var offer = s.Offers[a.Index];
            rules.Apply(clone, a, NoFight.Instance, new Random(rng.Next()));
            var (v, why) = Evaluate(clone, opponents, seeds);
            if (v is not { } value)
            {
                blocked.Add($"{offer.Name} 판단 불가({why})");
                continue;
            }
            value += FitWeight * stats.Fit(s.Hero, owned, offer.Template);
            if (value > bestValue)
                (best, bestValue) = (a, value);
        }
        var exit = legal.FirstOrDefault(a => a.Kind == "Exit");
        var note = blocked.Count > 0 ? $" / {string.Join(", ", blocked)}" : "";
        // 고를 것이 하나뿐이면 판단할 필요가 없다.
        if (takes.Count == 0 && exit != null)
            return (exit, "살 수 있는 것이 없음");
        if (baseValue is not { } bv)
        {
            // 지금 보드를 잴 수 없으면 「안 사고 나가기」와 비교할 수 없다. 잴 수 있는 후보가 있을 때만 그중 최선을 고른다.
            if (best != null)
                return (best, $"{s.Offers[best.Index].Name}: 지금 보드 판단 불가({baseWhy}), 잴 수 있는 후보 중 최선 {bestValue:F3}{note}");
            if (exit == null && takes.Count == 1)
                return (takes[0], "남은 선택지가 하나");
            return (Undecided, $"지금 보드와 모든 후보가 판단 불가({baseWhy}){note}");
        }
        // 무료 보상은 판 가치가 크게 떨어지지 않으면 받는다(골드·나중 가치). 떨어지면 건너뛴다.
        if (best != null && (bestValue > bv + 0.0005 || exit == null || (s.Phase == Phase.Pick && bestValue > bv - 0.01)))
        {
            var offer = s.Offers[best.Index];
            return (best, $"{offer.Name}: 판 가치 {bv:F3}→{bestValue:F3}{note}");
        }
        if (best == null && exit == null)
            return takes.Count > 0 ? (Undecided, $"모든 후보가 판단 불가{note}") : (legal[0], "남은 행동");
        var reroll = legal.FirstOrDefault(a => a.Kind == "Reroll");
        if (reroll != null && _rerolls < 2 && s.Gold - s.RerollCost >= 6)
        {
            _rerolls++;
            return (reroll, $"살 만한 것이 없고 골드 {s.Gold}가 남아 새로고침{note}");
        }
        if (exit != null)
            return (exit, best == null ? $"잴 수 있는 후보가 없음({bv:F3}){note}" : $"사도 판 가치가 오르지 않음({bv:F3}){note}");
        return (legal[0], "남은 행동");
    }

    private (GameAction, string) ChooseEncounter(RunState s, IReadOnlyList<GameAction> legal, Random rng)
    {
        var encounters = legal.Where(a => a.Kind == "Encounter").ToList();
        if (encounters.Count == 1)
            return (encounters[0], s.Offers[encounters[0].Index].Name == "PvP" ? "PvP 시간" : "선택지가 하나");
        GameAction? best = null;
        var bestValue = double.NegativeInfinity;
        var notes = new List<string>();
        foreach (var a in encounters)
        {
            double total = 0;
            string? why = null;
            for (var r = 0; r < Rollouts && why == null; r++)
            {
                var clone = s.Clone();
                var game = new Random(rng.Next());
                var model = new ModelFighter(fighter);
                rules.Apply(clone, a, model, game);
                // 이어지는 상점·보상을 같은 방식(가벼운 평가)으로 끝까지 고른다.
                for (var step = 0; step < 12 && clone.Phase is Phase.Shop or Phase.Pick; step++)
                {
                    var next = rules.Legal(clone).Where(x => x.Kind is "Buy" or "Pick" or "Exit" or "Reroll").ToList();
                    if (next.Count == 0)
                        break;
                    var (choice, _) = ChooseTake(clone, next, game, 2, 1);
                    if (choice == Undecided)
                        break;
                    rules.Apply(clone, choice, model, game);
                }
                if (clone.Undecided != null)
                {
                    why = clone.Undecided;
                    break;
                }
                var (v, vwhy) = Evaluate(clone, 2, 1);
                if (v is not { } value)
                    why = vwhy;
                else
                    total += value;
            }
            if (why != null)
            {
                notes.Add($"{s.Offers[a.Index].Name} 판단 불가({why})");
                continue;
            }
            var mean = total / Rollouts;
            notes.Add($"{s.Offers[a.Index].Name} {mean:F3}");
            if (mean > bestValue)
                (best, bestValue) = (a, mean);
        }
        return best == null
            ? (Undecided, $"모든 만남이 판단 불가: {string.Join(", ", notes)}")
            : (best, $"앞보기 {string.Join(", ", notes)}");
    }

    /// <summary>앞보기 안의 몬스터 전투: 엔진 한 번으로 정한다(계산 불가면 판단 불가).</summary>
    private sealed class ModelFighter(EngineFighter engine) : IFighter
    {
        public FightOutcome Fight(RunState run, Opponent opponent, Random rng) => engine.Once(run, opponent, 12345);
    }

    private sealed class NoFight : IFighter
    {
        public static readonly NoFight Instance = new();
        public FightOutcome Fight(RunState run, Opponent opponent, Random rng) => FightOutcome.Loss;
    }
}
