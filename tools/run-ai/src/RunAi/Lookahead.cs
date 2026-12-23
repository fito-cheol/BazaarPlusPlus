using System.Text.Json;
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
    /// <summary>남은 골드 1의 가치. 0.003은 기본값을 고정할 때(937958d7) 정한 처음 값이고 기록에서 맞춘 값이 아니다. 0.006과 차이가 없었다(RESULTS). 소수도 받는다(1.5).</summary>
    public double GoldWeight { get; init; } = (double.TryParse(Environment.GetEnvironmentVariable("RUNAI_GOLD_PERMILLE"), System.Globalization.NumberStyles.Float,
        System.Globalization.CultureInfo.InvariantCulture, out var g) ? g : 3) / 1000.0;

    /// <summary>전투 하나가 뒤집힐 때 판 가치가 바뀌는 크기(상대 4 × 시드 2, 패배 0.3 → 0.7/8). c1·c2·c3의 「오차」 기준.</summary>
    public const double Flip = 0.0875;

    /// <summary>c1(RUNAI_FREE_TAKE=1): 공짜(전리품·무료 보상·무료 상점) 카드는 판 가치가 Flip보다 크게 나빠지지 않으면 받는다. 여럿이면 판 가치가 가장 높은 것.</summary>
    public bool FreeTake { get; init; } = Knob("RUNAI_FREE_TAKE", 0) == 1;

    /// <summary>c2(RUNAI_ENC_REFINE=1): 만남 1위와 차이가 Flip보다 작은 후보만 상대·시드·미리보기를 늘려 다시 잰다.</summary>
    public bool EncRefine { get; init; } = Knob("RUNAI_ENC_REFINE", 0) == 1;
    public int EncOpponents { get; init; } = Knob("RUNAI_ENC_OPPONENTS", 16);
    public int EncSeeds { get; init; } = Knob("RUNAI_ENC_SEEDS", 4);
    public int EncRollouts { get; init; } = Knob("RUNAI_ENC_ROLLOUTS", 4);

    /// <summary>c3(RUNAI_ENC_ORDER=1): 만남 1위와 차이가 Flip 안이면 ① 살 수 있을 만한 상점 ② 무료 카드 ③ 골드·수입 ④ 나머지 순. 사용자 원칙에서 온 순서이고 기록에서 맞춘 것이 아니다.</summary>
    public bool EncOrder { get; init; } = Knob("RUNAI_ENC_ORDER", 0) == 1;

    /// <summary>
    /// 골드 가치가 줄어드는 마지막 날(RUNAI_GOLD_UNTIL, 0이면 끔). 켜면 골드 1의 가치 = GoldWeight × (마지막 날 − 오늘) / (마지막 날 − 1)이고
    /// 마지막 날부터 0이다. 남은 상점이 적을수록 들고 있는 골드를 쓸 기회가 줄어드는 것을 나타낸다(줄어드는 모양은 추정).
    /// </summary>
    public int GoldUntil { get; init; } = Knob("RUNAI_GOLD_UNTIL", 0);

    /// <summary>골드 가치 표를 쓸지(RUNAI_GOLD_TABLE=1). 켜면 판 가치의 골드 부분 = V(날, 다음 시간, 골드)(data/gold-value.tsv).</summary>
    public bool UseGoldTable { get; init; } = Knob("RUNAI_GOLD_TABLE", 0) == 1 && RequireTable();

    private static bool RequireTable()
    {
        GoldTable.RequireFull();
        return true;
    }

    /// <summary>판 가치에 넣는 골드 가치. 표를 쓰면 이 시간이 지난 뒤 남은 상점에서 그 골드로 얻을 기대 이득, 아니면 골드 × 가중치.</summary>
    private double GoldValue(RunState s, int gold) =>
        UseGoldTable ? GoldTable.Value(s.Day, s.Hour + 1, gold) : gold * GoldWeightAt(s.Day);

    /// <summary>
    /// 목표 빌드에 가까운 정도(RUNAI_BUILD_FIT, 판 가치에 더하는 무게, 기본 0 = 끔). 식은 BuildFit.Score(손과 보관함 카드).
    /// 판 가치에 들어가므로 상점·보상·만남·팔기·칸 만들기에 모두 쓰인다. RUNAI_BUILD_FIT_OLD=1이면 고치기 전 식(비교용).
    /// </summary>
    public double BuildFitWeight { get; init; } = Knob("RUNAI_BUILD_FIT", 0);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Collections.Concurrent.ConcurrentDictionary<string, double>> _fitCache = new();

    public double BuildFit(RunState s) => RunAi.BuildFit.Score(stats.HeroBuilds(s.Hero),
        s.Items.Where(i => i.Section is "Hand" or "Stash").Select(i => new RunAi.BuildFit.Held(Guid.TryParse(i.Template, out var g) ? g : Guid.Empty, i.Size, i.Tier)).ToList(),
        old: Environment.GetEnvironmentVariable("RUNAI_BUILD_FIT_OLD") == "1", _fitCache.GetOrAdd(s.Hero, _ => new()));

    /// <summary>
    /// 수입의 가치(RUNAI_INCOME_VALUE=1, 기본 끔). 켜면 판 가치에 수입 × 남은 날 수 × 골드 1의 가치를 더한다.
    /// 남은 날 수: 새 기준 a(ai-a3, 시드 1~100)에서 그날까지 간 판이 평균 며칠 더 갔는지(마지막 날 − 그날). 9일 이후는 판이 적다(10·5·3·2판).
    /// </summary>
    public bool IncomeValue { get; init; } = Knob("RUNAI_INCOME_VALUE", 0) == 1;

    private static readonly double[] RemainingDays = [7.01, 7.01, 6.01, 5.01, 4.01, 3.01, 2.01, 1.01, 0.38, 1.8, 2.6, 3.33, 4.0, 3.0, 2.0];

    private double IncomeWorth(RunState s) =>
        IncomeValue ? s.Income * RemainingDays[Math.Clamp(s.Day, 0, RemainingDays.Length - 1)] * GoldWeightAt(s.Day) : 0;

    private double GoldWeightAt(int day) =>
        GoldUntil <= 1 ? GoldWeight : GoldWeight * Math.Clamp((GoldUntil - day) / (double)(GoldUntil - 1), 0, 1);
    public bool SellBlocked { get; init; } = Knob("RUNAI_SELL_BLOCKED", 0) == 1;

    /// <summary>며칠 앞까지 판 밖 카드 효과(시간·날짜 시작)와 수입을 미리 돌려 볼지. 0이면 보지 않는다.</summary>
    public int Horizon { get; init; } = Knob("RUNAI_HORIZON", 0);

    /// <summary>카드에 묶인 판매가 1골드의 가치(지갑 골드와 따로 센다, 팔아야 쓸 수 있음).</summary>
    public double TiedWeight { get; init; } = Knob("RUNAI_TIED_PERMILLE", 0) / 1000.0;

    /// <summary>며칠 앞에 늘어날 돈(골드 + 묶인 판매가) 1골드의 가치.</summary>
    public double GrowthWeight { get; init; } = Knob("RUNAI_GROWTH_PERMILLE", 2) / 1000.0;

    /// <summary>
    /// 개발용 공략 규칙 켜기: RUNAI_RULE=k-0015 처럼 tools/strategy-knowledge/ko.jsonl의 규칙 id를 주면,
    /// 그 규칙의 영웅·날짜 범위 안에서 규칙 카드를 가진 장마다 RUNAI_RULE_PCT/100 만큼 값을 더한다.
    /// 공략 글은 정답이 아니므로 연습용 시드에서 켜고 끈 결과로만 남길지 정한다.
    /// </summary>
    public StrategyRule? Rule { get; init; } = StrategyRule.FromEnv();
    public double RuleWeight { get; init; } = Knob("RUNAI_RULE_PCT", 5) / 100.0;

    /// <summary>개발용 「100골드쯤에서 경제 카드 줄이기」 시험: 골드가 이 값 이상이면 손의 경제 카드(숨은 태그 Value·EconomyReference)마다 RuleWeight만큼 뺀다. 0이면 끔.</summary>
    public int EconomyCutGold { get; init; } = Knob("RUNAI_ECON_CUT", 0);

    /// <summary>
    /// 사용자 기준(k-0063~k-0065) 시험용, 개발용 손잡이. RUNAI_SPEND = 1(초반 경제 우선)·2(팔아서 사지 않음)·4(다음 상점보다 못하면 저축)의 합.
    /// ① 1~6일에 경제 카드(숨은 태그 Value·EconomyReference)마다 RuleWeight를 더한다.
    /// ② 상점·보상 단계에서 판매를 후보에서 뺀다.
    /// ③ 지금 상점의 최선 이득이 새 상점(새로고침으로 뽑은 표본 2개)의 평균 최선 이득보다 낮으면 사지 않고 나간다.
    /// </summary>
    public int Spend { get; init; } = Knob("RUNAI_SPEND", 0);

    /// <summary>칸이 없어 못 사는 아이템이 있으면 「하나 팔고 사기」도 후보로 본다(기본 켬, RUNAI_MAKE_ROOM=0이면 끔).</summary>
    public bool MakeRoom { get; init; } = Knob("RUNAI_MAKE_ROOM", 1) == 1;

    /// <summary>
    /// 팔고 사기 후보: 돈은 되지만 칸이 없어 못 사는 아이템마다, 가치가 낮은 순(등급×크기)으로 6장까지 하나씩 팔아 보고
    /// 그 뒤 살 수 있으면 사서 판 가치를 잰다. 가장 좋은 조합의 「판매」를 돌려준다(다음 결정에서 산다).
    /// </summary>
    private (GameAction Sell, double Value, string Text, List<string> Others, string Template, RunState After)? RoomCandidate(RunState s, IReadOnlyList<GameAction> legal, Random rng, int opponents, int seeds, string? only = null)
    {
        // 사용자 규칙 k-0064의 「팔아서 사지 않기」는 골드가 모자라 파는 경우다. 칸을 비우려는 판매는 막지 않는다(Spend&2여도 허용).
        if (!MakeRoom || s.Phase == Phase.Choice)
            return null;
        (GameAction, double, string, List<string>, string, RunState)? best = null;
        for (var i = 0; i < s.Offers.Count; i++)
        {
            var o = s.Offers[i];
            var price = s.Free || s.Phase == Phase.Pick ? 0 : o.Price;
            if (o.Kind != "Item" || rules.CanTake(s, o) || s.Gold < price || only != null && o.Template != only)
                continue;
            // 한 장 또는 두 장을 팔아 이 아이템이 들어갈 자리가 생기는 조합만 고른다(자리 확인은 싸다).
            // 그중 잃는 가치(등급×크기 합)가 작은 순으로 8개만 판 가치를 잰다(계산량 제한).
            var sells = Enumerable.Range(0, s.Items.Count).Select(k => new GameAction("Sell", k)).ToList();
            var combos = sells.Select(x => new[] { x })
                .Concat(sells.SelectMany((x, j) => sells.Skip(j + 1).Select(y => new[] { x, y })))
                .Select(combo => (combo, loss: combo.Sum(x => (s.Items[x.Index].Tier + 1) * s.Items[x.Index].Size)))
                .OrderBy(x => x.loss).ThenBy(x => x.combo.Length)
                .Select(x => x.combo);
            var tried = 0;
            foreach (var combo in combos)
            {
                if (tried >= 8)
                    break;
                var c = s.Clone();
                var ids = combo.Select(x => s.Items[x.Index].Id).ToList();
                var sold = string.Join("·", combo.Select(x => s.Items[x.Index].Name));
                foreach (var id in ids)
                    rules.Apply(c, new GameAction("Sell", c.Items.FindIndex(x => x.Id == id)), NoFight.Instance, new Random(1));
                var sell = combo[0];
                var idx = c.Offers.FindIndex(x => x == o);
                if (idx < 0 || !rules.CanTake(c, c.Offers[idx]))
                    continue;
                tried++;
                rules.Apply(c, new GameAction(c.Phase == Phase.Shop ? "Buy" : "Pick", idx), NoFight.Instance, new Random(rng.Next()));
                var ev = Evaluate(c, opponents, seeds);
                if (Environment.GetEnvironmentVariable("RUNAI_ROOM_DEBUG") == "1")
                    Console.Error.WriteLine($"  [칸 시도] D{s.Day}H{s.Hour} {s.Phase} 금{s.Gold} {sold} → {o.Name}: {ev.Value?.ToString("F3") ?? ev.Reason}");
                if (ev.Value is not { } v)
                    continue;
                if (only == null)
                    v += FitWeight * stats.Fit(s.Hero, s.Items.Select(x => x.Template).ToList(), o.Template);
                if (best == null || v > best.Value.Item2)
                    best = (sell, v, $"{sold}을 팔아 칸을 만들고 {o.Name}을 살 예정", ids.Skip(1).ToList(), o.Template, c);
            }
        }
        return best;
    }

    /// <summary>
    /// 경제 카드: 경제 표(data/economy-cards.tsv, 「계산 불가」가 아닌 카드 25장)에 있는 카드만.
    /// 예전에는 숨은 태그 Value·EconomyReference로 80장을 잡아 돈을 벌지 않는 카드(닫힘 표지판·부메랑·단안경 등)까지 들어갔다.
    /// </summary>
    private static bool IsEconomy(Card c) => EconomyCards.Value.Contains(c.Template);

    private static readonly Lazy<HashSet<string>> EconomyCards = new(() =>
    {
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "data", "economy-cards.tsv")))
            dir = Path.GetDirectoryName(dir);
        if (dir == null)
            throw new FileNotFoundException("data/economy-cards.tsv를 찾지 못했습니다.");
        return File.ReadLines(Path.Combine(dir, "data", "economy-cards.tsv"))
            .Where(l => l.Length > 0 && l[0] != '#').Select(l => l.Split('\t')[0]).ToHashSet();
    });

    /// <summary>개발용 조정 손잡이. 시험용 측정은 기본값(코드에 적힌 값)으로만 한다.</summary>
    private static int Knob(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var v) ? v : fallback;

    public string Name => "ai" + Environment.GetEnvironmentVariable("RUNAI_TAG");

    private readonly Dictionary<string, EvalDetail> _cache = [];
    private int _rerolls;
    /// <summary>칸 만들기 계획: 같은 상점에서 남은 판매 카드 id와 그다음 살 아이템.</summary>
    private (string Key, Queue<string> Sells, string Template)? _room;
    private string _shopKey = "";
    private string _arrangedKey = "";

    /// <summary>PvP 전에 배치를 찾을지(기본 켬, RUNAI_ARRANGE=0이면 끔).</summary>
    public bool Arrange { get; init; } = Knob("RUNAI_ARRANGE", 1) == 1;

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
            _room = null;
            _shopVisit++;
            _decisionInDraw = 0;
            _drawSeen = 0;
        }
        // 칸 만들기 계획을 이어서 한다: 남은 카드를 팔고, 다 팔았으면 그 아이템을 산다.
        if (_room is { } roomPlan && roomPlan.Key == key && s.Phase is Phase.Shop or Phase.Pick)
        {
            if (roomPlan.Sells.Count > 0)
            {
                var id = roomPlan.Sells.Dequeue();
                var sell = legal.FirstOrDefault(a => a.Kind == "Sell" && s.Items[a.Index].Id == id);
                if (sell != null)
                    return (sell, $"[칸 만들기] 계획대로 {s.Items[sell.Index].Name}도 팜");
            }
            _room = null;
            var take = legal.FirstOrDefault(a => a.Kind is "Buy" or "Pick" && s.Offers[a.Index].Template == roomPlan.Template);
            if (take != null)
                return (take, $"[칸 만들기] 만든 칸에 {s.Offers[take.Index].Name}을 삼");
        }
        // 배치: 하루 한 번, 그날 전투(PvP) 만남을 고르기 직전에 손·보관함 배치를 찾는다.
        if (Arrange && s.Phase == Phase.Choice && s.Offers.Any(o => o.Template == "pvp") && _arrangedKey != key)
        {
            _arrangedKey = key;
            var plan = Placement.Improve(s, c => Evaluate(c, Opponents, Seeds).Value);
            if (plan != null)
                return (new GameAction("Arrange", -1, plan.Plan),
                    $"배치 바꿈 {plan.Before:F3}→{plan.After:F3}: " + string.Join(" / ", plan.Moves));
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
        if ((Spend & 2) != 0 && s.Phase != Phase.Choice)
            legal = legal.Where(a => a.Kind != "Sell").ToList();
        if (UseAdvisor && s.Phase == Phase.Shop && !s.Free)
        {
            if (Advise(s, legal, out var noBuy) is { } advised)
                return advised;
            if (noBuy && legal.Any(a => a.Kind != "Buy"))
                legal = legal.Where(a => a.Kind != "Buy").ToList();
        }
        return s.Phase switch
        {
            Phase.Choice => ChooseEncounter(s, legal, rng),
            _ => FlipThen(s, legal, Diagnose(s, legal, ChooseTake(s, legal, rng, Opponents, Seeds))),
        };
    }

    private (GameAction, string) FlipThen(RunState s, IReadOnlyList<GameAction> legal, (GameAction, string) chosen)
    {
        if (FlipLog)
            FlipCheck(s, legal, chosen.Item1);
        return chosen;
    }

    /// <summary>
    /// 비교용(RUNAI_ADVISOR=1): 게임에 설치된 상점 추천(ShopActionAdvisor, feature/upstream-6.6.1 65f389d0에서 복사)을 그대로 따른다.
    /// 추천이 사기·합치기·경제 카드 사기면 그 카드를 사고, 칸 부족이면 칸 만들기로 팔 카드를 골라 추천 카드를 산다(팔 수 없으면 나감).
    /// 골드 부족·돈 모으기면 상점을 나간다.
    /// 추천이 말하지 않는 경우(기준 미달, 맞는 카드 없음, 판단 불가)와 상점 밖 결정(만남·보상·판매·새로고침·보관함)은 지금 AI가 정한다.
    /// 경제 카드 표시·하루 이득(EconomyGainJson)과 다음 상점 확률(NextShopOdds)은 모드와 같은 방식으로 카드 JSON에서 만든다.
    /// 모드와 다른 점: 내일 생길 아이템(tomorrow)은 넘기지 않는다. 다음 상점 확률은 모드가 다음 화면에서 쓰는 값을 같은 결정에서 바로 쓴다.
    /// </summary>
    public bool UseAdvisor { get; init; } = Knob("RUNAI_ADVISOR", 0) == 1;

    /// <summary>추천 AI가 c674e08c 돈 모으기 확인(S40·S41)을 따른다(RUNAI_GOLDCHECK=1, r1b). 꺼져 있어도 바뀔 곳은 「S40후보 S24」처럼 센다.</summary>
    public bool GoldCheck { get; init; } = Knob("RUNAI_GOLDCHECK", 0) == 1;

    /// <summary>r3: 추천 1순위를 기준 없이 산다(골드가 걸림돌이 아닐 때만). RUNAI_ADVISOR=1과 함께 쓴다.</summary>
    public bool AdvisorTop { get; init; } = Knob("RUNAI_ADVISOR_TOP", 0) == 1;

    /// <summary>
    /// 시험용(기본 끔, RUNAI_SHOP_TIE=1): 만남 고르기에서 1등이 상점이 아니고, 가장 좋은 상점 후보와의 차이가 두 후보의 흔들림(미리보기 값 최대−최소) 중 큰 값보다 작고,
    /// 골드가 RUNAI_SHOP_TIE_GOLD(기본 10) 이상이면 상점을 고른다.
    /// </summary>
    public bool ShopTie { get; init; } = Knob("RUNAI_SHOP_TIE", 0) == 1;
    public int ShopTieGold { get; init; } = Knob("RUNAI_SHOP_TIE_GOLD", 10);

    public static int AdvisorShopDecisions, AiShopDecisions;
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> AdvisorRules = new();

    private (GameAction, string)? Advise(RunState s, IReadOnlyList<GameAction> legal, out bool noBuy)
    {
        noBuy = false;
        var builds = stats.HeroBuilds(s.Hero);
        var owned = s.Items.Select(i => Guid.TryParse(i.Template, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToHashSet();
        var ownedTiers = s.Items.Where(i => Guid.TryParse(i.Template, out _))
            .GroupBy(i => Guid.Parse(i.Template))
            .ToDictionary(g => g.Key, g => (IReadOnlyCollection<string>)g.Select(i => GameData.Tiers[i.Tier]).Distinct().ToList());
        var shop = new List<BazaarPlusPlus.Game.ChoiceGuide.ShopOffer>();
        var index = new Dictionary<Guid, int>();
        for (var i = 0; i < s.Offers.Count; i++)
        {
            var o = s.Offers[i];
            if (o.Kind != "Item" || !Guid.TryParse(o.Template, out var id))
                continue;
            var size = rules.ItemSize(o.Template);
            var economy = EconomyGainJson.IsEconomy(rules.Data, o.Template);
            shop.Add(new BazaarPlusPlus.Game.ChoiceGuide.ShopOffer(id, o.Price, size, economy)
                { Tier = GameData.Tiers[o.Tier], Sell = rules.Data.CardPrice(o.Template, "Item", size, o.Tier, buy: false),
                  Gain = economy ? EconomyGainJson.Gain(rules.Data, o.Template, o.Tier) : null });
            index.TryAdd(id, i);
        }
        int Free(string section) => (section == "Hand" ? Rules.UnlockedSockets(s.Level).Length : Rules.StashSockets)
            - s.Items.Where(i => i.Section == section).Sum(i => i.Size);
        var hand = Free("Hand");
        var stash = Free("Stash");
        var target = BazaarPlusPlus.Game.ChoiceGuide.ShopActionAdvisor.GoldTarget(s.Hero, s.Day);
        BazaarPlusPlus.Game.ChoiceGuide.ShopAction Ask(double? next) => BazaarPlusPlus.Game.ChoiceGuide.ShopActionAdvisor.Recommend(
            builds, owned, shop, s.Gold, hand + stash, null, target, place: Math.Max(hand, stash), day: s.Day, nextShops: next, ownedTiers: ownedTiers);
        var advice = Ask(null);
        // 모드는 사기 추천이 없을 때만 다음 상점 확률을 따로 계산해 다시 묻는다(ShopFitBadges). 여기서는 바로 계산해 다시 묻는다.
        BazaarPlusPlus.Game.ChoiceGuide.NextShopOdds.Result? nextOdds = null;
        if (BazaarPlusPlus.Game.ChoiceGuide.ShopActionAdvisor.NeedsNextShops(advice) && NextShops(s, builds, owned) is { } odds)
        {
            nextOdds = odds;
            advice = Ask(odds.Average);
            // c674e08c 돈 모으기 확인: 골드가 걸림돌이 아니면 S40(새로고침 가능)·S41(사지 않고 다음으로). 모드는 늘 이 확인을 거친다.
            // RUNAI_GOLDCHECK=1일 때만 따르고, 꺼져 있으면 바뀔 곳만 센다(결정은 그대로).
            var checkedAdvice = BazaarPlusPlus.Game.ChoiceGuide.ShopActionAdvisor.GoldCheck(advice, odds, s.Gold);
            if (checkedAdvice.Kind != advice.Kind)
            {
                // S41 후보는 새로고침 확률이 0인지(그 상점 카드에 살 수 있는 맞는 카드 없음) 새로고침 확률이 없는지(null: 새로고침 없는 만남, 모드 풀에서 상점이 아닌 판매처, 골드 부족) 나눠 센다.
                var why = checkedAdvice.Rule == "S41" ? (odds.Reroll is null ? "-새로고침없음" : "-확률0") : "";
                AdvisorRules.AddOrUpdate($"{checkedAdvice.Rule}후보{why} {advice.Rule}", 1, (_, n) => n + 1);
                if (GoldCheck)
                    advice = checkedAdvice;
            }
        }
        // r3(RUNAI_ADVISOR_TOP=1): 기준 미달(S20)·영웅 인기(S21)·돈 모으기(S24~S26)에서 1순위 카드의 점수가 0보다 크고 골드가 되고
        // 골드가 걸림돌이 아니면(GoldCheck의 두 조건을 통과) 기준 미달이어도 산다. 칸이 없으면 칸 부족(S15)처럼 팔고 산다. 걸림돌이면 지금처럼(돈 모으기는 나감).
        if (AdvisorTop && advice.Card is { } top && top.Percent > 0 && nextOdds is { } no
            && advice.Kind is BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.Weak or BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.HeroFavored
                or BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.SaveGold
            && index.TryGetValue(top.TemplateId, out var topAt) && s.Gold >= s.Offers[topAt].Price
            && BazaarPlusPlus.Game.ChoiceGuide.ShopActionAdvisor.GoldCheck(advice with { Kind = BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.SaveGold }, no, s.Gold).Kind
                == BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.GoldEnough)
        {
            var roomy = Math.Max(hand, stash) >= rules.ItemSize(s.Offers[topAt].Template) || rules.FuseTarget(s, s.Offers[topAt]) != null;
            advice = advice with
            {
                Kind = roomy ? BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.Buy : BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.NoRoom,
                Rule = $"R3-{advice.Rule}",
            };
        }
        AdvisorRules.AddOrUpdate($"{advice.Rule} {advice.Kind}", 1, (_, n) => n + 1);
        var kind = advice.Kind;
        var want = kind == BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.Merge ? advice.MergeCard?.Offer.TemplateId : advice.Card?.TemplateId;
        if (kind is BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.Buy or BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.Merge
                or BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.EconomyBuy
            && want is { } t && index.TryGetValue(t, out var at) && legal.FirstOrDefault(a => a.Kind == "Buy" && a.Index == at) is { } buy)
        {
            Interlocked.Increment(ref AdvisorShopDecisions);
            return (buy, $"[추천 {advice.Rule}] {kind}: {s.Offers[at].Name}");
        }
        // 빈칸 수는 되는데 이어져 있지 않음: 게임에서는 카드를 옮겨 빈칸을 모을 수 있다(모드도 한 곳의 빈칸 수 place로만 본다).
        // 그 구역의 카드를 순서대로 앞으로 모으는 배치를 먼저 하고, 다음 결정에서 추천 카드를 산다. 추천이 있을 때만 쓴다.
        if (kind is BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.Buy or BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.EconomyBuy
            && want is { } wc && index.TryGetValue(wc, out var wcAt) && s.Gold >= s.Offers[wcAt].Price
            && Compact(s, rules.ItemSize(s.Offers[wcAt].Template), hand, stash) is { } compact)
        {
            Interlocked.Increment(ref AdvisorShopDecisions);
            return (new GameAction("Arrange", -1, compact.Plan), $"[추천 {advice.Rule}] {kind}: 칸 모으기({compact.Section}) 뒤 {s.Offers[wcAt].Name}을 삼");
        }
        // 칸 부족: 맞는 카드인데 칸이 없다. 사용자는 팔고 산다. 팔 카드는 칸 만들기로 고르되 살 카드는 추천한 카드로 고정한다.
        if (kind == BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.NoRoom && want is { } nr && index.TryGetValue(nr, out var nrAt)
            && RoomCandidate(s, legal, new Random(1), Opponents, Seeds, s.Offers[nrAt].Template) is { } room)
        {
            Interlocked.Increment(ref AdvisorShopDecisions);
            _room = ($"{s.Day}/{s.Hour}/{s.Encounter}", new Queue<string>(room.Others), room.Template);
            return (room.Sell, $"[추천 {advice.Rule}] {kind}: {room.Text}");
        }
        // S40: 추천은 「사지 않기」까지만, 새로고침은 사실로만 보인다. 카드는 사지 않고 새로고침·나가기는 지금 AI가 정한다(새로고침 뒤 다시 물음).
        if (kind == BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.GoldEnough && advice.Rule == "S40")
        {
            Interlocked.Increment(ref AdvisorShopDecisions);
            noBuy = true;
            return null;
        }
        if (kind is BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.ShortGold or BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.NoRoom
                or BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.MergeShortGold or BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.SaveGold
                or BazaarPlusPlus.Game.ChoiceGuide.ShopActionKind.GoldEnough
            && legal.FirstOrDefault(a => a.Kind == "Exit") is { } exit)
        {
            Interlocked.Increment(ref AdvisorShopDecisions);
            return (exit, $"[추천 {advice.Rule}] {kind}: 골드를 남기고 나감");
        }
        Interlocked.Increment(ref AiShopDecisions);
        return null;
    }

    /// <summary>size칸 카드를 놓을 이어진 빈칸이 없지만 한 구역(손 먼저)의 빈칸 수가 size 이상이면, 그 구역 카드를 칸 순서대로 앞으로 모은 배치 계획.</summary>
    public static (string Plan, string Section)? Compact(RunState s, int size, int handFree, int stashFree)
    {
        if (Rules.FreeSpan(s, "Hand", size, null) >= 0 || Rules.FreeSpan(s, "Stash", size, null) >= 0)
            return null;
        var section = handFree >= size ? "Hand" : stashFree >= size ? "Stash" : null;
        if (section == null)
            return null;
        var sockets = section == "Hand" ? Rules.UnlockedSockets(s.Level) : Enumerable.Range(0, Rules.StashSockets).ToArray();
        var at = new Dictionary<string, int>();
        var next = 0;
        foreach (var c in s.Items.Where(i => i.Section == section).OrderBy(i => i.Socket))
        {
            at[c.Id] = sockets[next];
            next += c.Size;
        }
        var plan = string.Join(";", s.Items.Select(i => $"{i.Id}:{i.Section}:{(at.TryGetValue(i.Id, out var x) ? x : i.Socket)}"));
        var check = s.Clone();
        return Placement.Apply(check, plan) && Rules.FreeSpan(check, section, size, null) >= 0 ? (plan, section == "Hand" ? "손" : "창고") : null;
    }

    private static readonly object NextLock = new();
    private static (BazaarPlusPlus.Game.ChoiceGuide.MerchantPool Pool, IReadOnlyList<BazaarPlusPlus.Game.ChoiceGuide.DayHourRow> Rows)? _next;

    /// <summary>모드 ShopNextOdds와 같은 입력(GameData.db의 game_modes·cards·day_hours, 오늘·내일 등급 확률)으로 다음 상점 확률 평균을 낸다.</summary>
    private BazaarPlusPlus.Game.ChoiceGuide.NextShopOdds.Result? NextShops(RunState s, IReadOnlyList<IReadOnlyCollection<Guid>> builds, IReadOnlyCollection<Guid> owned)
    {
        lock (NextLock)
            _next ??= LoadNext(rules.Data.DbPath);
        var tiers = new Dictionary<int, IReadOnlyList<double>>();
        foreach (var d in new[] { s.Day, s.Day + 1 })
            tiers[d] = rules.Data.TierOdds(d);
        var skills = s.Items.Where(i => i.Type == "Skill").Select(i => Guid.TryParse(i.Template, out var g) ? g : Guid.Empty).ToArray();
        Guid? current = Guid.TryParse(s.Encounter, out var e) ? e : null;
        var input = new BazaarPlusPlus.Game.ChoiceGuide.NextShopOdds.Input(builds, owned.ToArray(), s.Hero, s.Day, skills, s.Gold + s.Income, current, tiers)
            {
                Gold = s.Gold,
                // run-ai는 새로고침 횟수 제한 없음을 -1로 둔다. 모드 입력은 「남은 횟수 > 0」만 보므로 1로 넘긴다. 새로고침 없는 상점은 null.
                RerollCost = s.RerollQuery != null ? s.RerollCost : null,
                RerollsLeft = s.RerollQuery == null ? null : s.RerollsLeft < 0 ? 1 : s.RerollsLeft,
            };
        return BazaarPlusPlus.Game.ChoiceGuide.NextShopOdds.Run(_next.Value.Pool, _next.Value.Rows, input);
    }

    private static (BazaarPlusPlus.Game.ChoiceGuide.MerchantPool, IReadOnlyList<BazaarPlusPlus.Game.ChoiceGuide.DayHourRow>) LoadNext(string path)
    {
        using var db = new Microsoft.Data.Sqlite.SqliteConnection(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            { DataSource = path, Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        db.Open();
        Newtonsoft.Json.Linq.JToken? prices = null;
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT Data FROM game_modes";
            using var r = cmd.ExecuteReader();
            while (r.Read() && prices == null)
                prices = BazaarPlusPlus.Game.ChoiceGuide.MerchantPool.Child(Newtonsoft.Json.Linq.JObject.Parse(r.GetString(0)), "StandardPrices");
        }
        var pool = new BazaarPlusPlus.Game.ChoiceGuide.MerchantPool(prices);
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT Id, Data FROM cards";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                if (Guid.TryParse(r.GetString(0), out var id))
                    pool.Add(id, Newtonsoft.Json.Linq.JObject.Parse(r.GetString(1)));
        }
        var rows = new List<BazaarPlusPlus.Game.ChoiceGuide.DayHourRow>();
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT SetId, Day, CardIds FROM day_hours";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                if (Guid.TryParse(r.GetString(0), out var set))
                    rows.Add(new BazaarPlusPlus.Game.ChoiceGuide.DayHourRow(set, r.GetInt32(1),
                        Newtonsoft.Json.Linq.JArray.Parse(r.GetString(2)).Values<string>().Select(x => Guid.TryParse(x, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).ToArray()));
        }
        return (pool, rows);
    }

    /// <summary>진단 기록(RUNAI_DIAG=1): 3~7일차에 골드 20 이상으로 나간 상점의 카드마다 왜 안 샀는지 잴 값.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> DiagRecords = new();

    private (GameAction, string) Diagnose(RunState s, IReadOnlyList<GameAction> legal, (GameAction, string) chosen)
    {
        if (Environment.GetEnvironmentVariable("RUNAI_DIAG") != "1" || chosen.Item1.Kind != "Exit" || s.Phase != Phase.Shop || s.Free
            || s.Day < 3 || s.Day > 7 || s.Gold < 20)
            return chosen;
        try
        {
            var near = Pool.NearDay(s.Day, Opponents);
            var wide = Pool.NearDay(s.Day, 12);
            const int wideSeeds = 4;
            var baseVal = Evaluate(s, Opponents, Seeds).Value;
            var baseWide = Evaluate(s, 12, wideSeeds, 5000).Value;
            var baseM = fighter.Margin(s, near, Seeds, 1000 + s.Day);
            var baseMW = fighter.Margin(s, wide, wideSeeds, 5000 + s.Day);
            var offers = new List<object>();
            var buys = legal.Where(a => a.Kind == "Buy").ToList();
            for (var i = 0; i < s.Offers.Count; i++)
            {
                var o = s.Offers[i];
                var act = buys.FirstOrDefault(a => a.Index == i);
                var fuse = o.Kind == "Item" ? rules.FuseTarget(s, o) : null;
                var size = o.Kind == "Item" ? rules.ItemSize(o.Template) : 0;
                var handRoom = o.Kind == "Item" && Rules.FreeSpan(s, "Hand", size, null) >= 0;
                var stashRoom = o.Kind == "Item" && Rules.FreeSpan(s, "Stash", size, null) >= 0;
                double? gain = null, gainWide = null;
                object? m = null, mw = null;
                string? landed = null;
                if (act != null)
                {
                    var c = s.Clone();
                    rules.Apply(c, act, NoFight.Instance, new Random(1));
                    landed = fuse != null ? "합치기" : c.Items.FirstOrDefault(x => x.Template == o.Template && !s.Items.Any(y => y.Id == x.Id))?.Section;
                    gain = Evaluate(c, Opponents, Seeds).Value - baseVal;
                    gainWide = Evaluate(c, 12, wideSeeds, 5000).Value - baseWide;
                    var a1 = fighter.Margin(c, near, Seeds, 1000 + s.Day);
                    var a2 = fighter.Margin(c, wide, wideSeeds, 5000 + s.Day);
                    m = new { win = a1.Win - baseM.Win, score = a1.Score - baseM.Score, margin = a1.Margin - baseM.Margin };
                    mw = new { win = a2.Win - baseMW.Win, score = a2.Score - baseMW.Score, margin = a2.Margin - baseMW.Margin };
                }
                offers.Add(new
                {
                    name = o.Name, kind = o.Kind, tier = o.Tier, price = o.Price, size, afford = s.Gold >= o.Price, legal = act != null,
                    handRoom, stashRoom, fuse = fuse != null, sameOwned = s.Items.Any(x => x.Template == o.Template), landed,
                    gain, gainWide, near = m, wide = mw,
                });
            }
            // 두 장 사기: 살 수 있는 두 장을 차례로 산 판 가치(같은 상점에서 첫 장 뒤에도 살 수 있을 때만).
            double? bestPair = null;
            string? bestPairText = null;
            foreach (var a1 in buys)
                foreach (var a2 in buys.Where(b => b.Index > a1.Index))
                {
                    var c = s.Clone();
                    rules.Apply(c, a1, NoFight.Instance, new Random(1));
                    var second = c.Offers.FindIndex(x => x == s.Offers[a2.Index]);
                    if (second < 0 || !rules.CanTake(c, c.Offers[second]))
                        continue;
                    rules.Apply(c, new GameAction("Buy", second), NoFight.Instance, new Random(1));
                    if (Evaluate(c, Opponents, Seeds).Value - baseVal is { } g && (bestPair == null || g > bestPair))
                        (bestPair, bestPairText) = (g, $"{s.Offers[a1.Index].Name}+{s.Offers[a2.Index].Name}");
                }
            var room = RoomCandidate(s, legal, new Random(1), Opponents, Seeds);
            DiagRecords.Enqueue(JsonSerializer.Serialize(new
            {
                run = _runId, hero = s.Hero, day = s.Day, hour = s.Hour, gold = s.Gold, reason = chosen.Item2,
                hand = s.Items.Where(x => x.Section == "Hand").Select(x => $"{x.Name}/{x.Tier}/{x.Size}"),
                stash = s.Items.Where(x => x.Section == "Stash").Select(x => $"{x.Name}/{x.Tier}/{x.Size}"),
                baseVal, baseWide, baseNear = new { baseM.Win, baseM.Score, baseM.Margin, baseM.N }, baseWideM = new { baseMW.Win, baseMW.Score, baseMW.Margin, baseMW.N },
                offers, bestPair, bestPairText, room = room is { } r ? new { gain = r.Value - baseVal, r.Text } : null,
            }));
        }
        catch (Exception e)
        {
            DiagRecords.Enqueue(JsonSerializer.Serialize(new { error = e.Message, day = s.Day }));
        }
        return chosen;
    }

    /// <summary>③: 같은 상인이 새로 뽑을 상점의 최선 이득 평균(표본 2개, 지금 골드 기준).</summary>
    private double? NextShopGain(RunState s, double baseValue, Random rng, int samples = 2)
    {
        if (s.RerollQuery == null)
            return null;
        var gains = new List<double>();
        for (var k = 0; k < samples; k++)
        {
            var c = s.Clone();
            c.Gold += c.RerollCost; // 새로고침 비용은 빼지 않고 다음 시간의 같은 상점처럼 본다.
            rules.Apply(c, new GameAction("Reroll"), NoFight.Instance, new Random(rng.Next()));
            var best = 0.0;
            for (var i = 0; i < c.Offers.Count; i++)
            {
                if (!rules.CanTake(c, c.Offers[i]))
                    continue;
                var t = c.Clone();
                rules.Apply(t, new GameAction(c.Phase == Phase.Shop ? "Buy" : "Pick", i), NoFight.Instance, new Random(1));
                if (Evaluate(t, Opponents, Seeds).Value is { } v)
                    best = Math.Max(best, v - baseValue);
            }
            gains.Add(best);
        }
        return gains.Average();
    }

    /// <summary>검토용: 배치·정리 행동 없이 지금 단계의 본 선택만 고른다.</summary>
    public (GameAction, string) Recommend(RunState s, IReadOnlyList<GameAction> legal, Random rng) => s.Phase switch
    {
        Phase.Choice => ChooseEncounter(s, legal, rng),
        _ => ChooseTake(s, legal, rng, Opponents, Seeds),
    };

    /// <summary>판 가치. 계산 불가면 Value=null(숫자를 만들지 않음)과 막은 효과. 같은 보드는 캐시한다.</summary>
    /// <summary>Evaluate가 쓴 전투 결과(캐시). 같은 보드면 다시 돌리지 않는다.</summary>
    public EvalDetail Detail(RunState s, int opponents, int seeds, int seedBase = 1000)
    {
        Evaluate(s, opponents, seeds, seedBase);
        return _cache.TryGetValue(BoardKey(s, opponents, seeds, seedBase), out var d) ? d : new EvalDetail(null, "캐시 없음");
    }

    private static string BattleKey(RunState s) =>
        string.Join(",", s.Items.Where(i => i.Section == "Hand").OrderBy(i => i.Socket).Select(i => $"{i.Template[..8]}{i.Tier}@{i.Socket}"))
        + "|" + string.Join(",", s.Skills.Select(i => $"{i.Template[..8]}{i.Tier}").Order()) + $"|{s.HealthMax}";

    private static string BoardKey(RunState s, int opponents, int seeds, int seedBase) => BattleKey(s) + $"|{s.Day}|{opponents}x{seeds}|{seedBase}";

    public (double? Value, string? Reason) Evaluate(RunState s, int opponents, int seeds, int seedBase = 1000)
    {
        var board = BoardKey(s, opponents, seeds, seedBase);
        if (!_cache.TryGetValue(board, out var detail))
        {
            detail = fighter.EvaluateFull(s, Pool.NearDay(s.Day + ScoreDays[0], opponents), seeds, seedBase + s.Day);
            _cache[board] = detail;
        }
        if (detail.Score is not { } score)
            return (null, detail.Reason);
        for (var k = 1; k < ScoreDays.Length; k++)
        {
            if (ScoreAt(s, opponents, seeds, seedBase, ScoreDays[k]) is not { } more)
                return (null, "뒷날 상대 점수 없음");
            score += more;
        }
        score /= ScoreDays.Length;
        var stashValue = s.Items.Where(i => i.Section == "Stash").Sum(i => (i.Tier + 1) * i.Size) * 0.002;
        return (score + GoldValue(s, s.Gold) + s.Level * 0.01 + stashValue + s.Pending.Count * 0.02
            + TiedWeight * Tied(s) + GrowthWeight * Growth(s) + RuleBonus(s) + IncomeWorth(s)
            + (BuildFitWeight > 0 ? BuildFitWeight * BuildFit(s) : 0), null);
    }

    /// <summary>오늘에서 shift일 뒤 근처 기록 상대로 잰 전투 점수(캐시함).</summary>
    private double? ScoreAt(RunState s, int opponents, int seeds, int seedBase, int shift)
    {
        var key = BoardKey(s, opponents, seeds, seedBase) + $"|+{shift}";
        if (!_cache.TryGetValue(key, out var d))
        {
            d = fighter.EvaluateFull(s, Pool.NearDay(s.Day + shift, opponents), seeds, seedBase + s.Day);
            _cache[key] = d;
        }
        return d.Score;
    }

    /// <summary>뒤집힘 기록용: Evaluate와 같은 값이되 전투 점수만 shift일 뒤 상대 하나로 잰다.</summary>
    private double? EvaluateAt(RunState s, int shift)
    {
        if (Evaluate(s, Opponents, Seeds).Value is not { } total)
            return null;
        if (ScoreAt(s, Opponents, Seeds, 1000, ScoreDays[0]) is not { } first || ScoreAt(s, Opponents, Seeds, 1000, shift) is not { } at)
            return null;
        var avg = ScoreDays.Select(k => ScoreAt(s, Opponents, Seeds, 1000, k) ?? 0).Average();
        return total - avg + at;
    }

    private int Tied(RunState s) => s.Items.Sum(rules.SellPrice);

    private double RuleBonus(RunState s) =>
        ((Spend & 1) != 0 && s.Day <= 6 ? RuleWeight * s.Items.Count(IsEconomy) : 0)
        + (Rule is { } r && r.Applies(s) ? RuleWeight * s.Items.Count(i => r.Cards.Contains(i.Template)) : 0)
        - (EconomyCutGold > 0 && s.Gold >= EconomyCutGold
            ? RuleWeight * s.Items.Count(i => i.Section == "Hand" && i.HiddenTags.Any(t => t is "Value" or "EconomyReference")) : 0);

    /// <summary>
    /// 며칠 앞 경제: 전투 없이 Horizon일 동안 시간 시작 5번·날짜 시작 1번과 수입을 돌려, 늘어난 골드 + 묶인 판매가를 센다.
    /// 날짜 시작에 받는 카드는 빈칸이 없으면 못 받는다(가정). 상인 방문 발동은 넣지 않는다(방문 수를 모름).
    /// </summary>
    public double Growth(RunState s)
    {
        if (Horizon <= 0)
            return 0;
        var p = s.Clone();
        var rng = new Random(s.Day * 977 + s.Hour);
        var start = p.Gold + Tied(p);
        for (var d = 0; d < Horizon; d++)
        {
            for (var h = 0; h < 5; h++)
                rules.FireOwned(p, Rules.HourStarted, rng);
            p.Gold += p.Income;
            rules.FireOwned(p, Rules.DayStarted, rng);
        }
        // 수입은 모든 후보에 같게 붙으므로 빼고, 카드가 만든 차이만 본다.
        return (p.Gold + Tied(p) - start - s.Income * Horizon) / (double)Horizon;
    }

    /// <summary>
    /// 골드 가치 표를 만들 상점 기록(RUNAI_SHOPLOG=1). 돈 내는 상점에서 결정할 때마다 한 줄:
    /// 날·시간·골드·수입·새로고침 비용, 그리고 아이템·스킬마다 가격과 「골드를 빼고 잰 판 가치 이득」(돈이 모자란 카드도 골드를 채워 잰다).
    /// 표를 만드는 판은 골드 가치 0(RUNAI_GOLD_PERMILLE=0)으로 돌려 이득에 골드가 섞이지 않게 한다.
    /// </summary>
    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> ShopRecords = new();
    private static int _nextRun;
    private readonly int _runId = Interlocked.Increment(ref _nextRun);
    private int _shopVisit, _decisionInDraw, _drawSeen;

    private void RecordShop(RunState s, double bv, int opponents, int seeds)
    {
        // 상점 번호(_shopVisit), 몇 번째 뽑기인지(새로고침 횟수, draw), 그 뽑기 안에서 몇 번째 결정인지(decision).
        // 표는 draw=0·decision=0만 「들어간 상점」으로 세고, decision=0인 줄만 새로 뽑힌 카드 묶음으로 쓴다.
        if (_rerolls != _drawSeen)
        {
            _drawSeen = _rerolls;
            _decisionInDraw = 0;
        }
        var decision = _decisionInDraw++;
        var offers = new List<object>();
        for (var i = 0; i < s.Offers.Count; i++)
        {
            var o = s.Offers[i];
            if (o.Kind is not ("Item" or "Skill") || o.Price <= 0)
                continue;
            var c = s.Clone();
            c.Gold = Math.Max(c.Gold, o.Price);
            double? gain = null;
            if (rules.CanTake(c, c.Offers[i]))
            {
                rules.Apply(c, new GameAction("Buy", i), NoFight.Instance, new Random(1));
                c.Gold = s.Gold;
                if (Evaluate(c, opponents, seeds).Value is { } v)
                    gain = v - bv;
            }
            offers.Add(new { price = o.Price, gain, room = gain != null });
        }
        ShopRecords.Enqueue(System.Text.Json.JsonSerializer.Serialize(new
        {
            run = _runId, shop = _shopVisit, draw = _rerolls, decision,
            hero = s.Hero, day = s.Day, hour = s.Hour, gold = s.Gold, income = s.Income,
            reroll = s.RerollQuery != null ? s.RerollCost : (int?)null, offers,
        }));
    }

    private (GameAction, string) ChooseTake(RunState s, IReadOnlyList<GameAction> legal, Random rng, int opponents, int seeds)
    {
        var (baseValue, baseWhy) = Evaluate(s, opponents, seeds);
        if (Environment.GetEnvironmentVariable("RUNAI_SHOPLOG") == "1" && opponents == Opponents && seeds == Seeds && s.Phase == Phase.Shop && !s.Free && baseValue is { } bvLog)
            RecordShop(s, bvLog, opponents, seeds);
        var owned = s.Items.Select(i => i.Template).ToList();
        GameAction? best = null;
        RunState? bestAfter = null;
        var bestValue = double.NegativeInfinity;
        var blocked = new List<string>();
        var takes = legal.Where(a => a.Kind is "Buy" or "Pick").ToList();
        var scored = new List<(GameAction Action, double Value, RunState After)>();
        var nestedBase = rng.Next();
        var nestedCount = 0;
        var flat = new List<double>();
        var deep = new List<double>();
        foreach (var a in takes)
        {
            var clone = s.Clone();
            var offer = s.Offers[a.Index];
            var game = new Random(rng.Next());
            rules.Apply(clone, a, NoFight.Instance, game);
            double? nestedValue = null;
            if (NestedPicks && _nested == 0 && offer.Kind is "Step" or "Encounter" && (NestedWide ? MayChange(s, a) : OpensPick(offer.Template)))
            {
                nestedCount++;
                nestedValue = NestedMean(s, a, nestedBase, opponents, seeds);
            }
            var (v, why) = Evaluate(clone, opponents, seeds);
            if (_nested == 0 && offer.Kind is "Step" or "Encounter" && v is { } fv)
            {
                flat.Add(fv);
                deep.Add(nestedValue ?? fv);
            }
            if (nestedValue is { } nv)
                v = nv;
            if (v is not { } value)
            {
                blocked.Add($"{offer.Name} 판단 불가({why})");
                continue;
            }
            value += FitWeight * stats.Fit(s.Hero, owned, offer.Template);
            scored.Add((a, value, clone));
            if (value > bestValue)
                (best, bestValue, bestAfter) = (a, value, clone);
        }
        if (flat.Count >= 2 && opponents == Opponents)
        {
            Interlocked.Increment(ref StepScreens);
            if (TopTie(flat)) Interlocked.Increment(ref StepTiesFlat);
            if (TopTie(deep)) Interlocked.Increment(ref StepTiesDeep);
            if (nestedCount > 0) Interlocked.Increment(ref StepScreensNested);
            var tied = scored.Where(x => s.Offers[x.Action.Index].Kind is "Step" or "Encounter" && x.Value >= bestValue - 0.0005).ToList();
            if (tied.Count >= 2)
            {
                var details = tied.Select(x => Detail(x.After, opponents, seeds)).ToList();
                var kind = tied.Select(x => BattleKey(x.After)).Distinct().Count() == 1 ? "후보가 전투에 영향 없음"
                    : details.All(d => d.Win >= 1) ? "모두 이김"
                    : details.All(d => d.Win <= 0) ? "모두 짐"
                    : "그 밖";
                TieKinds.AddOrUpdate($"{(nestedCount > 0 ? "뒤 화면 잼" : "뒤 화면 안 잼")} / {kind}", 1, (_, n) => n + 1);
                if (kind == "후보가 전투에 영향 없음")
                {
                    // 보드가 같은 동률 나누기(BPP 2026-12-23): 후보마다 고른 뒤 무엇이 바뀌는지, 지금 AI가 무엇을 고르는지.
                    var kinds = tied.Select(x => StepKind(s, x.Action)).ToList();
                    for (var i = 0; i < tied.Count; i++)
                    {
                        TieCandKinds.AddOrUpdate(kinds[i], 1, (_, n) => n + 1);
                        TieCandNames.AddOrUpdate($"{kinds[i]} / {s.Offers[tied[i].Action.Index].Name}", 1, (_, n) => n + 1);
                    }
                    TieScreenKinds.AddOrUpdate(string.Join(" + ", kinds.Distinct().Order()), 1, (_, n) => n + 1);
                    var spread = tied.Max(x => x.Value) - tied.Min(x => x.Value);
                    var firstIdx = tied.Min(x => x.Action.Index);
                    var rule = spread < 1e-12 ? (best!.Index == firstIdx ? "값이 정확히 같음 → 앞 칸" : "값이 정확히 같음 → 앞 칸 아님")
                        : "값 차이 0.0005 안 → 작은 가산(골드·레벨)이 큰 쪽";
                    TieRules.AddOrUpdate(rule, 1, (_, n) => n + 1);
                }
            }
        }
        // 승률이 같은 후보 가르기(RUNAI_TIEBREAK=1, 기본 끔, BPP 2026-12-23): 값이 같은(0.0005 안) 후보끼리만
        // ① 이긴 전투의 내 남은 체력 비율 ② 진 전투에서 상대에게 입힌 체력 비율 순으로 견준다. 값에 더하지 않는다.
        if (TieBreak && best != null && _nested == 0)
        {
            var tied = scored.Where(x => x.Value >= bestValue - 0.0005).ToList();
            if (tied.Count >= 2)
            {
                static double Z(double v) => double.IsNaN(v) ? -1 : v;
                var ranked = tied.Select(x => (x, d: Detail(x.After, opponents, seeds)))
                    .OrderByDescending(t => Z(t.d.MyHp)).ThenByDescending(t => Z(t.d.FoeDmg)).ToList();
                var top = ranked[0];
                var second = ranked[1];
                if (Math.Abs(Z(top.d.MyHp) - Z(second.d.MyHp)) < 1e-9 && Math.Abs(Z(top.d.FoeDmg) - Z(second.d.FoeDmg)) < 1e-9)
                    Interlocked.Increment(ref TieUnbroken);
                else
                {
                    Interlocked.Increment(ref TieBroken);
                    (best, bestValue, bestAfter) = (top.x.Action, top.x.Value, top.x.After);
                }
            }
        }
        var roomPick = baseValue is { } ? RoomCandidate(s, legal, rng, opponents, seeds) : null;
        if (Environment.GetEnvironmentVariable("RUNAI_ROOM_DEBUG") == "1" && roomPick != null)
            Console.Error.WriteLine($"  [칸 판정] D{s.Day}H{s.Hour} 지금 {baseValue:F3}, 바로 사기 최선 {bestValue:F3}, 칸 만들기 {roomPick.Value.Value:F3}");
        if (baseValue is { } bv0 && roomPick is { } room
            && room.Value > Math.Max(bestValue, bv0) + 0.0005)
        {
            _room = ($"{s.Day}/{s.Hour}/{s.Encounter}", new Queue<string>(room.Others), room.Template);
            return (room.Sell, $"[칸 만들기] {room.Text}: 판 가치 {bv0:F3}→{room.Value:F3}{Recheck(s, room.After, bv0, opponents, seeds)}");
        }
        var exit = legal.FirstOrDefault(a => a.Kind == "Exit");
        var note = blocked.Count > 0 ? $" / {string.Join(", ", blocked)}" : "";
        // 고를 것이 하나뿐이면 판단할 필요가 없다.
        if (takes.Count == 0 && exit != null && baseValue is { } bvr && TryReroll(s, legal, bvr, 0, rng) is { } early)
            return early;
        if (takes.Count == 0 && exit != null && SpareReroll(s, legal) is { } spareEarly)
            return spareEarly;
        if (takes.Count == 0 && exit != null)
            return (exit, (roomPick != null ? $"칸을 만들어 사도 판 가치가 오르지 않음({roomPick.Value.Value:F3}): " : "살 수 있는 것이 없음: ") + string.Join(", ", s.Offers.Select(o =>
                $"{o.Name} {o.Price}금({(s.Gold < (s.Free || s.Phase == Phase.Pick ? 0 : o.Price) ? "돈 부족" : o.Kind == "Item" ? "칸 없음" : "?")})")));
        if (baseValue is not { } bv)
        {
            // 지금 보드를 잴 수 없으면 「안 사고 나가기」와 비교할 수 없다. 잴 수 있는 후보가 있을 때만 그중 최선을 고른다.
            if (best != null)
                return (best, $"{s.Offers[best.Index].Name}: 지금 보드 판단 불가({baseWhy}), 잴 수 있는 후보 중 최선 {bestValue:F3}{note}");
            if (exit == null && takes.Count == 1)
                return (takes[0], "남은 선택지가 하나");
            return (Undecided, $"지금 보드와 모든 후보가 판단 불가({baseWhy}){note}");
        }
        if ((Spend & 4) != 0 && best != null && exit != null && s.Phase == Phase.Shop && !s.Free && bestValue > bv
            && NextShopGain(s, bv, rng) is { } next && bestValue - bv < next)
            return (exit, $"[저축] 이 상점 최선 이득 {bestValue - bv:F3} < 새 상점 기대 이득 {next:F3}, 돈을 모음{note}");
        if (FreeSkill && exit != null && (s.Phase == Phase.Pick || s.Free) && scored.Count > 0
            && s.Offers.All(o => o.Kind == "Skill") && FreeSkillPick(s, scored, rng) is { } skillPick)
        {
            var offer = s.Offers[skillPick.Action.Index];
            return (skillPick.Action, $"[무료 스킬] {offer.Name}: 판 가치 {bv:F3}→{skillPick.Value:F3}, 나가기보다 고름{note}");
        }
        // 무료 보상은 판 가치가 크게 떨어지지 않으면 받는다(골드·나중 가치). 떨어지면 건너뛴다.
        if (best != null && (bestValue > bv + 0.0005 || exit == null || (s.Phase == Phase.Pick && bestValue > bv - 0.01)
            || (FreeTake && (s.Phase == Phase.Pick || s.Free) && bestValue > bv - Flip)))
        {
            var offer = s.Offers[best.Index];
            return (best, $"{offer.Name}: 판 가치 {bv:F3}→{bestValue:F3}{note}{Recheck(s, bestAfter!, bv, opponents, seeds)}");
        }
        if (best == null && exit == null)
            return takes.Count > 0 ? (Undecided, $"모든 후보가 판단 불가{note}") : (legal[0], "남은 행동");
        if (TryReroll(s, legal, bv, best != null ? bestValue - bv : 0, rng) is { } rr)
            return (rr.Item1, rr.Item2 + note);
        if (exit != null && SpareReroll(s, legal) is { } spare)
            return (spare.Item1, spare.Item2 + note);
        if (exit != null)
            return (exit, best == null ? $"잴 수 있는 후보가 없음({bv:F3}){note}" : $"사도 판 가치가 오르지 않음({bv:F3}){note}");
        return (legal[0], "남은 행동");
    }

    /// <summary>
    /// 단계·만남 후보(이벤트 단계, 레벨업 만남)를 고른 뒤 열리는 고르기 화면을 가벼운 평가로 끝까지 골라 본 상태로 잰다
    /// (RUNAI_NESTED_PICKS, 기본 켬, 2026-12-23). 끄면 고른 직후 상태만 재서, 뒤에 열리는 스킬·아이템 고르기가 값 0으로 잡힌다
    /// (실제는 Tiny Furry Creature에서 스킬로 이어지는 Feed It을, 가상은 Pet It을 고름). 무작위 결과는 앞보기 자기 난수로 뽑는다.
    /// </summary>
    public bool NestedPicks { get; init; } = Knob("RUNAI_NESTED_PICKS", 1) == 1;

    [ThreadStatic] private static int _nested;

    /// <summary>값이 같은 후보를 남은 체력·입힌 피해로 가를지(RUNAI_TIEBREAK, 기본 0). RUNAI_MARGIN과 다르다: 값에 섞지 않는다.</summary>
    public bool TieBreak { get; init; } = Knob("RUNAI_TIEBREAK", 0) == 1;

    /// <summary>값이 같은 단계·만남 화면의 원인별 수, 가르기로 가른 수와 가를 수 없던 수.</summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> TieKinds = new();
    public static int TieBroken, TieUnbroken;

    /// <summary>뒤 화면을 몇 번 뽑아 평균할지(RUNAI_NESTED_DRAWS, 기본 8). 후보마다 같은 난수 묶음(nestedBase + k)을 쓴다.</summary>
    public int NestedDraws { get; init; } = Knob("RUNAI_NESTED_DRAWS", 8);

    /// <summary>
    /// 뒤 화면을 재는 조건 넓히기(RUNAI_NESTED_WIDE, 기본 켬(BPP 2026-12-23 결정), 0이면 끔): 설명의 「Choose」 대신, 들어가면 보드·스킬·골드·경험치(수입·레벨·최대 체력 포함) 중
    /// 하나라도 바뀌거나 새 화면이 열릴 수 있는 단계는 모두 잰다. 상점은 진열을 뽑아 지금 골드로 가장 나은 한 번의 구매까지, 이벤트는 고르기와 결과까지 본다.
    /// 뽑기는 앞보기 자기 난수(판 진행 난수와 다른 묶음)로 NestedDraws번 평균한다.
    /// </summary>
    public bool NestedWide { get; init; } = Knob("RUNAI_NESTED_WIDE", 1) == 1;

    /// <summary>
    /// 점수를 잴 상대 날짜(RUNAI_SCORE_DAYS, 기본 「0」 = 오늘 근처 상대만, BPP 2026-12-23): 「0,2,4」면 오늘·2일 뒤·4일 뒤 근처 기록 상대로
    /// 각각 전투 점수를 재고 똑같은 무게로 평균한다. 스킬·인챈트처럼 판 끝까지 남는 것의 값이 바로 다음 전투만 보면 빠지는지 보는 손잡이다.
    /// 실제 PvP 상대를 바꾸는 RUNAI_OPP_SPREAD와는 다르다.
    /// </summary>
    public int[] ScoreDays { get; init; } = (Environment.GetEnvironmentVariable("RUNAI_SCORE_DAYS") ?? "0")
        .Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();

    /// <summary>뒤집힘 기록(RUNAI_FLIPLOG=1): 스킬·인챈트를 고를 수 있었는데 고르지 않은 화면에서 고른 것과 안 고른 것의 값을 오늘·2일 뒤·4일 뒤 상대로 따로 잰다.</summary>
    public bool FlipLog { get; init; } = Knob("RUNAI_FLIPLOG", 0) == 1;
    public static readonly System.Collections.Concurrent.ConcurrentQueue<string> FlipRecords = new();

    public static int FlipScreens, FlipTaken;

    private void FlipCheck(RunState s, IReadOnlyList<GameAction> legal, GameAction chosen)
    {
        if (s.Phase is not (Phase.Pick or Phase.Shop))
            return;
        // 스킬·인챈트를 얻는 후보: 진열의 스킬·인챈트, 또는 고르면 스킬·인챈트 진열이 열리거나 스킬·인챈트가 바로 생기는 단계(2026-12-23 넓힘).
        var after = new Dictionary<GameAction, RunState>();
        RunState Applied(GameAction a)
        {
            if (!after.TryGetValue(a, out var c))
            {
                c = s.Clone();
                rules.Apply(c, a, NoFight.Instance, new Random(1));
                after[a] = c;
            }
            return c;
        }
        static int Enchants(RunState r) => r.Items.Count(i => i.Enchant != null);
        bool OpensLasting(RunState c) => c.Phase is Phase.Pick or Phase.Shop && c.Offers.Any(o => o.Kind is "Skill" or "Enchant");
        bool Lasting(GameAction a)
        {
            if (a.Kind is not ("Pick" or "Buy") || a.Index < 0 || a.Index >= s.Offers.Count)
                return false;
            if (s.Offers[a.Index].Kind is "Skill" or "Enchant")
                return true;
            var c = Applied(a);
            return c.Skills.Count > s.Skills.Count || Enchants(c) > Enchants(s) || OpensLasting(c) && Opened(s, a, c);
        }
        var alts = legal.Where(Lasting).ToList();
        if (alts.Count == 0)
            return;
        Interlocked.Increment(ref FlipScreens);
        if (Lasting(chosen))
        {
            Interlocked.Increment(ref FlipTaken);
            return;
        }
        double?[] Values(GameAction a)
        {
            var c = Applied(a);
            // 스킬·인챈트 진열이 열리면 그 진열에서 날짜별로 가장 나은 하나를 고른 값으로 잰다.
            if (OpensLasting(c) && c.Offers.Count > 0)
            {
                var best = new double?[3];
                for (var i = 0; i < c.Offers.Count; i++)
                {
                    if (c.Offers[i].Kind is not ("Skill" or "Enchant"))
                        continue;
                    var t = c.Clone();
                    rules.Apply(t, new GameAction(c.Free ? "Pick" : "Buy", i), NoFight.Instance, new Random(1));
                    double?[] v = [EvaluateAt(t, 0), EvaluateAt(t, 2), EvaluateAt(t, 4)];
                    for (var k = 0; k < 3; k++)
                        if (v[k] is { } x && (best[k] == null || x > best[k]))
                            best[k] = x;
                }
                if (best.All(b => b != null))
                    return best;
            }
            return [EvaluateAt(c, 0), EvaluateAt(c, 2), EvaluateAt(c, 4)];
        }
        var mine = Values(chosen);
        var others = alts.Select(a => new { kind = s.Offers[a.Index].Kind, name = s.Offers[a.Index].Name, v = Values(a) }).ToList();
        var chosenName = chosen.Index >= 0 && chosen.Index < s.Offers.Count && chosen.Kind is "Pick" or "Buy" ? s.Offers[chosen.Index].Name : chosen.Kind;
        FlipRecords.Enqueue(System.Text.Json.JsonSerializer.Serialize(new { run = _runId, day = s.Day, hour = s.Hour, phase = s.Phase.ToString(), chosen = chosenName, chosenKind = chosen.Kind, mine, others }));
    }


    /// <summary>고른 뒤 새 고르기 화면이 열렸나: 고르기·상점 상태이고, 진열이 고르기 전 화면에서 고른 것을 뺀 나머지와 다르면 새 화면이다.</summary>
    private static bool Opened(RunState s, GameAction a, RunState c)
    {
        if (c.Phase is not (Phase.Shop or Phase.Pick) || c.Offers.Count == 0)
            return false;
        var rest = s.Offers.Where((_, i) => i != a.Index).Select(o => o.Template).Order();
        return !c.Offers.Select(o => o.Template).Order().SequenceEqual(rest);
    }

    /// <summary>들어가면 무엇이든 바뀔 수 있는가: 서로 다른 앞보기 난수 3개로 적용해 하나라도 상태가 바뀌면 참.</summary>
    private bool MayChange(RunState s, GameAction a)
    {
        for (var k = 0; k < 3; k++)
        {
            var c = s.Clone();
            rules.Apply(c, a, NoFight.Instance, new Random(104729 * (k + 1)));
            if (Opened(s, a, c))
                return true;
            if (c.Gold != s.Gold || c.Xp != s.Xp || c.Level != s.Level || c.Income != s.Income || c.HealthMax != s.HealthMax
                || c.Items.Count != s.Items.Count || c.Skills.Count != s.Skills.Count
                || c.Items.Zip(s.Items).Any(p => p.First.Template != p.Second.Template || p.First.Tier != p.Second.Tier || p.First.Enchant != p.Second.Enchant
                    || !p.First.AttrBonus.OrderBy(x => x.Key).SequenceEqual(p.Second.AttrBonus.OrderBy(x => x.Key))))
                return true;
        }
        return false;
    }

    /// <summary>단계·만남 후보 화면 수, 그중 뒤 화면을 잰 화면 수, 1등 값이 같은(차이 0.0005 이하) 화면 수(고른 직후 값 / 뒤 화면까지 본 값).</summary>
    public static int StepScreens, StepScreensNested, StepTiesFlat, StepTiesDeep;

    private static bool TopTie(List<double> v)
    {
        var o = v.OrderByDescending(x => x).ToList();
        return o.Count >= 2 && o[0] - o[1] <= 0.0005;
    }

    /// <summary>
    /// 앞보기는 고르기 전에 보이는 것만 쓴다(BPP 2026-12-23): 단계 설명 문구에 「Choose」(고르기 화면이 열림)가 있을 때만 뒤 화면을 잰다.
    /// 예) Feed It 「(if you have a Food) Choose a Skill」은 잼, Pet It 「Gain … Max Health」는 고른 직후 값만 씀.
    /// </summary>
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> TieCandKinds = new();
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> TieCandNames = new();
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> TieScreenKinds = new();
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> TieRules = new();

    /// <summary>
    /// 단계 후보를 고르면 무엇이 바뀌는지(집계용): 서로 다른 난수 3개로 적용해 본다.
    /// 상점 / 뒤에 스킬·아이템·단계 고르기 / 아이템·스킬 바로 받음 / 골드·경험치·수입 / 변화 없음, 결과가 난수마다 다르면 「(무작위)」, 못 푼 효과가 있으면 「자료로 결과 모름」.
    /// </summary>
    private string StepKind(RunState s, GameAction a)
    {
        var results = new List<string>();
        string kind = "";
        var unsolved = false;
        for (var k = 0; k < 3; k++)
        {
            var c = s.Clone();
            var u0 = Spawner.ThreadUnsolved;
            var e0 = c.EffectsEstimated;
            rules.Apply(c, a, NoFight.Instance, new Random(7919 * (k + 1)));
            unsolved |= Spawner.ThreadUnsolved > u0 || c.EffectsEstimated > e0;
            var opened = Opened(s, a, c);
            var nextKinds = c.Offers.Select(o => o.Kind).Distinct().ToList();
            var k0 = c.Phase == Phase.Shop && !c.Free && opened ? "상점"
                : opened && nextKinds.All(x => x == "Skill") ? "뒤에 스킬 고르기"
                : opened && nextKinds.All(x => x == "Item") ? "뒤에 아이템 고르기"
                : opened ? "뒤에 단계·섞인 고르기"
                : c.Items.Count + c.Skills.Count > s.Items.Count + s.Skills.Count ? "아이템·스킬 바로 받음"
                : c.Gold != s.Gold || c.Xp != s.Xp || c.Level != s.Level || c.Income != s.Income || c.HealthMax != s.HealthMax ? "골드·경험치·수입"
                : "변화 없음";
            if (k == 0)
                kind = k0;
            results.Add($"{c.Gold}/{c.Xp}/{c.Income}/{string.Join(",", c.Items.Select(i => i.Template + i.Tier + i.Enchant).Order())}/{string.Join(",", c.Skills.Select(i => i.Template).Order())}/{string.Join(",", c.Offers.Select(o => o.Template + o.Tier))}");
        }
        if (unsolved)
            return "자료로 결과 모름";
        return results.Distinct().Count() > 1 ? kind + "(무작위)" : kind;
    }

    private bool OpensPick(string template)
    {
        if (!rules.Data.HasCard(template))
            return false;
        var def = rules.Data.Card(template);
        return def.TryGetProperty("Localization", out var loc) && loc.ValueKind == JsonValueKind.Object
            && loc.TryGetProperty("Description", out var d) && d.ValueKind == JsonValueKind.Object
            && GameData.Str(d, "Text").Contains("Choose", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>후보를 고른 뒤 열리는 화면을 NestedDraws번 뽑아, 그때마다 가장 좋은 후보를 고른 상태의 판 가치 평균.</summary>
    private double? NestedMean(RunState s, GameAction a, int nestedBase, int opponents, int seeds)
    {
        double total = 0;
        var n = 0;
        for (var k = 0; k < NestedDraws; k++)
        {
            var clone = s.Clone();
            var game = new Random(nestedBase + k);
            rules.Apply(clone, a, NoFight.Instance, game);
            RollNested(clone, game);
            if (Evaluate(clone, opponents, seeds).Value is { } v)
            {
                total += v;
                n++;
            }
        }
        return n > 0 ? total / n : null;
    }

    /// <summary>
    /// 무료 스킬 규칙(RUNAI_FREE_SKILL, 기본 켬, 2026-12-23 BPP 결정). 스킬만 있는 무료 화면에서는 나가지 않고 고른다.
    /// 무료이고 칸을 차지하지 않아, 판 가치가 조금 낮게 나온 것은 전투 표본 잡음으로 본다. 여럿이면 값이 높은 것,
    /// 같으면 내 카드로 조건이 채워지는 것 → 높은 등급 → 무작위. 내게 불리한 효과가 있는 스킬은 이 규칙에서 빼고 값으로 정한다.
    /// 아이템·골드가 섞인 화면, 아이템에는 쓰지 않는다(RUNAI_FREE_TAKE와 별개).
    /// </summary>
    public bool FreeSkill { get; init; } = Knob("RUNAI_FREE_SKILL", 1) == 1;

    private (GameAction Action, double Value)? FreeSkillPick(RunState s, List<(GameAction Action, double Value, RunState After)> scored, Random rng)
    {
        var ok = scored.Where(x => !SelfHarm(s.Offers[x.Action.Index].Template)).ToList();
        if (ok.Count == 0)
            return null;
        var top = ok.Max(x => x.Value);
        var ties = ok.Where(x => x.Value >= top - 1e-9).ToList();
        var pick = ties
            .OrderByDescending(x => SkillFits(s, s.Offers[x.Action.Index].Template))
            .ThenByDescending(x => s.Offers[x.Action.Index].Tier)
            .ThenBy(_ => rng.Next())
            .First();
        return (pick.Action, pick.Value);
    }

    private static IEnumerable<JsonElement> Walk(JsonElement e)
    {
        yield return e;
        if (e.ValueKind == JsonValueKind.Object)
            foreach (var p in e.EnumerateObject())
                foreach (var x in Walk(p.Value))
                    yield return x;
        else if (e.ValueKind == JsonValueKind.Array)
            foreach (var v in e.EnumerateArray())
                foreach (var x in Walk(v))
                    yield return x;
    }

    /// <summary>스킬 능력·오라의 조건에 적힌 태그를 가진 내 카드 수(조건이 채워지는 정도).</summary>
    private int SkillFits(RunState s, string template)
    {
        if (!rules.Data.HasCard(template))
            return 0;
        var tags = Walk(rules.Data.Card(template)).Where(e => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("Tags", out var t) && t.ValueKind == JsonValueKind.Array)
            .SelectMany(e => e.GetProperty("Tags").EnumerateArray().Select(t => t.GetString() ?? "")).ToHashSet();
        return tags.Count == 0 ? 0 : s.Items.Count(i => i.Tags.Any(tags.Contains));
    }

    /// <summary>내게 불리한 효과: 대상이 나(Self)인 피해·화상·독 행동이 있으면 불리하다고 본다(설명 문구 대신 자료로 판정, 추정).</summary>
    private bool SelfHarm(string template) =>
        rules.Data.HasCard(template) && Walk(rules.Data.Card(template)).Any(e => e.ValueKind == JsonValueKind.Object
            && GameData.Str(e, "$type") is "TActionPlayerDamage" or "TActionPlayerBurnApply" or "TActionPlayerPoisonApply"
            && Walk(e).Any(t => t.ValueKind == JsonValueKind.Object && GameData.Str(t, "TargetMode") == "Self"));

    private void RollNested(RunState clone, Random game)
    {
        _nested++;
        try
        {
            for (var step = 0; step < 12 && clone.Phase is Phase.Shop or Phase.Pick; step++)
            {
                var next = rules.Legal(clone).Where(x => x.Kind is "Buy" or "Pick" or "Exit").ToList();
                if (next.Count == 0)
                    break;
                var (choice, _) = ChooseTake(clone, next, game, 2, 1);
                if (choice == Undecided)
                    break;
                var paidShop = clone.Phase == Phase.Shop && !clone.Free && choice.Kind == "Buy";
                rules.Apply(clone, choice, NoFight.Instance, game);
                // 넓힌 앞보기는 상점에서 한 번만 산다(BPP: 지금 골드로 가장 나은 한 번의 구매까지).
                if (NestedWide && paidShop)
                    break;
            }
        }
        finally { _nested--; }
    }

    /// <summary>
    /// n1(RUNAI_REROLL_SPARE=1, 기본 끔): 살 것이 없어 나가려 할 때, 새로고침이 남아 있고 비용을 낸 뒤 골드가 이 상점의 가장 비싼 아이템·스킬 값 이상이면
    /// 판 가치와 상관없이 새로고침한다. 골드가 남는 동안 카드를 더 보는 것이 이득인지 재는 갈래다. 새로고침 횟수는 카드 자료 제한과 RerollCap을 따른다.
    /// </summary>
    public bool RerollSpare { get; init; } = Knob("RUNAI_REROLL_SPARE", 0) == 1;

    private (GameAction, string)? SpareReroll(RunState s, IReadOnlyList<GameAction> legal)
    {
        if (!RerollSpare || s.Phase != Phase.Shop || s.Free || _rerolls >= RerollCap || legal.FirstOrDefault(a => a.Kind == "Reroll") is not { } reroll)
            return null;
        var dearest = s.Offers.Where(o => o.Kind is "Item" or "Skill" && o.Price > 0).Select(o => o.Price).DefaultIfEmpty(0).Max();
        if (dearest <= 0 || s.Gold - s.RerollCost < dearest)
            return null;
        _rerolls++;
        return (reroll, $"[남는 골드 새로고침] 비용 {s.RerollCost}금을 내도 골드 {s.Gold - s.RerollCost} ≥ 이 상점 최고 값 {dearest}금 ({_rerolls}번째)");
    }

    /// <summary>새로고침 상한(무한 반복 방지). 걸린 횟수는 RerollCapHits에 센다.</summary>
    public int RerollCap { get; init; } = Knob("RUNAI_REROLL_CAP", 10);
    public static int RerollCapHits;

    /// <summary>
    /// 새로고침 판단. 같은 상점을 3번 새로 뽑아 본 최선 이득의 평균(NextShopGain)에서 새로고침 비용의 골드 가치(비용 × GoldWeight)를 뺀 값이
    /// 지금 상점의 최선 이득(currentGain, 없으면 0)보다 0.0005 넘게 크면 새로고침한다.
    /// 지킬 최소 골드: 새로고침 뒤에 지금 상점에서 가장 싼 아이템·스킬을 살 수 있는 골드. 그보다 적게 남으면 새로 뽑아도 살 수 없을 가능성이 커서다.
    /// </summary>
    private (GameAction, string)? TryReroll(RunState s, IReadOnlyList<GameAction> legal, double bv, double currentGain, Random rng)
    {
        var reroll = legal.FirstOrDefault(a => a.Kind == "Reroll");
        if (reroll == null || s.Phase != Phase.Shop)
            return null;
        if (_rerolls >= RerollCap)
        {
            Interlocked.Increment(ref RerollCapHits);
            return null;
        }
        var cheapest = s.Offers.Where(o => o.Kind is "Item" or "Skill" && o.Price > 0).Select(o => o.Price).DefaultIfEmpty(0).Min();
        if (s.Gold - s.RerollCost < cheapest)
            return null;
        if (NextShopGain(s, bv, rng, 3) is not { } next)
            return null;
        var costValue = GoldValue(s, s.Gold) - GoldValue(s, s.Gold - s.RerollCost);
        var gain = next - costValue;
        if (gain <= Math.Max(0, currentGain) + 0.0005)
            return null;
        _rerolls++;
        var cap = _rerolls == RerollCap ? " [새로고침 상한 도달]" : "";
        return (reroll, $"[새로고침] 새 상점 기대 이득 {next:F3} − 비용 {s.RerollCost}금 가치 {costValue:F3} = {gain:F3} > 지금 최선 {Math.Max(0, currentGain):F3} (골드 {s.Gold}, {_rerolls}번째){cap}");
    }

    /// <summary>잡음 확인(RUNAI_NOISE=1): 고른 행동의 이득을 다른 시드 묶음으로 다시 잰다. 처음 잰 이득과 함께 이유 끝에 붙인다.</summary>
    private string Recheck(RunState s, RunState after, double bv, int opponents, int seeds)
    {
        if (Environment.GetEnvironmentVariable("RUNAI_NOISE") != "1")
            return "";
        if (Evaluate(after, opponents, seeds).Value is not { } a1
            || Evaluate(after, opponents, seeds, 7000).Value is not { } a2 || Evaluate(s, opponents, seeds, 7000).Value is not { } b2)
            return "";
        return $" ⟨잡음 처음 {a1 - bv:+0.0000;-0.0000} 다시 {a2 - b2:+0.0000;-0.0000}⟩";
    }

    /// <summary>
    /// 만남 하나를 rollouts번 미리 진행해 판 가치 평균을 잰다. 이어지는 상점·보상은 가벼운 평가(상대 2·시드 1)로 고르고,
    /// 끝난 판은 opponents × seeds로 잰다. 함께 미리보기 평균의 받은 카드 수·골드 변화·수입 변화, 상점이면 본 카드의 가장 싼 가격(없으면 -1).
    /// </summary>
    private (double Mean, double Spread, string? Why, (int Cards, int Gold, int Income, int MinPrice) Info) ScoreEncounter(
        RunState s, GameAction a, Random rng, int rollouts, int opponents, int seeds)
    {
        double total = 0;
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        int cards = 0, gold = 0, income = 0, minPrice = -1;
        for (var r = 0; r < rollouts; r++)
        {
            var clone = s.Clone();
            var game = new Random(rng.Next());
            var model = new ModelFighter(fighter);
            rules.Apply(clone, a, model, game);
            if (clone.Phase == Phase.Shop && !clone.Free)
            {
                var prices = clone.Offers.Where(o => o.Kind is "Item" or "Skill" && o.Price > 0).Select(o => o.Price).ToList();
                if (prices.Count > 0)
                    minPrice = minPrice < 0 ? prices.Min() : Math.Min(minPrice, prices.Min());
            }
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
                return (0, 0, clone.Undecided, default);
            var (v, vwhy) = Evaluate(clone, opponents, seeds);
            if (v is not { } value)
                return (0, 0, vwhy, default);
            total += value;
            (lo, hi) = (Math.Min(lo, value), Math.Max(hi, value));
            cards += clone.Items.Count + clone.Skills.Count - s.Items.Count - s.Skills.Count;
            gold += clone.Gold - s.Gold;
            income += clone.Income - s.Income;
        }
        return (total / rollouts, hi - lo, null, (Math.Sign(cards), Math.Sign(gold), Math.Sign(income), minPrice));
    }

    private (GameAction, string) ChooseEncounter(RunState s, IReadOnlyList<GameAction> legal, Random rng)
    {
        var encounters = legal.Where(a => a.Kind == "Encounter").ToList();
        if (encounters.Count == 1)
            return (encounters[0], s.Offers[encounters[0].Index].Name == "PvP" ? "PvP 시간" : "선택지가 하나");
        GameAction? best = null;
        var bestValue = double.NegativeInfinity;
        var notes = new List<string>();
        var scored = new List<(GameAction A, double Mean, double Spread)>();
        var info = new Dictionary<GameAction, (int Cards, int Gold, int Income, int MinPrice)>();
        foreach (var a in encounters)
        {
            var (mean, spread, why, inf) = ScoreEncounter(s, a, rng, Rollouts, 2, 1);
            if (why != null)
            {
                notes.Add($"{s.Offers[a.Index].Name} 판단 불가({why})");
                continue;
            }
            notes.Add($"{s.Offers[a.Index].Name} {mean:F3}");
            scored.Add((a, mean, spread));
            info[a] = inf;
            if (mean > bestValue)
                (best, bestValue) = (a, mean);
        }
        // c2: 1위와 Flip 안의 후보만 넓게 다시 잰다. 다시 잰 값으로 1위를 정한다.
        if (EncRefine && best != null && scored.Count(x => bestValue - x.Mean < Flip) > 1)
        {
            var close = scored.Where(x => bestValue - x.Mean < Flip).ToList();
            var again = new List<string>();
            GameAction? best2 = null;
            var bestValue2 = double.NegativeInfinity;
            var scored2 = new List<(GameAction A, double Mean, double Spread)>();
            foreach (var x in close)
            {
                var (mean, spread, why, inf) = ScoreEncounter(s, x.A, rng, EncRollouts, EncOpponents, EncSeeds);
                if (why != null)
                {
                    again.Add($"{s.Offers[x.A.Index].Name} 판단 불가({why})");
                    continue;
                }
                again.Add($"{s.Offers[x.A.Index].Name} {mean:F3}");
                scored2.Add((x.A, mean, spread));
                info[x.A] = inf;
                if (mean > bestValue2)
                    (best2, bestValue2) = (x.A, mean);
            }
            if (best2 != null)
            {
                notes.Add($"[다시 잼 상대 {EncOpponents}·시드 {EncSeeds}·미리보기 {EncRollouts}] {string.Join(", ", again)}");
                (best, bestValue, scored) = (best2, bestValue2, scored2);
            }
        }
        // c3: 1위와 Flip 안이면 사용자 원칙의 순서로 고른다.
        if (EncOrder && best != null)
        {
            var close = scored.Where(x => bestValue - x.Mean < Flip).ToList();
            if (close.Count > 1)
            {
                var room = Rules.FreeSpan(s, "Hand", 1, null) >= 0 || Rules.FreeSpan(s, "Stash", 1, null) >= 0;
                int Rank(GameAction a)
                {
                    var i = info[a];
                    if (rules.IsShop(s.Offers[a.Index].Template))
                        return room && i.MinPrice >= 0 && s.Gold >= i.MinPrice ? 1 : 4;
                    if (i.Cards > 0 && i.Gold >= 0)
                        return 2;
                    if (i.Gold > 0 || i.Income > 0)
                        return 3;
                    return 4;
                }
                var pick = close.OrderBy(x => Rank(x.A)).ThenByDescending(x => x.Mean).First();
                if (pick.A != best)
                    return (pick.A, $"[비슷할 때 순서] {s.Offers[pick.A.Index].Name}(순서 {Rank(pick.A)}): 1위와 차이 {bestValue - pick.Mean:F4} < {Flip} / 앞보기 {string.Join(", ", notes)}");
            }
        }
        if (best == null)
            return (Undecided, $"모든 만남이 판단 불가: {string.Join(", ", notes)}");
        // 흔들림 = 같은 만남의 미리보기(Rollouts번) 값 중 최대−최소. RUNAI_DIAG=1이나 상점 동점 규칙을 켜면 로그 끝 ⟨⟩에 남긴다.
        var spreads = ShopTie || Environment.GetEnvironmentVariable("RUNAI_DIAG") == "1"
            ? " ⟨흔들림 " + string.Join(", ", scored.Select(x => $"{s.Offers[x.A.Index].Name} {x.Spread:F4}")) + "⟩"
            : "";
        if (ShopTie && !rules.IsShop(s.Offers[best.Index].Template) && s.Gold >= ShopTieGold)
        {
            var top = scored.First(x => x.A == best);
            var shop = scored.Where(x => rules.IsShop(s.Offers[x.A.Index].Template)).OrderByDescending(x => x.Mean).FirstOrDefault();
            if (shop.A != null && bestValue - shop.Mean < Math.Max(top.Spread, shop.Spread))
                return (shop.A, $"[상점 동점] {s.Offers[shop.A.Index].Name}: 1등과 차이 {bestValue - shop.Mean:F4} < 흔들림 {Math.Max(top.Spread, shop.Spread):F4}, 골드 {s.Gold} / 앞보기 {string.Join(", ", notes)}{spreads}");
        }
        return (best, $"앞보기 {string.Join(", ", notes)}{spreads}");
    }

    /// <summary>앞보기 안의 몬스터 전투: 엔진 한 번으로 정한다(계산 불가면 판단 불가).</summary>
    private sealed class ModelFighter(EngineFighter engine) : IFighter
    {
        public FightOutcome Fight(RunState run, Opponent opponent, Random rng) => engine.Once(run, opponent, 12345);
    }

    internal sealed class NoFight : IFighter
    {
        public static readonly NoFight Instance = new();
        public FightOutcome Fight(RunState run, Opponent opponent, Random rng) => FightOutcome.Loss;
    }
}
