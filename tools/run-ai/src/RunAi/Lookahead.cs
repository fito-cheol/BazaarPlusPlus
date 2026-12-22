namespace RunAi;

/// <summary>
/// 규칙과 가상 전투를 이용한 짧은 앞보기 AI.
/// 판 가치 V = 그날 근처 개발용 상대들과 싸운 점수(승 1, 패는 버틴 시간 비율×0.3) + 골드·레벨 작은 가산.
/// 상점·보상은 한 수 앞(사면 V가 얼마나 바뀌나), 만남 고르기는 그 만남을 해 보고 이어지는 상점·보상을
/// 같은 방식으로 끝까지 고른 뒤의 V를 2번 평균한다. AI는 시험용 상대를 보지 않는다(Pool은 개발용만).
/// </summary>
public sealed class LookaheadAgent(Rules rules, EngineFighter fighter, TenWinStats stats) : IAgent
{
    public static OpponentPool Pool = new([]);

    public int Opponents { get; init; } = Knob("RUNAI_OPPONENTS", 4);
    public int Seeds { get; init; } = Knob("RUNAI_SEEDS", 2);
    public int Rollouts { get; init; } = Knob("RUNAI_ROLLOUTS", 2);
    public double FitWeight { get; init; } = Knob("RUNAI_FIT_PCT", 3) / 100.0;
    public double GoldWeight { get; init; } = Knob("RUNAI_GOLD_PERMILLE", 3) / 1000.0;

    /// <summary>개발용 조정 손잡이. 시험용 측정은 기본값(코드에 적힌 값)으로만 한다.</summary>
    private static int Knob(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var v) ? v : fallback;

    public string Name => "ai" + Environment.GetEnvironmentVariable("RUNAI_TAG");

