using System.Text.Json;

namespace RunAi;

/// <summary>전투 하나의 결과. Won이 null이면 판단 불가(엔진이 계산하지 못함)이고 Reason에 막은 효과를 적는다.</summary>
public readonly record struct FightOutcome(bool? Won, string? Reason = null)
{
    public static FightOutcome Win => new(true);
    public static FightOutcome Loss => new(false);
}

/// <summary>전투 결과를 정하는 쪽. 가상 판은 결과만 받는다. 계산할 수 없으면 승패를 지어내지 않고 판단 불가를 돌려준다.</summary>
public interface IFighter
{
    FightOutcome Fight(RunState run, Opponent opponent, Random rng);
}

/// <summary>
/// 가상 판 규칙. 근거는 GameData.db(game_modes, day_hours, level_ups, 카드 정의)와 기록 1,742건이다.
/// 근거가 기록 빈도뿐이거나 없는 값은 Estimates에 적는다.
/// </summary>
public sealed partial class Rules(GameData data, OpponentPool opponents)
{
    /// <summary>
    /// 상대 넓히기(RUNAI_OPP_SPREAD=N, 기본 0 = 끔): PvP 상대를 그날 ±N일 기록 상대 모두에서 고른다.
    /// 고르는 것은 (판 시드, 날)로 정해져 갈래가 달라도 같은 시드·같은 날이면 같은 상대다. 실제 기록 보드만 쓴다.
    /// </summary>
    public static readonly int OpponentSpread = int.TryParse(Environment.GetEnvironmentVariable("RUNAI_OPP_SPREAD"), out var spread) ? spread : 0;

    public const int StartGold = 15, StartIncome = 5, StartXp = 2, StartPrestige = 20, StartHealth = 300;
    public const int VictoriesToWin = 10;

    /// <summary>레벨업에 필요한 경험치. 근거: game_modes.ExperiencePerLevel=8, 기록에서 레벨마다 경험치 7까지는 레벨이 그대로(재생 대조 85%).</summary>
    public const int XpPerLevel = 8;

    /// <summary>레벨 → 최대 체력. 근거: 기록에서 레벨이 바뀐 직후 HealthMax의 최솟값(아이템 보너스 없는 값).</summary>
    public static readonly int[] HealthByLevel =
        [0, 300, 400, 550, 750, 1000, 1300, 1650, 2100, 2600, 3200, 3900, 4700, 5500, 6400, 7200, 8160, 9280];

    public static readonly string[] Estimates =
    [
        "시간이 지날 때 경험치 +1(기록 PlayerExperienceGained Hour 257건)",
        "이벤트 단계의 효과는 플레이어 속성 바꾸기·카드 주기·등급 올리기만 반영, 나머지(인챈트·태그·변신 등)는 무시",
        "몬스터 승리 뒤 전리품은 그 몬스터 보드의 카드 1장을 같은 확률로(기록 20/20 보드 안, 고르는 확률은 모름). 보드가 비면 날짜 등급의 스킬 1개",
        "받침대(Pedestal) 만남: 올리기형은 아이템 하나의 등급 1 올리기, 인챈트형은 조건에 맞는 아이템 하나에 인챈트 붙이기(무작위형은 고른 뒤 가중치로 뽑음, 고르기 전에 보이는지는 미확인)",
        "일반 시간의 만남 3개는 그날 일반 묶음 하나에서 고르게 뽑음(실제 출현 확률은 모름)",
        "보관함 칸 10개",
        "계산 불가 전투가 나오면 승패를 정하지 않고 그 판을 「판단 불가」로 끝냄(성적에서 뺌)",
        "몬스터에게 지면 보상 없음(명성 손실 0은 game_modes 근거)",
        "카드에 없는 등급이 나오면 가장 가까운 등급",
        "상점 새로고침은 횟수 제한 없이 같은 값(기록 105건 중 91건 일치)",
        "상점 할인: Valpak 전부, 다른 상인은 19% 확률로 한 장만 표준가 75% 버림(기록에서 잰 비율, 같은 기록으로 일치율도 잼)",
        "판매가는 카드 정의의 등급별 판매가(없으면 표준표) + 카드 효과로 오른 값(기록과 69% 일치)",
        "판 밖 카드 효과 중 판매가 올리기·카드 주기·플레이어 속성·등급 올리기만 실행, 대상이 자신·왼쪽·오른쪽이 아닌 것은 못 푼 효과로 셈",
        "날짜·시간 시작에 받는 카드가 손·보관함 어디에도 들어가지 않으면 받지 못함(기록 근거 없음)",
        "배치 바꾸기(손↔보관함, 손 안 순서)는 언제든 공짜",
        "아이템 효과로 열리는 추가 칸·가격 할인·인챈트는 반영하지 않음",
    ];

    public static int[] UnlockedSockets(int level) => level switch
    {
        // 근거: GameSimEventSocketsUnlocked(L2 2·7, L3 1·8, L4 0·9), 시작 UnlockedSlots=120(3~6).
        1 => [3, 4, 5, 6],
        2 => [2, 3, 4, 5, 6, 7],
        3 => [1, 2, 3, 4, 5, 6, 7, 8],
        _ => [0, 1, 2, 3, 4, 5, 6, 7, 8, 9],
    };

    public const int StashSockets = 10;

    public RunState NewRun(string hero, Random rng)
    {
        var s = new RunState
        {
            Hero = hero, Day = 1, Hour = 0, Gold = StartGold, Income = StartIncome, Xp = StartXp, Level = 1,
            Prestige = StartPrestige, HealthMax = StartHealth,
        };
        foreach (var id in GameData.Strs(data.Mode, "ExclusionSet"))
            s.Excluded.Add(id.ToLowerInvariant());
        StartingKit(s, rng);
        OpenChoice(s, rng);
        return s;
    }

    /// <summary>
    /// 영웅이 판을 시작할 때 받는 것. 누가 주는지는 카드 자료(GameData.db)에 없어 기록으로 정했다.
    /// Jules: PlayerEffect 「Add random Stove or Cooler」(판 시작 때 화덕·냉장고 중 1개), 기록 1일차 PvP 보드 2/2판에 1개.
    /// TheDragons(Hero8): PlayerEffect 「Add random music note」(음표 1개), 기록 1일차 PvP 보드 2/2판에 1개.
    /// Karnok: 스킬 Karnok's Rage(Diamond), 기록 Karnok PvP 보드 10/10에 있음.
    /// </summary>
    public static readonly Dictionary<string, (string? Effect, string? Skill)> StartingKits = new()
    {
        ["Jules"] = ("15d06ad8-c064-40e4-be83-ffc3be8fc5d9", null),
        ["Hero8"] = ("1979db9f-4729-413d-b313-9018cf299578", null),
        ["Karnok"] = (null, "1ac7830c-8506-4e7f-a1b6-8ba302f6a8fe"),
    };

    /// <summary>RUNAI_NO_SOCKET_EFFECTS=1이면 칸 효과를 만들지 않는다(칸 효과만의 효과를 재는 비교용).</summary>
    public static readonly bool NoSocketEffects = Environment.GetEnvironmentVariable("RUNAI_NO_SOCKET_EFFECTS") == "1";

    private void StartingKit(RunState s, Random rng)
    {
        if (!StartingKits.TryGetValue(OpponentPool.GameHero(s.Hero), out var kit))
            return;
        if (kit.Skill != null)
        {
            s.Skills.Add(NewCard(s, kit.Skill, StartingTier(kit.Skill), "Skill", -1));
            s.SkillGains.Add($"D{s.Day} 시작 {s.Skills[^1].Name}");
        }
        if (kit.Effect != null && data.Card(kit.Effect).TryGetProperty("Abilities", out var abilities))
            foreach (var ab in abilities.EnumerateObject().Select(a => a.Value))
                if (GameData.Str(ab.GetProperty("Trigger"), "$type") == "TTriggerOnRunStarted")
                    RunAction(s, ab.GetProperty("Action"), rng);
    }

