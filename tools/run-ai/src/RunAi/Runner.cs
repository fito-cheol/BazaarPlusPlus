namespace RunAi;

public sealed record RunResult(
    string Agent, int Seed, string Hero, int Victories, int Defeats, int Day, int Steps, bool Finished,
    int Illegal, long Fights, long Uncomputed, List<string> Log, string? Undecided = null,
    int EffectsRun = 0, int EffectsEstimated = 0, int LostToFullStash = 0, int GoldEnd = 0, int TiedValueEnd = 0,
    int EventsChosen = 0, int EventsEstimated = 0, Dictionary<string, int>? EstimatedWhy = null,
    int EffectsTried = 0, int EffectsUnsolvedTries = 0)
{
    /// <summary>승패까지 판정된 판(판단 불가 없이 끝남).</summary>
    public bool Decided => Finished && Undecided == null;
}

/// <summary>에이전트 하나로 가상 판 한 판을 끝까지 진행한다.</summary>
public static class Runner
{
    public const int MaxSteps = 5000;
    public static readonly bool OfferLog = Environment.GetEnvironmentVariable("RUNAI_OFFERLOG") == "1";

    /// <summary>같은 시간·단계 안에서 판매·보관·새로고침만 반복하는 것을 막는 상한. 넘으면 그 행동들을 후보에서 뺀다.</summary>
    public const int MaxSideActions = 12;

    /// <summary>
    /// 결정마다 보드 승률 전→후를 적을 때 쓰는 계산기(smoke 전용, 느림). null이면 적지 않는다.
    /// 상대는 앞보기용 연습 상대(그날에 가까운 6개 × 시드 4)다.
    /// </summary>
    public static EngineFighter? RateWith;

    private static string Rate(RunState s) =>
        RateWith!.WinRate(s, LookaheadAgent.Pool.NearDay(s.Day, 6), 4, 7000 + s.Day) is var e && e.Mean != null ? e.ToString() : "계산 불가";

    public static RunResult Play(Rules rules, IAgent agent, IFighter fighter, int seed, string hero, bool keepLog = false)
    {
        var game = new Random(seed);
        var mind = new Random(seed * 31 + 7);
        var s = rules.NewRun(hero, game);
        s.RunSeed = seed;
        var log = new List<string>();
        int steps = 0, illegal = 0, side = 0;
        var counting = new CountingFighter(fighter);
        var phaseKey = "";
        var offerSig = "";
        while (s.Phase != Phase.Done && steps < MaxSteps)
        {
            var key = $"{s.Day}/{s.Hour}/{s.Phase}/{s.Encounter}";
            if (key != phaseKey)
            {
                phaseKey = key;
                side = 0;
            }
            var legal = rules.Legal(s);
            if (side >= MaxSideActions)
                legal = legal.Where(a => a.Kind is not ("Sell" or "Stash" or "Unstash" or "Reroll")).ToList();
            if (legal.Count == 0)
                break;
            // 제시 기록(RUNAI_OFFERLOG=1, 2026-12-23): 스킬이 든 새 선택지가 나올 때마다 한 줄. 결정에는 쓰지 않는다.
            if (keepLog && OfferLog && s.Offers.Any(o => o.Kind == "Skill"))
            {
                var sig = key + "|" + string.Join(",", s.Offers.Select(o => o.Template));
                if (sig != offerSig)
                {
                    offerSig = sig;
                    log.Add($"제시 D{s.Day} {s.Phase} {(s.Free ? "무료" : "유료")} {s.Encounter} 스킬 {s.Offers.Count(o => o.Kind == "Skill")}");
                }
            }
            var (action, why) = agent.Choose(s, legal, mind);
            if (keepLog && OfferLog && action.Kind is "Buy" or "Pick" && action.Index >= 0 && action.Index < s.Offers.Count && s.Offers[action.Index].Kind == "Skill")
                log.Add($"고름 D{s.Day} {s.Phase} {(s.Free ? "무료" : "유료")} {s.Encounter} 스킬");
            if (action.Kind == "Undecided")
            {
                if (keepLog)
                    log.Add($"D{s.Day}H{s.Hour} {s.Phase} 금{s.Gold} Lv{s.Level} 판단 불가 — {why}");
                s.EndUndecided("선택: " + why);
                break;
            }
            var arrangeOk = action.Kind == "Arrange" && action.Plan != null && Placement.Apply(s.Clone(), action.Plan);
            if (!arrangeOk && !legal.Contains(action))
            {
                illegal++;
                action = legal[0];
                why = "불법 선택을 첫 합법 행동으로 바꿈";
            }
            if (action.Kind is "Sell" or "Stash" or "Unstash" or "Reroll" or "Arrange")
                side++;
            var rated = keepLog && RateWith != null && action.Kind is "Buy" or "Pick" or "Sell" or "Arrange";
            var before = rated ? Rate(s) : "";
            if (keepLog)
                log.Add($"D{s.Day}H{s.Hour} {s.Phase} 금{s.Gold} Lv{s.Level} {Describe(s, action)} — {why}");
            var dayBefore = s.Day;
            rules.Apply(s, action, counting, game, keepLog ? log : null);
            // 진행 표시(결과 줄은 판이 끝나야 생긴다): 날이 바뀔 때 표준 오류에 한 줄. 결정에는 쓰지 않는다.
            if (keepLog && s.Day != dayBefore)
                Console.Error.WriteLine($"{DateTime.Now:HH:mm:ss} 시드 {seed} {hero} {s.Day}일 시작 {s.Victories}승 {s.Defeats}패 걸음 {steps + 1}");
            if (rated)
                log.Add($"    보드 승률 {before} → {Rate(s)}");
            steps++;
        }
        log.AddRange(s.SkillGains.Select(x => "스킬 얻음 " + x));
        return new RunResult(agent.Name, seed, hero, s.Victories, s.Defeats, s.Day, steps, s.Phase == Phase.Done, illegal,
            counting.Fights, counting.Uncomputed, log, s.Undecided, s.EffectsRun, s.EffectsEstimated, s.LostToFullStash,
            s.Gold, s.Items.Sum(rules.SellPrice), s.EventsChosen, s.EventsEstimated, s.EstimatedWhy,
            s.EffectsTried, s.EffectsUnsolvedTries);
    }

    public static string Describe(RunState s, GameAction a) => a.Kind switch
    {
        "Encounter" or "Buy" or "Pick" when a.Index < s.Offers.Count =>
            $"{a.Kind} {s.Offers[a.Index].Name}{(s.Offers[a.Index].Kind is "Item" or "Skill" ? $"[{GameData.Tiers[s.Offers[a.Index].Tier][0]}]" : "")}{(a.Kind == "Buy" && !s.Free ? $" {s.Offers[a.Index].Price}금" : "")}",
        "Sell" or "Stash" or "Unstash" when a.Index < s.Items.Count => $"{a.Kind} {s.Items[a.Index].Name}",
        "Arrange" => "Arrange",
        _ => a.ToString(),
    };

    private sealed class CountingFighter(IFighter inner) : IFighter
    {
        public long Fights, Uncomputed;

        public FightOutcome Fight(RunState run, Opponent opponent, Random rng)
        {
            var r = inner.Fight(run, opponent, rng);
            Fights++;
            if (r.Won == null)
                Uncomputed++;
            return r;
        }
    }
}