    private readonly Dictionary<string, (double Score, double Blocked)> _cache = [];
    private int _rerolls;
    private string _shopKey = "";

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
        // 엔진이 계산하지 못하는 보드면 그 원인일 만한 아이템을 판다(판 가치가 가장 많이 오르는 것).
        if (s.Phase == Phase.Choice && Evaluate(s, Opponents, Seeds) is { Blocked: > 0.25 } now)
        {
            var sells = legal.Where(a => a.Kind == "Sell" && s.Items[a.Index].Section == "Hand")
                .Select(a => { var c = s.Clone(); rules.Apply(c, a, NoFight.Instance, new Random(1)); return (a, e: Evaluate(c, Opponents, Seeds)); })
                .OrderBy(x => x.e.Blocked).ThenByDescending(x => x.e.Value).FirstOrDefault();
            if (sells.a != null && sells.e.Blocked < now.Blocked)
                return (sells.a, $"계산 불가 {now.Blocked:P0}인 보드에서 {s.Items[sells.a.Index].Name}을 팔아 {sells.e.Blocked:P0}로 낮춤");
        }
        return s.Phase switch
        {
            Phase.Choice => ChooseEncounter(s, legal, rng),
            _ => ChooseTake(s, legal, rng, Opponents, Seeds),
        };
    }

    /// <summary>판 가치. 같은 보드는 캐시한다.</summary>
    public double Value(RunState s, int opponents, int seeds) => Evaluate(s, opponents, seeds).Value;

    public (double Value, double Blocked) Evaluate(RunState s, int opponents, int seeds)
    {
        var board = string.Join(",", s.Items.Where(i => i.Section == "Hand").OrderBy(i => i.Socket).Select(i => $"{i.Template[..8]}{i.Tier}@{i.Socket}"))
            + "|" + string.Join(",", s.Skills.Select(i => $"{i.Template[..8]}{i.Tier}").Order()) + $"|{s.HealthMax}|{s.Day}|{opponents}x{seeds}";
        if (!_cache.TryGetValue(board, out var detail))
        {
            detail = fighter.ScoreDetail(s, Pool.NearDay(s.Day, opponents), seeds, 1000 + s.Day);
            _cache[board] = detail;
        }
        var score = detail.Score;
        var stashValue = s.Items.Where(i => i.Section == "Stash").Sum(i => (i.Tier + 1) * i.Size) * 0.002;
        return (score + s.Gold * GoldWeight + s.Level * 0.01 + stashValue + s.Pending.Count * 0.02, detail.Blocked);
    }

    private (GameAction, string) ChooseTake(RunState s, IReadOnlyList<GameAction> legal, Random rng, int opponents, int seeds)
    {
        var baseValue = Value(s, opponents, seeds);
        var owned = s.Items.Select(i => i.Template).ToList();
        GameAction? best = null;
        var bestValue = double.NegativeInfinity;
        foreach (var a in legal.Where(a => a.Kind is "Buy" or "Pick"))
        {
            var clone = s.Clone();
            var offer = s.Offers[a.Index];
            rules.Apply(clone, a, NoFight.Instance, new Random(rng.Next()));
            var v = Value(clone, opponents, seeds) + FitWeight * stats.Fit(s.Hero, owned, offer.Template);
            if (v > bestValue)
                (best, bestValue) = (a, v);
        }
        var exit = legal.FirstOrDefault(a => a.Kind == "Exit");
        // 무료 보상은 판 가치가 크게 떨어지지 않으면 받는다(골드·나중 가치). 떨어지면 건너뛴다.
        if (best != null && (bestValue > baseValue + 0.0005 || exit == null || (s.Phase == Phase.Pick && bestValue > baseValue - 0.01)))
        {
            var offer = s.Offers[best.Index];
            return (best, $"{offer.Name}: 판 가치 {baseValue:F3}→{bestValue:F3}");
        }
        var reroll = legal.FirstOrDefault(a => a.Kind == "Reroll");
        if (reroll != null && _rerolls < 2 && s.Gold - s.RerollCost >= 6)
        {
            _rerolls++;
            return (reroll, $"살 만한 것이 없고 골드 {s.Gold}가 남아 새로고침");
        }
        if (exit != null)
            return (exit, best == null ? "살 수 있는 것이 없음" : $"사도 판 가치가 오르지 않음({baseValue:F3})");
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
            for (var r = 0; r < Rollouts; r++)
            {
                var clone = s.Clone();
                var game = new Random(rng.Next());
                rules.Apply(clone, a, new ModelFighter(fighter), game);
                // 이어지는 상점·보상을 같은 방식(가벼운 평가)으로 끝까지 고른다.
                for (var step = 0; step < 12 && clone.Phase is Phase.Shop or Phase.Pick; step++)
                {
                    var next = rules.Legal(clone).Where(x => x.Kind is "Buy" or "Pick" or "Exit" or "Reroll").ToList();
                    if (next.Count == 0)
                        break;
                    var (choice, _) = ChooseTake(clone, next, game, 2, 1);
                    rules.Apply(clone, choice, new ModelFighter(fighter), game);
                }
                total += Value(clone, 2, 1);
            }
            var v = total / Rollouts;
            notes.Add($"{s.Offers[a.Index].Name} {v:F3}");
            if (v > bestValue)
                (best, bestValue) = (a, v);
        }
        return (best!, $"앞보기 {string.Join(", ", notes)}");
    }

    /// <summary>앞보기 안의 몬스터 전투: 엔진 한 번으로 정한다(계산 불가는 짐).</summary>
    private sealed class ModelFighter(EngineFighter engine) : IFighter
    {
        public (bool Won, bool Computed) Fight(RunState run, Opponent opponent, Random rng) =>
            (engine.Once(run, opponent, 12345) ?? false, true);
    }

    private sealed class NoFight : IFighter
    {
        public static readonly NoFight Instance = new();
        public (bool Won, bool Computed) Fight(RunState run, Opponent opponent, Random rng) => (false, true);
    }
}