    private int StartingTier(string template) => Math.Max(0, Array.IndexOf(GameData.Tiers, GameData.Str(data.Card(template), "StartingTier")));

    /// <summary>
    /// 칸 효과 하나를 손에 붙인다. 등급은 카드의 시작 등급(기록: 화덕·냉장고 Diamond, 음표 Gold, 14/14 일치).
    /// 자리는 열린 칸 중 칸 효과가 없는 칸에서 무작위(추정: 기록 1일차는 열린 칸 3~6 안의 3·5·5·5번).
    /// 음표의 자리 조건(TRunConditionalMusicNoteHasValidSocket)은 풀지 않는다.
    /// </summary>
    private void AddSocketEffect(RunState s, string template, Random rng)
    {
        if (NoSocketEffects)
            return;
        var taken = s.SocketEffects.Select(e => e.Socket).ToHashSet();
        var open = UnlockedSockets(s.Level).Where(x => !taken.Contains(x)).ToList();
        if (open.Count == 0)
            return;
        s.SocketEffects.Add(NewCard(s, template, StartingTier(template), "Hand", open[rng.Next(open.Count)]));
    }

    // ---------------- 합법 행동 ----------------

    public List<GameAction> Legal(RunState s)
    {
        var list = new List<GameAction>();
        switch (s.Phase)
        {
            case Phase.Done:
                return list;
            case Phase.Choice:
                for (var i = 0; i < s.Offers.Count; i++)
                    list.Add(new GameAction("Encounter", i));
                break;
            case Phase.Shop:
            case Phase.Pick:
                for (var i = 0; i < s.Offers.Count; i++)
                    if (CanTake(s, s.Offers[i]))
                        list.Add(new GameAction(s.Phase == Phase.Shop ? "Buy" : "Pick", i));
                if (s.Phase == Phase.Shop && s.RerollQuery != null && s.RerollsLeft != 0 && s.Gold >= s.RerollCost)
                    list.Add(new GameAction("Reroll"));
                // 막힘 방지: 고를 수 있는 것이 없으면 나가기를 허용한다.
                if (s.CanExit || !list.Any(a => a.Kind is "Buy" or "Pick"))
                    list.Add(new GameAction("Exit"));
                break;
        }
        for (var i = 0; i < s.Items.Count; i++)
        {
            list.Add(new GameAction("Sell", i));
            if (s.Items[i].Section == "Hand" && FreeSpan(s, "Stash", s.Items[i].Size, s.Items[i]) >= 0)
                list.Add(new GameAction("Stash", i));
            if (s.Items[i].Section == "Stash" && FreeSpan(s, "Hand", s.Items[i].Size, s.Items[i]) >= 0)
                list.Add(new GameAction("Unstash", i));
        }
        return list;
    }

    public bool CanTake(RunState s, Offer o)
    {
        var price = o.Kind == "Step" ? o.Price : s.Free || s.Phase == Phase.Pick ? 0 : o.Price;
        if (s.Gold < price)
            return false;
        return o.Kind switch
        {
            "Item" => FuseTarget(s, o) != null || FreeSpan(s, "Hand", ItemSize(o.Template), null) >= 0
                      || FreeSpan(s, "Stash", ItemSize(o.Template), null) >= 0,
            _ => true,
        };
    }

    public int ItemSize(string template) => GameData.SizeOf(GameData.Str(data.Card(template), "Size"));
    public GameData Data => data;

    /// <summary>돈 내는 상점 만남: 선택 규칙에 새로고침이 있고 무료가 아닌 것(report/encounters.py와 같은 기준).</summary>
    public bool IsShop(string template)
    {
        if (!data.HasCard(template) || !data.Card(template).TryGetProperty("SelectionContext", out var sc) || sc.ValueKind != JsonValueKind.Object
            || !sc.TryGetProperty("Rules", out var r) || r.ValueKind != JsonValueKind.Object)
            return false;
        return r.TryGetProperty("RerollRules", out var rr) && rr.ValueKind == JsonValueKind.Object && !Bool(r, "SelectionIsFree");
    }

    /// <summary>같은 아이템·같은 등급을 사면 합쳐서 한 등급 오른다. 근거: GameSimEventCardFused 47건.</summary>
    public Card? FuseTarget(RunState s, Offer o) =>
        s.Items.FirstOrDefault(i => i.Template == o.Template && i.Tier == o.Tier && o.Tier < data.TierRange(o.Template).High);

    public static int FreeSpan(RunState s, string section, int size, Card? ignore)
    {
        var sockets = section == "Hand" ? UnlockedSockets(s.Level) : Enumerable.Range(0, StashSockets).ToArray();
        var used = new HashSet<int>();
        foreach (var c in s.Items.Where(i => i.Section == section && i != ignore))
            for (var k = 0; k < c.Size; k++)
                used.Add(c.Socket + k);
        foreach (var start in sockets)
            if (Enumerable.Range(start, size).All(x => sockets.Contains(x) && !used.Contains(x)))
                return start;
        // 보관함은 빈 칸 합이 모자라지 않으면 앞으로 당겨 정리하고 넣는다(2026-12-23): 기록 2020bf00#21에서 빈 칸이 2·3·8번뿐인데
        // 큰 아이템이 들어갔다(81c7a046#298, 2020bf00#207도 같음). 정리는 칸 순서를 지키고, 보관함 자리는 전투에 쓰이지 않는다.
        if (section == "Stash" && sockets.Length - used.Count >= size)
        {
            var next = 0;
            foreach (var c in s.Items.Where(i => i.Section == "Stash" && i != ignore).OrderBy(i => i.Socket).ToList())
            {
                c.Socket = next;
                next += c.Size;
            }
            return next + size <= sockets.Length ? next : -1;
        }
        return -1;
    }

    // ---------------- 적용 ----------------

    /// <summary>지금 Apply의 로그(실제 판에서만, 앞보기에서는 null). 합치기·등급 올림을 남긴다. 결정에는 쓰지 않는다.</summary>
    [ThreadStatic] private static List<string>? _log;

    public void Apply(RunState s, GameAction a, IFighter fighter, Random rng, List<string>? log = null)
    {
        _log = log;
        try { ApplyInner(s, a, fighter, rng, log); }
        finally { _log = null; }
    }

    private void ApplyInner(RunState s, GameAction a, IFighter fighter, Random rng, List<string>? log)
    {
        switch (a.Kind)
        {
            case "Encounter":
                SelectEncounter(s, s.Offers[a.Index], fighter, rng, log);
                break;
            case "Buy":
            case "Pick":
                Take(s, a.Index, rng);
                if (s.Phase == Phase.Pick || !s.Multiple || s.Offers.Count == 0)
                    EndSelection(s, rng);
                break;
            case "Reroll":
                s.Gold -= s.RerollCost;
                s.RerollCost += s.RerollIncrease;
                if (s.RerollsLeft > 0)
                    s.RerollsLeft--;
                s.Offers = Discount(s, BuildOffers(s, s.RerollQuery!, rng, !s.Free), rng);
                break;
            case "Exit":
                EndSelection(s, rng);
                break;
            case "Sell":
                var item = s.Items[a.Index];
                // 판매가는 표준표 + 카드 효과로 오른 값. 판매 발동(돼지저금통 등)은 팔기 직전 값으로 실행한다.
                var price = SellPrice(item);
                // 판 카드를 먼저 빼고 발동한다(2026-12-23): 그 칸에 판매 효과가 만든 아이템이 들어간다.
                // 기록 81c7a046#130 등 Raffle Ticket 판매에서 꽉 찬 보드에도 새 아이템이 생겼다. 발동 값은 빼기 전 카드 그대로다.
                s.Items.Remove(item);
                FireOwned(s, CardSold, rng, item);
                FireEncounterSold(s, item, rng);
                s.Gold += price;
                break;
            case "Stash":
                Move(s, s.Items[a.Index], "Stash");
                break;
            case "Arrange":
                if (a.Plan == null || !Placement.Apply(s, a.Plan))
                    throw new InvalidOperationException("배치 계획이 맞지 않음");
                break;
            case "Unstash":
                Move(s, s.Items[a.Index], "Hand");
                break;
            default:
                throw new InvalidOperationException("알 수 없는 행동 " + a.Kind);
        }
    }

    private static void Move(RunState s, Card c, string section)
    {
        var start = FreeSpan(s, section, c.Size, c);
        if (start < 0)
            throw new InvalidOperationException("빈 칸 없음");
        c.Section = section;
        c.Socket = start;
    }

    private void Take(RunState s, int index, Random rng)
    {
        var o = s.Offers[index];
        s.Offers.RemoveAt(index);
        if (o.Kind == "Step" || (s.Phase == Phase.Shop && !s.Free))
            s.Gold -= o.Price;
        switch (o.Kind)
        {
            case "Item":
            {
                var before = s.Items.Count;
                var bought = s.Phase == Phase.Shop && !s.Free;
                if (Gain(s, o.Template, o.Tier) && o.Enchant != null && s.Items.Count > before)
                    s.Items[^1].Enchant = o.Enchant;
                // 산 아이템은 사기 트리거(퀘스트 진행 등)를 일으킨다. 무료로 받은 것은 사기가 아니라고 본다(추정).
                if (bought && s.Items.Count > before)
                    FireOwned(s, CardPurchased, rng, s.Items[^1]);
                break;
            }
            case "Skill":
                s.Skills.Add(NewCard(s, o.Template, o.Tier, "Skill", -1));
                s.SkillGains.Add($"D{s.Day} {SkillSource(s)} {o.Name}");
                break;
            case "Step":
                RunStep(s, o.Template, rng);
                break;
            case "Enchant":
                if (s.Items.FirstOrDefault(i => i.Id == o.Name) is { } enchanted)
                {
                    var name = o.Enchant;
                    if (name != null && name.StartsWith(RandomPrefix))
                    {
                        var pdef = data.Card(name[RandomPrefix.Length..]);
                        name = WeightedPick(RandomEnchants(pdef.GetProperty("Behavior"), pdef.TryGetProperty("SelectionCriteria", out var pc) ? pc : default, enchanted), rng);
                    }
                    if (name == null)
                        break;
                    enchanted.Enchant = name;
                    // 인챈트가 더하는 태그도 판 밖 효과의 대상 조건에 쓰이므로 카드에 더한다(능력치는 Fighter.Build가 전투 때 더함).
                    if (data.Card(enchanted.Template).TryGetProperty("Enchantments", out var all) && all.TryGetProperty(name, out var en))
                    {
                        enchanted.Tags = [.. enchanted.Tags.Union(GameData.Strs(en, "Tags"))];
                        enchanted.HiddenTags = [.. enchanted.HiddenTags.Union(GameData.Strs(en, "HiddenTags"))];
                    }
                    _log?.Add($"    인챈트 {enchanted.Name} {name}");
                }
                break;
            case "Upgrade":
                var target = s.Items.FirstOrDefault(i => i.Id == o.Name);
                if (target != null)
                {
                    var from = target.Tier;
                    target.Tier = Math.Min(target.Tier + 1, data.TierRange(target.Template).High);
                    _log?.Add($"    등급 올림 {target.Name} {GameData.Tiers[from]}→{GameData.Tiers[target.Tier]}");
                }
                break;
        }
    }

    /// <summary>아이템을 얻는다: 합칠 수 있으면 합치고, 아니면 손 → 보관함 순서로 빈 칸에 둔다. 칸이 없으면 버린다(가정, false).</summary>
    /// <param name="fuse">같은 아이템과 합칠지. 효과로 생긴 아이템은 합치지 않는다(2026-12-23, 기록 81c7a046#500: Salvage Yard가 준 Chunk of Gold 두 개가 따로 들어감).</param>
    public bool Gain(RunState s, string template, int tier, bool fuse = true)
    {
        var target = fuse ? FuseTarget(s, new Offer("Item", template, "", tier, 0)) : null;
        if (target != null)
        {
            target.Tier++;
            _log?.Add($"    합치기 {target.Name} → {GameData.Tiers[Math.Min(target.Tier, GameData.Tiers.Length - 1)]}");
            return true;
        }
        var size = ItemSize(template);
        foreach (var section in new[] { "Hand", "Stash" })
        {
            var start = FreeSpan(s, section, size, null);
            if (start >= 0)
            {
                s.Items.Add(NewCard(s, template, tier, section, start));
                return true;
            }
        }
        return false;
    }

    private Card NewCard(RunState s, string template, int tier, string section, int socket)
    {
        var def = data.Card(template);
        return new Card
        {
            Id = $"v{s.NextId++}", Template = template, Name = GameData.Str(def, "InternalName"),
            Type = GameData.Str(def, "Type"), Tier = tier, Size = GameData.SizeOf(GameData.Str(def, "Size")),
            Section = section, Socket = socket, Tags = GameData.Strs(def, "Tags"), HiddenTags = GameData.Strs(def, "HiddenTags"),
            Heroes = GameData.Strs(def, "Heroes"),
        };
    }

    // ---------------- 하루 흐름 ----------------

    /// <summary>만남 묶음을 읽는 마지막 날. 그 뒤 날은 이 날 묶음을 쓴다.</summary>
    public const int LastDayRow = 10;

    /// <summary>만남 후보 분포 비교(encdist)용: 그 날·시간의 후보를 한 번 뽑는다.</summary>
    public List<Offer> SampleChoice(RunState s, Random rng)
    {
        var c = s.Clone();
        OpenChoice(c, rng);
        return c.Offers;
    }

    private void OpenChoice(RunState s, Random rng)
    {
        s.Phase = Phase.Choice;
        s.Encounter = null;
        s.EncounterCard = null;
        s.PickSource = null;
        // 고르기 화면 없이 끝난 만남의 남은 경험치(EndSelection을 거치지 않은 경우).
        s.Xp += s.PendingXp;
        s.PendingXp = 0;
        s.RerollQuery = null;
        if (s.Hour >= 5)
        {
            s.Offers = [new Offer("Encounter", "pvp", "PvP", 0, 0)];
            return;
        }
        // 11일 이후는 10일 묶음을 쓴다. 근거: 기록 11~13일 만남 고르기 17번의 후보가 모두 10일 묶음에 있고, 11일 묶음에는 일부가 없다.
        var rows = data.DayRows[Math.Clamp(s.Day, 1, Math.Min(LastDayRow, data.DayRows.Keys.Max()))];
        bool IsCombatRow(List<string> r) => r.Any(id => data.HasCard(id) && GameData.Str(data.Card(id), "Type") == "CombatEncounter");
        var hero = OpponentPool.GameHero(s.Hero);
        // 다른 영웅 전용 만남은 나오지 않는다. 근거: 기록 후보 548장 중 다른 영웅 전용 0장(공용 485, 내 영웅 63).
        bool Usable(string id) => data.HasCard(id) && !s.Excluded.Contains(id)
            && !GameData.Str(data.Card(id), "InternalName").Contains("PvP", StringComparison.Ordinal)
            && GameData.Str(data.Card(id), "Type") is "EventEncounter" or "CombatEncounter" or "PedestalEncounter"
            && (GameData.Strs(data.Card(id), "Heroes") is var hs && (hs.Count == 0 || hs.Contains("Common") || hs.Contains(hero)));
        List<string> pool;
        if (s.Hour == 2)
            pool = rows.Where(IsCombatRow).SelectMany(r => r).Where(Usable).Distinct().OrderBy(_ => rng.Next()).Take(3).ToList();
        else
        {
            // 0·1·3·4시: 첫 칸 상인(Merchant 태그), 둘째 칸 상인이 아닌 Always 만남, 셋째 칸 상인이 아닌 GuidOnly 만남(기본 선택지).
            // 근거(decisions-rewards, 시험 갈래 제외, 후보 2개 이상 136번): 첫 칸 Merchant 136/136, 둘째 칸 Always 125/136, 셋째 칸 GuidOnly 132/136.
            // 상점 2개(4번)·후보 4개(1번)·둘째 칸 GuidOnly(11번)의 조건은 찾지 못해 넣지 않았다(미확인).
            var row = rows.Where(r => !IsCombatRow(r)).OrderBy(_ => rng.Next()).First().Where(Usable).Distinct().ToList();
            bool Merchant(string id) => GameData.Strs(data.Card(id), "Tags").Contains("Merchant");
            bool Always(string id) => GameData.Str(data.Card(id), "SpawningEligibility") != "GuidOnly";
            string? Draw(Func<string, bool> ok, List<string> taken) =>
                row.Where(id => ok(id) && !taken.Contains(id)).OrderBy(_ => rng.Next()).FirstOrDefault();
            pool = [];
            foreach (var ok in new Func<string, bool>[] { Merchant, id => !Merchant(id) && Always(id), id => !Merchant(id) && !Always(id) })
                if ((Draw(ok, pool) ?? Draw(id => !Merchant(id), pool)) is { } pick)
                    pool.Add(pick);
        }
        // 막힘 방지: 그 시간 묶음에서 쓸 만남이 없으면 그날 전체 묶음에서 고른다.
        if (pool.Count == 0)
            pool = rows.SelectMany(r => r).Where(Usable).Distinct().OrderBy(_ => rng.Next()).Take(3).ToList();
        s.Offers = pool.Select(id => new Offer("Encounter", id, GameData.Str(data.Card(id), "InternalName"), 0, 0)).ToList();
    }

    private void SelectEncounter(RunState s, Offer o, IFighter fighter, Random rng, List<string>? log)
    {
        // 가진 카드의 만남 고르기 발동(상인 방문 등). PvP는 만남 카드가 없어 태그 조건이 맞지 않는다.
        FireOwned(s, EncounterSelected, rng, encounter: o.Template != "pvp" && data.HasCard(o.Template) ? data.Card(o.Template) : default);
        s.Hour++;
        // 경험치: PvP만 1을 받고, 그 밖의 만남은 카드의 ExperienceAwardUponSelection(이벤트·상인 1)이나 RewardCombatXp(몬스터 승리 3·4)만 받는다.
        // 근거: 기록에서 하루 경험치가 이벤트 4 + 몬스터 3 + PvP 1 = 8(XpPerLevel)로 매일 한 레벨씩 오른다(b59051c3 1~3일).
        // 예전에는 모든 만남에 1을 더 줘 하루 13으로 레벨이 기록보다 빨랐다(7일 시작 기록 Lv7.3, 가상 Lv11.1).
        if (o.Template == "pvp")
            s.Xp += 1;
        if (o.Template == "pvp")
        {
            var opponent = OpponentSpread > 0 ? opponents.Spread(s.Day, OpponentSpread, s.RunSeed) : opponents.ForDay(s.Day, rng);
            // 보드 비교(RUNAI_BOARDLOG=1): PvP 때 손·스킬을 남긴다. 결정에는 쓰지 않는다.
            if (log != null && Environment.GetEnvironmentVariable("RUNAI_BOARDLOG") == "1")
                log.Add($"D{s.Day} PvP 보드 Lv{s.Level} 체력{s.HealthMax}: "
                    + string.Join(";", s.Items.Where(i => i.Section == "Hand").Concat(s.SocketEffects).Select(i => $"{i.Template}:{i.Tier}:{i.Socket}"))
                    + " | " + string.Join(";", s.Skills.Select(k => $"{k.Template}:{k.Tier}")));
            if (log != null && Environment.GetEnvironmentVariable("RUNAI_BOARDLOG") == "1")
            {
                // 영구·그날 증가와 인챈트가 있는 손 카드 수(2026-12-23, 실제 보드와 날짜별 비교용).
                var hand = s.Items.Where(i => i.Section == "Hand").ToList();
                var sums = hand.SelectMany(i => i.AttrBonus.Concat(i.DayBonus)).GroupBy(x => x.Key).Select(g => $"{g.Key}{g.Sum(x => x.Value):+0;-0}");
                log.Add($"D{s.Day} PvP 증가 손 {hand.Count} 영구 {hand.Count(i => i.AttrBonus.Values.Any(v => v != 0))} 그날 {hand.Count(i => i.DayBonus.Values.Any(v => v != 0))} 인챈트 {hand.Count(i => i.Enchant != null)} 합 {string.Join(",", sums)}");
            }
            var fight = fighter.Fight(s, opponent, rng);
            if (fight.Won is not { } won)
            {
                log?.Add($"D{s.Day} PvP vs {opponent.Label}: 판단 불가({fight.Reason})");
                s.EndUndecided(fight.Reason);
                return;
            }
            log?.Add($"D{s.Day} PvP vs {opponent.Label}{(OpponentSpread > 0 ? $"(D{opponent.Day})" : "")}: {(won ? "승" : "패")}{(fight.Reason != null ? $" ({fight.Reason})" : "")}");
            QuestFightEnded(s, pve: false, won);
            if (won)
                s.Victories++;
            else
            {
                s.Defeats++;
                // 근거: 기록의 PvP 패배 명성 변화 -Day(20건).
                s.Prestige -= s.Day;
                if (s.Prestige <= 0)
                {
                    if (s.Fated)
                    {
                        s.Phase = Phase.Done;
                        return;
                    }
                    // 근거: game_modes.Fates(0 이하에서 운명 만남, 그 뒤 명성 1).
                    s.Fated = true;
                    s.Prestige = 1;
                }
            }
            if (s.Victories >= VictoriesToWin)
            {
                s.Phase = Phase.Done;
                return;
            }
            s.Day++;
            s.Hour = 0;
            foreach (var item in s.Items)
                item.DayBonus.Clear();
            s.HealthMax -= s.DayHealthMax;
            s.DayHealthMax = 0;
            s.Gold += s.Income;
            // 근거: 기록에서 날이 바뀌는 응답 50건 모두 「시간 변경」 없이 「날짜 변경」만 온다. 날짜 시작만 발동한다.
            FireOwned(s, DayStarted, rng);
            CheckLevel(s, rng);
            log?.Add($"D{s.Day} 하루 시작: 수입 {s.Income}, 골드 {s.Gold}, Lv{s.Level}, 손 칸 {UnlockedSockets(s.Level).Length}, 최대 체력 {s.HealthMax}");
            AfterSelection(s, rng);
            return;
        }
        FireOwned(s, HourStarted, rng);
        var def = data.Card(o.Template);
        switch (GameData.Str(def, "Type"))
        {
            case "CombatEncounter":
                var monster = Opponent.FromMonster(data, def);
                var mfight = monster == null ? new FightOutcome(null, "몬스터 자료 없음") : fighter.Fight(s, monster, rng);
                if (mfight.Won is not { } mwon)
                {
                    log?.Add($"D{s.Day} 몬스터 {o.Name}: 판단 불가({mfight.Reason})");
                    s.EndUndecided(mfight.Reason);
                    return;
                }
                log?.Add($"D{s.Day} 몬스터 {o.Name}: {(mwon ? "승" : "패")}{(mfight.Reason != null ? $" ({mfight.Reason})" : "")}");
                QuestFightEnded(s, pve: true, mwon);
                if (mwon)
                {
                    s.Gold += Int(def, "RewardCombatGold");
                    s.Xp += Int(def, "RewardCombatXp");
                    // 전리품: 그 몬스터 보드(아이템·스킬)의 카드 1장. 근거: 기록 전리품 화면 중 몬스터 자료를 찾은 20번 모두
                    // 그 몬스터 보드의 카드였고 18번은 등급도 같았다(아이템 22, 스킬 7, 기타 1 / 30). 어느 카드인지는 같은 확률(추정).
                    var board = monster?.Cards.Where(c => c.Type is "Item" or "Skill").ToList() ?? [];
                    if (board.Count > 0)
                    {
                        var c = board[rng.Next(board.Count)];
                        log?.Add($"    전리품 후보 {c.Name}[{c.Tier[0]}] {c.Type}");
                        s.Pending.Add(new PendingPick("전리품", [new Offer(c.Type, c.Template, c.Name, Math.Max(0, Array.IndexOf(GameData.Tiers, c.Tier)), 0)], true, true));
                    }
                    else
                    {
                        var loot = new Spawner(data).Run(SkillQuery, s, rng, 1);
                        if (loot.Count > 0)
                            s.Pending.Add(new PendingPick("전리품", loot.Select(p => ToOffer(s, p, true)).ToList(), true, true));
                    }
                }
                CheckLevel(s, rng);
                AfterSelection(s, rng);
                return;
            case "PedestalEncounter":
                s.Xp += Int(def, "ExperienceAwardUponSelection");
                if (Pedestal(s, def, rng) is { } pedestal)
                    s.Pending.Add(pedestal);
                CheckLevel(s, rng);
                AfterSelection(s, rng);
                return;
        }
        s.EventsChosen++;
        var unsolvedBefore = Spawner.ThreadUnsolved;
        try
        {
            SelectEvent(s, o, def, rng);
        }
        finally
        {
            if (Spawner.ThreadUnsolved > unsolvedBefore)
                s.EventsEstimated++;
        }
    }

    private void SelectEvent(RunState s, Offer o, JsonElement def, Random rng)
    {
        RunAbilities(s, def, "TTriggerOnCardSelected", rng);
        if (def.TryGetProperty("SelectionContext", out var sc) && sc.ValueKind == JsonValueKind.Object
            && sc.TryGetProperty("SpawnContext", out var spawn) && spawn.ValueKind == JsonValueKind.Object)
        {
            s.PendingXp += Int(def, "ExperienceAwardUponSelection");
            var rules = sc.TryGetProperty("Rules", out var r) && r.ValueKind == JsonValueKind.Object ? r : default;
            s.Encounter = o.Template;
            s.PickSource = null;
            s.Free = Bool(rules, "SelectionIsFree");
            s.Multiple = Bool(rules, "CanSelectMultiple");
            s.CanExit = rules.ValueKind != JsonValueKind.Object || Bool(rules, "CanExit");
            var query = new JsonQuery(o.Template, "SelectionContext.SpawnContext");
            var rerollable = rules.ValueKind == JsonValueKind.Object && rules.TryGetProperty("RerollRules", out var rr0) && rr0.ValueKind == JsonValueKind.Object;
            s.Offers = Discount(s, BuildOffers(s, query, rng, !s.Free && rerollable), rng);
            if (rules.ValueKind == JsonValueKind.Object && rules.TryGetProperty("RerollRules", out var rr) && rr.ValueKind == JsonValueKind.Object)
            {
                s.RerollQuery = query;
                s.RerollCost = Int(rr, "StartingCost");
                s.RerollIncrease = Int(rr, "CostIncrease");
                // 자료 TotalAllowedRerolls(0·1·50)를 그대로 쓰고, null만 제한 없음(-1). 근거: 사용자 기록 1회 상점 116곳 중 2번 이상 0곳, null인 1곳은 3번.
                s.RerollsLeft = rr.TryGetProperty("TotalAllowedRerolls", out var total) && total.ValueKind == JsonValueKind.Number ? (int)total.GetDouble() : -1;
            }
            var anyPaid = s.Offers.Any(x => x.Kind is "Item" or "Skill") && !s.Free;
            s.Phase = anyPaid || s.Multiple ? Phase.Shop : Phase.Pick;
            if (s.Offers.Count == 0)
                EndSelection(s, rng);
            CheckLevel(s, rng);
            return;
        }
        s.Xp += Int(def, "ExperienceAwardUponSelection");
        CheckLevel(s, rng);
        AfterSelection(s, rng);
    }

    private static readonly JsonElement SkillQuery = JsonDocument.Parse("""
        {"Groups":[{"Filters":[{"$type":"TSpawnFilterQuery","Constraints":{"$type":"ConstraintCardType","Types":["Skill"],"IsNot":false}}],"RandomWeight":1}]}
        """).RootElement;

    private List<Offer> BuildOffers(RunState s, JsonQuery q, Random rng, bool matchOwned = false)
    {
        var node = data.Card(q.CardId);
        foreach (var part in q.Path.Split('.'))
            node = node.GetProperty(part);
        // 가진 카드 등급 맞춤은 새로고침이 있는 돈 내는 상점에만 건다(기록 28장 모두 같은 등급).
        // 새로고침 없는 유료 화면은 6장 중 2장이 다른 등급(b59051c3 12일, 같은 카드가 Silver·Gold로 함께 나옴)이라 걸지 않는다.
        return new Spawner(data) { MatchOwnedTier = matchOwned }.Run(node, s, rng).Select(p => ToOffer(s, p, s.Free)).ToList();
    }

    /// <summary>
    /// 상점 할인. 근거(결정 기록 8판, 상점 215번): 할인 69장 모두 구매가 = 표준가 × 75% 버림.
    /// Valpak은 30장 모두 할인. 다른 상인은 205번 중 39번(19%)에서 세 장 중 한 장만 할인(기록에서 잰 비율, 어느 카드인지는 무작위로 둠).
    /// 보정에 쓴 판과 일치율을 잰 판이 같다(따로 뗀 검증 판 없음).
    /// </summary>
    private List<Offer> Discount(RunState s, List<Offer> offers, Random rng)
    {
        if (s.Free || s.Encounter == null || !offers.Any(o => o.Kind is "Item" or "Skill" && o.Price > 0))
            return offers;
        static Offer Cut(Offer o) => o with { Price = o.Price * 3 / 4 };
        if (GameData.Str(data.Card(s.Encounter), "InternalName") == "Valpak")
            return offers.Select(o => o.Kind is "Item" or "Skill" ? Cut(o) : o).ToList();
        if (rng.NextDouble() >= 0.19)
            return offers;
        var paid = offers.Select((o, i) => (o, i)).Where(x => x.o.Kind is "Item" or "Skill" && x.o.Price > 0).ToList();
        var pick = paid[rng.Next(paid.Count)].i;
        return offers.Select((o, i) => i == pick ? Cut(o) : o).ToList();
    }

    private Offer ToOffer(RunState s, Spawner.Pick p, bool free)
    {
        var def = data.Card(p.Template);
        var type = GameData.Str(def, "Type");
        var kind = type switch { "Item" => "Item", "Skill" => "Skill", "EncounterStep" => "Step", _ => "Step" };
        // 단계 카드는 화면 규칙과 상관없이 자기 Attributes.BuyPrice를 낸다(2026-12-23). 기록: Ask for the Good Stuff 등 3번 −5,
        // Hire a Teacher −20, Make a Wish 3 −4. Upgrade (Aldric)는 자료 10, 기록 −7이라 할인 규칙은 모름.
        var price = kind == "Step" ? StepPrice(def) : free ? 0 : kind switch
        {
            "Item" => data.CardPrice(p.Template, "Item", GameData.SizeOf(GameData.Str(def, "Size")), p.Tier, buy: true),
            "Skill" => data.CardPrice(p.Template, "Skill", 2, p.Tier, buy: true),
            _ => 0,
        };
        return new Offer(kind, p.Template, GameData.Str(def, "InternalName"), p.Tier, price);
    }

    private static int StepPrice(JsonElement def) =>
        def.TryGetProperty("Attributes", out var a) && a.ValueKind == JsonValueKind.Object
        && a.TryGetProperty("BuyPrice", out var b) && b.ValueKind == JsonValueKind.Number ? (int)b.GetDouble() : 0;

    private void RunStep(RunState s, string stepId, Random rng)
    {
        var def = data.Card(stepId);
        // 단계 경험치도 만남이 끝날 때 준다(2026-12-23): 기록에서 Feed It·Play it Some Music·Lost Crate (Return It)를 고른 응답에는 경험치가 0이었다.
        s.PendingXp += Int(def, "ExperienceAwardUponSelection");
        var pendingBefore = s.Pending.Count;
        RunAbilities(s, def, "TTriggerOnCardSelected", rng);
        // 단계가 연 아이템·스킬 화면은 무료다(2026-12-23): 기록에서 단계를 고른 뒤 열린 화면 19번이 모두 free였다
        // (만남 규칙이 유료인 A Strange Mushroom·Tiny Furry Creature 18번 포함). 전에는 만남 규칙을 따라 유료 상점으로 열었다.
        var added = s.Pending.Count - pendingBefore;
        for (var k = 0; k < s.Pending.Count && added > 0; k++)
            if (s.Pending[k].Label == "단계" && !s.Pending[k].Free)
            {
                s.Pending[k] = s.Pending[k] with { Free = true, Offers = s.Pending[k].Offers.Select(x => x with { Price = 0 }).ToList() };
                added--;
            }
        OpenNested(s, stepId, def, rng);
        CheckLevel(s, rng);
    }

    /// <summary>
    /// 받침대: 카드 자료의 Behavior와 SelectionCriteria를 따른다.
    /// 올리기(TPedestalBehaviorUpgrade)는 조건(예: B1&B2는 Bronze만)에 맞는 아이템 중 하나를 한 등급 올리는 고르기다.
    /// 인챈트 받침대는 인챈트를 아직 넣지 않아 아무것도 하지 않고 못 푼 효과로 센다(예전에는 등급 올림으로 바꿔 줬다).
    /// </summary>
    /// <summary>상태 대조용(2026-12-23): 기록의 받침대 화면(Pedestal 상태)을 가상 판의 받침대 고르기 화면으로 연다. 열 수 없으면 거짓.</summary>
    public bool OpenPedestal(RunState s, Random rng)
    {
        if (s.Encounter == null || !data.HasCard(s.Encounter) || Pedestal(s, data.Card(s.Encounter), rng) is not { } p)
            return false;
        s.Pending.Insert(0, p);
        AfterSelection(s, rng);
        return s.Offers.Count > 0;
    }

    private PendingPick? Pedestal(RunState s, JsonElement def, Random rng)
    {
        var behavior = def.TryGetProperty("Behavior", out var b) && b.ValueKind == JsonValueKind.Object ? GameData.Str(b, "$type") : "";
        var criteria = def.TryGetProperty("SelectionCriteria", out var c) ? c : default;
        if (behavior is "TPedestalBehaviorEnchant" or "TPedestalBehaviorEnchantRandom")
        {
            // 인챈트 받침대(2026-12-23): 조건에 맞는 아이템 하나에 인챈트를 붙이는 고르기.
            // EnchantRandom은 고른 뒤에 뽑는다: 고르기 전에 결과가 보이는지 기록에 없어(무작위 받침대 0번) 미리 알지 않게 둔다.
            // 고를 때 보이는 것은 「무작위 인챈트」뿐이라 앞보기는 복사본에서 따로 뽑은 결과로만 값을 잰다.
            var offers = new List<Offer>();
            var pedestalId = GameData.Str(def, "Id");
            foreach (var i in s.Items)
            {
                if (behavior == "TPedestalBehaviorEnchant")
                {
                    var enchant = GameData.Str(b, "Enchantment");
                    if (enchant.Length > 0 && Eligible(i, enchant) && PedestalCondition(criteria, i, enchant))
                        offers.Add(new Offer("Enchant", i.Template, i.Id, i.Tier, 0, enchant));
                }
                else if (RandomEnchants(b, criteria, i).Count > 0)
                    offers.Add(new Offer("Enchant", i.Template, i.Id, i.Tier, 0, RandomPrefix + pedestalId));
            }
            return offers.Count == 0 ? null : new PendingPick("받침대 인챈트", offers, true, true);
        }
        if (behavior != "TPedestalBehaviorUpgrade")
        {
            Spawner.Count("pedestal " + behavior);
            return null;
        }
        var targets = s.Items.Where(i => i.Tier < data.TierRange(i.Template).High && Spawner.CardCondition(criteria, i)).ToList();
        return targets.Count == 0 ? null : new PendingPick("받침대", targets.Select(i =>
            new Offer("Upgrade", i.Template, i.Id, i.Tier + 1, 0)).ToList(), true, true);
    }

    /// <summary>
    /// 생성 조건에 ConstraintEnchantmentEligible이 있으면 새 카드에 인챈트를 붙인다(2026-12-23).
    /// 근거: 기록에서 Raffle Ticket을 팔아 받은 아이템 6장이 모두 인챈트가 붙어 나옴(Turbo, Golden, Icy, Deadly, Mossy).
    /// InheritEnchantment면 원본 카드의 인챈트, 아니면 목록 중 그 카드에 붙일 수 있는 것을 같은 확률로 뽑는다(확률은 추정).
    /// </summary>
    public void EnchantSpawned(RunState s, JsonElement ctx, Card? source, Card gained, Random rng)
    {
        if (SpawnEnchant(ctx, source, gained.Template, rng) is { } e)
            gained.Enchant = e;
    }

    /// <summary>EnchantSpawned와 같은 규칙으로 템플릿에 붙일 인챈트를 고른다. 조건이 없거나 붙일 것이 없으면 null.</summary>
    public string? SpawnEnchant(JsonElement ctx, Card? source, string template, Random rng)
    {
        var names = new List<string>();
        var inherit = false;
        void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.Object)
            {
                var type = GameData.Str(e, "$type");
                if (type == "ConstraintEnchantmentEligible" && !(e.TryGetProperty("IsNot", out var n) && n.ValueKind == JsonValueKind.True))
                    names.AddRange(GameData.Strs(e, "Enchantments"));
                if (type == "TSpawnBehaviorInheritEnchantment" && e.TryGetProperty("Inherits", out var i) && i.ValueKind == JsonValueKind.True)
                    inherit = true;
                foreach (var p in e.EnumerateObject())
                    Walk(p.Value);
            }
            else if (e.ValueKind == JsonValueKind.Array)
                foreach (var x in e.EnumerateArray())
                    Walk(x);
        }
        Walk(ctx);
        bool Can(string e) => data.HasCard(template) && data.Card(template).TryGetProperty("Enchantments", out var all)
            && all.ValueKind == JsonValueKind.Object && all.TryGetProperty(e, out _);
        if (inherit && source?.Enchant is { } own && Can(own))
            return own;
        var fit = names.Distinct().Where(Can).ToList();
        return fit.Count > 0 ? fit[rng.Next(fit.Count)] : null;
    }

    /// <summary>카드 정의의 Enchantments에 그 인챈트가 있으면 붙일 수 있다.</summary>
    private bool Eligible(Card i, string enchant) =>
        data.HasCard(i.Template) && data.Card(i.Template).TryGetProperty("Enchantments", out var e) && e.ValueKind == JsonValueKind.Object
        && e.TryGetProperty(enchant, out _);

    /// <summary>받침대 조건: 인챈트 조건(HasEnchantment·EnchantmentEligible)은 여기서, 나머지는 Spawner.CardCondition으로 푼다.</summary>
    private bool PedestalCondition(JsonElement c, Card card, string enchant)
    {
        if (c.ValueKind != JsonValueKind.Object)
            return true;
        var isNot = c.TryGetProperty("IsNot", out var n) && n.ValueKind == JsonValueKind.True;
        switch (GameData.Str(c, "$type"))
        {
            case "TCardConditionalAnd":
                return c.GetProperty("Conditions").EnumerateArray().All(x => PedestalCondition(x, card, enchant));
            case "TCardConditionalOr":
                return c.GetProperty("Conditions").EnumerateArray().Any(x => PedestalCondition(x, card, enchant));
            case "TCardConditionalHasEnchantment":
                var name = GameData.Str(c, "Enchantment");
                return (name == "" ? card.Enchant != null : card.Enchant == name) != isNot;
            case "TCardConditionalEnchantmentEligible":
                return Eligible(card, GameData.Str(c, "Enchantment") is { Length: > 0 } e ? e : enchant) != isNot;
            default:
                return Spawner.CardCondition(c, card);
        }
    }

    private const string RandomPrefix = "무작위:";

    private List<(string Name, double Weight)> RandomEnchants(JsonElement behavior, JsonElement criteria, Card i) =>
        behavior.GetProperty("Enchantments").EnumerateArray()
            .Select(x => (Name: GameData.Str(x, "Enchantment"), Weight: x.GetProperty("Weight").GetDouble()))
            .Where(x => Eligible(i, x.Name) && PedestalCondition(criteria, i, x.Name)).ToList();

    private static string? WeightedPick(List<(string Name, double Weight)> choices, Random rng)
    {
        var total = choices.Sum(x => x.Weight);
        if (choices.Count == 0 || total <= 0)
            return null;
        var roll = rng.NextDouble() * total;
        foreach (var (name, w) in choices)
            if ((roll -= w) <= 0)
                return name;
        return choices[^1].Name;
    }

    /// <summary>
    /// 고르기 안에서 고른 것이 만남이면(레벨업의 Argenta·Chef Brolin·Silver Loot 등) 그 만남의 선택지를 바로 다음 고르기로 연다.
    /// 근거: 기록 레벨업에서 Chef Brolin을 고르면 「[EncounterStep] Add Stove」와 아이템 고르기가 이어진다(b59051c3·e26c46a0 2일 4시).
    /// 받침대(Pedestal)형은 만남 고르기와 같이 아이템 하나의 등급을 올리는 고르기로 줄인다(추정, 받침대 만남과 같은 가정).
    /// 여러 장 고르기(CanSelectMultiple)는 한 장으로 줄인다(추정).
    /// </summary>
    private void OpenNested(RunState s, string id, JsonElement def, Random rng)
    {
        var type = GameData.Str(def, "Type");
        if (type == "PedestalEncounter")
        {
            if (Pedestal(s, def, rng) is { } pedestal)
                s.Pending.Insert(0, pedestal);
            return;
        }
        if (type != "EventEncounter" || !def.TryGetProperty("SelectionContext", out var sc) || sc.ValueKind != JsonValueKind.Object
            || !sc.TryGetProperty("SpawnContext", out var spawn) || spawn.ValueKind != JsonValueKind.Object)
            return;
        var rules = sc.TryGetProperty("Rules", out var r) && r.ValueKind == JsonValueKind.Object ? r : default;
        var free = rules.ValueKind != JsonValueKind.Object || Bool(rules, "SelectionIsFree");
        var offers = new Spawner(data).Run(spawn, s, rng).Select(p => ToOffer(s, p, free)).ToList();
        if (offers.Count > 0)
            s.Pending.Insert(0, new PendingPick(GameData.Str(def, "InternalName"), offers, free, rules.ValueKind != JsonValueKind.Object || Bool(rules, "CanExit")));
    }

    /// <summary>만남·단계 카드의 선택 효과 중 판 상태에 닿는 것만 실행한다.</summary>
    private void RunAbilities(RunState s, JsonElement def, string trigger, Random rng)
    {
        if (!def.TryGetProperty("Abilities", out var abilities) || abilities.ValueKind != JsonValueKind.Object)
            return;
        foreach (var ab in abilities.EnumerateObject().Select(x => x.Value))
        {
            if (GameData.Str(ab.GetProperty("Trigger"), "$type") != trigger || !Spawner.Prerequisites(ab, s))
                continue;
            RunAction(s, ab.GetProperty("Action"), rng);
        }
    }

    private void RunAction(RunState s, JsonElement action, Random rng)
    {
        switch (GameData.Str(action, "$type"))
        {
            case "TActionAnd":
                if (action.TryGetProperty("Actions", out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var x in list.EnumerateArray())
                        RunAction(s, x, rng);
                break;
            case "TActionPlayerModifyAttribute":
                var amount = GameData.Str(action.GetProperty("Value"), "$type") == "TReferenceValuePlayerAttributeUnscaled"
                    ? PlayerNumber(s, action.GetProperty("Value"), x => GameData.Str(x, "$type") == "TFixedValue" ? x.GetProperty("Value").GetDouble() : null) is { } pv
                        ? (int)Math.Round(pv, MidpointRounding.AwayFromZero)
                        : Unknown(s, "플레이어 값 참조")
                    : Value(action.GetProperty("Value"), rng);
                if (GameData.Str(action, "Operation") == "Subtract")
                    amount = -amount;
                else if (GameData.Str(action, "Operation") is not ("Add" or ""))
                {
                    Spawner.Count("player op " + GameData.Str(action, "Operation"));
                    break;
                }
                switch (GameData.Str(action, "AttributeType"))
                {
                    case "Gold": s.Gold = Math.Max(0, s.Gold + amount); break;
                    case "Income": s.Income += amount; break;
                    case "Experience": s.Xp += amount; break;
                    case "Prestige": s.Prestige = Math.Min(StartPrestige, s.Prestige + amount); break;
                    case "HealthMax":
                        s.HealthMax += amount;
                        if (IsUntilEndOfDay(action))
                            s.DayHealthMax += amount;
                        break;
                    default: Spawner.Count("player attr " + GameData.Str(action, "AttributeType")); break;
                }
                break;
            case "TActionGameDealCards":
                var deal = action.GetProperty("SpawnContext");
                var picks = new Spawner(data).Run(deal, s, rng);
                if (picks.Count > 0)
                    // 인챈트 조건이 있는 나눠 주기(Pip - Enchanted Item Reward 등)는 후보에 인챈트를 정해 보여 준다(실제 화면에서도 보임).
                    s.Pending.Insert(0, new PendingPick("단계", picks.Select(p => ToOffer(s, p, s.Free) is var o && o.Kind == "Item"
                        ? o with { Enchant = SpawnEnchant(deal, null, p.Template, rng) } : o).ToList(), s.Free, true));
                break;
            case "TActionGameSpawnCards":
                foreach (var p in new Spawner(data).Run(action.GetProperty("SpawnContext"), s, rng))
                {
                    var type = GameData.Str(data.Card(p.Template), "Type");
                    if (type == "Item")
                    {
                        var before = s.Items.Count;
                        if (Gain(s, p.Template, p.Tier, fuse: false) && s.Items.Count > before)
                            EnchantSpawned(s, action.GetProperty("SpawnContext"), null, s.Items[^1], rng);
                    }
                    else if (type == "Skill")
                    {
                        s.Skills.Add(NewCard(s, p.Template, p.Tier, "Skill", -1));
                        s.SkillGains.Add($"D{s.Day} 만남효과 {s.Skills[^1].Name}");
                    }
                    else if (type == "SocketEffect")
                        AddSocketEffect(s, p.Template, rng);
                }
                break;
            case "TActionCardModifyAttribute":
                // 만남 단계를 고를 때 내 아이템 능력치를 바꾸는 효과(Guardian's Gravy Plate, Fortifying Salve+++ 등, 2026-12-23).
                // 카드 효과와 같은 대상·값 풀이를 쓴다. 단계 카드는 내 보드에 없으므로 자기 자신 대상은 빈 카드로 둔다.
                RunCardAction(s, new Card { Id = "", Template = "", Type = "EncounterStep", Section = "" }, action, rng);
                break;
            case "TActionCardUpgrade":
                // 추정: 대상 조건은 무시하고 올릴 수 있는 가장 왼쪽 아이템 하나를 올린다.
                var target = s.Hand.OrderBy(i => i.Socket).FirstOrDefault(i => i.Tier < data.TierRange(i.Template).High);
                if (target != null)
                    target.Tier++;
                break;
            default:
                Spawner.Count("action " + GameData.Str(action, "$type"));
                break;
        }
    }

    private static int Value(JsonElement v, Random rng)
    {
        switch (GameData.Str(v, "$type"))
        {
            case "TFixedValue":
                return (int)v.GetProperty("Value").GetDouble();
            case "TRangeValue":
                var lo = (int)v.GetProperty("MinValue").GetDouble();
                var hi = (int)v.GetProperty("MaxValue").GetDouble();
                return rng.Next(lo, hi + 1);
            default:
                Spawner.Count("value " + GameData.Str(v, "$type"));
                return 0;
        }
    }

    private void EndSelection(RunState s, Random rng)
    {
        s.Offers = [];
        s.RerollQuery = null;
        // 보류 고르기(단계가 연 스킬 화면 등)가 남아 있으면 그것까지 끝난 뒤 준다(2026-12-23):
        // 기록 Feed It → 스킬 고르기에서 단계 응답 경험치 0, 스킬을 고른 응답에서 올랐다.
        if (s.PendingXp != 0 && s.Pending.Count == 0)
        {
            // 만남이 끝날 때 경험치를 주고, 레벨업 고르기는 그 뒤에 연다(기록 Encounter → LevelUp 순서).
            s.Xp += s.PendingXp;
            s.PendingXp = 0;
            CheckLevel(s, rng);
        }
        AfterSelection(s, rng);
    }

    /// <summary>보류된 보상 고르기가 있으면 열고, 없으면 다음 만남 고르기로 간다.</summary>
    private void AfterSelection(RunState s, Random rng)
    {
        if (s.Phase == Phase.Done)
            return;
        // 고르기 화면이 끝날 때마다 레벨을 확인한다(2026-12-23): 기록에서 전리품을 고르는 응답에 레벨이 오른 것이 9번(경험치는 그대로),
        // 가상 판은 그때 확인하지 않아 레벨·최대 체력이 늦었다. 레벨업 고르기는 남은 보상 뒤에 열린다(CheckLevel이 뒤에 붙임).
        CheckLevel(s, rng);
        while (s.Pending.Count > 0)
        {
            var p = s.Pending[0];
            s.Pending.RemoveAt(0);
            if (p.Offers.Count == 0)
                continue;
            s.Phase = p.Free ? Phase.Pick : Phase.Shop;
            s.PickSource = p.Label;
            s.Free = p.Free;
            s.Multiple = false;
            s.CanExit = p.CanExit;
            s.Offers = [.. p.Offers];
            s.RerollQuery = null;
            return;
        }
        OpenChoice(s, rng);
    }

    private static int Unknown(RunState s, string why)
    {
        Spawner.Count(why);
        return 0;
    }

    internal static bool IsUntilEndOfDay(JsonElement action) =>
        action.TryGetProperty("Duration", out var d) && d.ValueKind == JsonValueKind.Object && GameData.Str(d, "DurationType") == "UntilEndOfDay";

    /// <summary>
    /// 플레이어 능력치 참조 값(TReferenceValuePlayerAttributeUnscaled, 대상 Player): 지금 값에 Modifier를 적용한다.
    /// 예) Relax 최대 체력 × 0.1, Snack Time 레벨 × 20, Wishful Drinking 최대 체력 × (Custom_0 × 0.01). ShouldRound면 반올림.
    /// 모르는 능력치·대상이면 null(못 푼 효과).
    /// </summary>
    internal static double? PlayerNumber(RunState s, JsonElement v, Func<JsonElement, double?> resolve)
    {
        if (!v.TryGetProperty("Target", out var t) || GameData.Str(t, "$type") != "TTargetPlayerAbsolute" || GameData.Str(t, "TargetMode") != "Player")
            return null;
        double? b = GameData.Str(v, "AttributeType") switch
        {
            "HealthMax" => s.HealthMax,
            "Level" => s.Level,
            "Gold" => s.Gold,
            "Income" => s.Income,
            "Prestige" => s.Prestige,
            _ => null,
        };
        return b is { } x ? Modify(x, v, resolve) : null;
    }

    /// <summary>값의 Modifier(Multiply·Add)를 적용한다. Modifier 값은 resolve로 푼다. ShouldRound면 반올림(0.5는 올림).</summary>
    internal static double? Modify(double x, JsonElement v, Func<JsonElement, double?> resolve)
    {
        if (!v.TryGetProperty("Modifier", out var m) || m.ValueKind != JsonValueKind.Object)
            return x;
        if (!m.TryGetProperty("Value", out var mv) || resolve(mv) is not { } by)
            return null;
        double? r = GameData.Str(m, "ModifyMode") switch
        {
            "Multiply" => x * by,
            "Add" => x + by,
            _ => null,
        };
        return r is { } y && m.TryGetProperty("ShouldRound", out var sr) && sr.ValueKind == JsonValueKind.True ? Math.Round(y, MidpointRounding.AwayFromZero) : r;
    }

    private static int LevelHealth(int level) =>
        HealthByLevel[Math.Clamp(level, 0, HealthByLevel.Length - 1)]
        + (level >= HealthByLevel.Length ? (level - HealthByLevel.Length + 1) * 1000 : 0);

    public void CheckLevel(RunState s, Random rng)
    {
        while (s.Xp >= XpPerLevel)
        {
            s.Xp -= XpPerLevel;
            s.Level++;
            // 레벨 표 값의 차이만큼 더한다(2026-12-23): 판 밖 효과로 오른 최대 체력이 레벨업 뒤에도 남는다.
            // 기록 2020bf00#55 2160→2660(+500, 표 2100→2600), 전에는 표 값 2600으로 맞춰 오른 60이 사라졌다.
            s.HealthMax += Math.Max(0, LevelHealth(s.Level) - LevelHealth(s.Level - 1));
            // level_ups 표의 N번은 N레벨에서 N+1레벨로 오를 때의 보상이다.
            // 근거: 기록 레벨업 화면에서 표 2번(Chef Brolin)은 Lv3, 3번(B1&B2·Silver item)은 Lv4, 4번(Argenta)은 Lv5에 나온다.
            if (data.LevelUps.TryGetValue(s.Level - 1, out var lu) && lu.TryGetProperty("Rewards", out var rewards))
            {
                var picks = new Spawner(data) { HeroCardsOnly = true, SequentialTotal = true }.Run(rewards, s, rng);
                if (picks.Count > 0)
                    s.Pending.Add(new PendingPick($"레벨 {s.Level}", picks.Select(p => ToOffer(s, p, true)).ToList(), true, true));
            }
        }
    }

    /// <summary>스킬 출처 이름: 보류 보상이면 그 이름(레벨 N은 「레벨업」), 아니면 만남 종류(상인·이벤트).</summary>
    private string SkillSource(RunState s)
    {
        if (s.PickSource is { } label)
            return label.StartsWith("레벨") ? "레벨업" : label;
        var type = s.Encounter != null && data.HasCard(s.Encounter) ? GameData.Str(data.Card(s.Encounter), "Type") : "";
        return "만남:" + type;
    }

    private static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : 0;

    private static bool Bool(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
}
