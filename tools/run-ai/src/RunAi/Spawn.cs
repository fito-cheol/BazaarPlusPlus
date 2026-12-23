using System.Text.Json;

namespace RunAi;

/// <summary>카드 정의의 TSpawnContextQuery(상점·보상·이벤트 단계 구성)를 단순하게 해석한다.</summary>
/// <remarks>
/// 근거: GameData.db 카드 정의의 Groups·Filters·Constraints·Behaviors.
/// 추정: 가중치 0 묶음은 Limit만큼(없으면 전부) 고정으로 넣고, 가중치 있는 묶음은 남은 칸을 가중 무작위로 채운다.
/// 해석하지 못한 조건은 Unknown에 센다.
/// </remarks>
public sealed class Spawner(GameData data)
{
    public static readonly Dictionary<string, int> Unknown = [];

    public sealed record Pick(string Template, int Tier);

    public List<Pick> Run(JsonElement query, RunState run, Random rng, int? limitOverride = null)
    {
        var picks = new List<Pick>();
        if (query.ValueKind != JsonValueKind.Object || !query.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return picks;
        var queryBehaviors = Behaviors(query);
        var limit = limitOverride ?? Fixed(query, "Limit");
        var weighted = new List<(JsonElement Group, double Weight)>();
        // 레벨업 표(SequentialTotal): 묶음을 순서대로 보고 모두 합쳐 Limit개에서 멈춘다(기록 레벨업 화면 57개 중 55개가 이 순서 안).
        var sequentialTotal = SequentialTotal && GameData.Str(query, "SelectionMethod") == "Sequential" && limit != null;
        // 묶음이 하나(가중치 0, 자기 Limit 없음)인 Sequential 질의는 질의 Limit만큼 그 묶음에서 뽑는다.
        // 근거(2026-12-23 상태 대조): Argenta·Malafang·Vermir·Regenald (Level Up), Nonna, Nufu 같은 이 모양 만남 10번 모두 질의 Limit(3)만큼 나옴. 고치기 전 가상 판은 1장.
        var singleGroup = !sequentialTotal && limit != null && GameData.Str(query, "SelectionMethod") == "Sequential"
            && groups.GetArrayLength() == 1 && !(groups[0].TryGetProperty("RandomWeight", out var w0) && w0.ValueKind == JsonValueKind.Number && w0.GetDouble() > 0);
        foreach (var g in groups.EnumerateArray())
        {
            if (!Prerequisites(g, run))
                continue;
            var weight = g.TryGetProperty("RandomWeight", out var w) && w.ValueKind == JsonValueKind.Number ? w.GetDouble() : 0;
            if (weight > 0)
            {
                weighted.Add((g, weight));
                continue;
            }
            var candidates = Candidates(g, run, queryBehaviors);
            // 만남 단계 카드는 늘 영웅을 본다(2026-12-23): A Strange Mushroom의 Brew a Potion(Mak)·Share It With a Friend(Vanessa·Dooley·Karnok)는
            // 다른 영웅 기록 화면에 없었다(기록 3개, 가상 5개). 설명에도 「(if you are Mak)」처럼 적혀 있다.
            if (HeroCardsOnly)
                candidates = candidates.Where(c => HeroCard(c, run)).ToList();
            else
                candidates = candidates.Where(c => GameData.Str(data.Card(c), "Type") != "EncounterStep" || HeroCard(c, run)).ToList();
            if (sequentialTotal && candidates.Count == 0)
                continue;
            // Id 목록 하나뿐인 Sequential 질의가 중복을 허용하면 질의 Limit만큼 되풀이해 뽑는다(2026-12-23):
            // Look for Spare Change는 Id 1개·Limit 4·중복 허용이고 기록은 Spare Change 4장, 고치기 전 가상 판은 1장.
            if (singleGroup && IsIdList(g) && Fixed(g, "Limit") == null && candidates.Count > 0
                && (HasBehavior(g, "TSpawnBehaviorAllowDuplicates") || queryBehaviors.Contains("TSpawnBehaviorAllowDuplicates")))
            {
                for (var k = 0; k < limit!.Value; k++)
                {
                    var c = candidates[k % candidates.Count];
                    picks.Add(Owned(new Pick(c, RollTier(c, g, run, rng, queryBehaviors)), g, run));
                }
                continue;
            }
            var groupLimit = Fixed(g, "Limit") ?? (IsIdList(g) ? candidates.Count : singleGroup ? limit!.Value : 1);
            foreach (var c in Shuffle(candidates, rng, IsSequential(g)).Take(groupLimit))
                picks.Add(Owned(new Pick(c, RollTier(c, g, run, rng, queryBehaviors)), g, run));
            if (sequentialTotal && picks.Count >= limit)
                break;
        }
        var remaining = (limit ?? (picks.Count == 0 ? 3 : picks.Count)) - picks.Count;
        for (var i = 0; i < remaining && weighted.Count > 0; i++)
        {
            var total = weighted.Sum(x => x.Weight);
            var roll = rng.NextDouble() * total;
            var chosen = weighted[^1].Group;
            foreach (var (g, wgt) in weighted)
            {
                if ((roll -= wgt) <= 0)
                {
                    chosen = g;
                    break;
                }
            }
            var allowDup = HasBehavior(chosen, "TSpawnBehaviorAllowDuplicates") || queryBehaviors.Contains("TSpawnBehaviorAllowDuplicates");
            var candidates = Candidates(chosen, run, queryBehaviors)
                .Where(c => allowDup || picks.All(p => p.Template != c)).ToList();
            if (candidates.Count == 0)
            {
                weighted.RemoveAll(x => x.Group.Equals(chosen));
                i--;
                continue;
            }
            if (TierFirst(candidates, chosen, run, rng, queryBehaviors) is { } tf)
            {
                picks.Add(Owned(tf, chosen, run));
                continue;
            }
            var c = candidates[rng.Next(candidates.Count)];
            picks.Add(Owned(new Pick(c, RollTier(c, chosen, run, rng, queryBehaviors)), chosen, run));
        }
        if (limit is { } max && picks.Count > max)
            picks = picks.Take(max).ToList();
        return picks;
    }

    /// <summary>
    /// 등급 먼저 뽑기. 근거(관리 세션 집계, 기록 8판·상점 215번·카드 645장): 골드로 나온 206장 중 골드 시작 카드가 111장으로
    /// 카드를 똑같은 확률로 고를 때 예상(40장)보다 많다. 날짜 등급표로 등급을 먼저 굴리고, 그 등급에 나올 수 있는 카드 중
    /// 시작 등급이 그 등급과 같은 카드에 가중치 2를 준다(게임의 실제 규칙은 미확인, 기록에 더 잘 맞는 추정).
    /// 등급 고정 묶음·등급표 무시 묶음·아이템/스킬이 아닌 후보는 예전 방식. RUNAI_SHOP_OLD=1이면 예전 방식(개발용 비교).
    /// </summary>
    private Pick? TierFirst(List<string> candidates, JsonElement group, RunState run, Random rng, HashSet<string> queryBehaviors)
    {
        if (Environment.GetEnvironmentVariable("RUNAI_SHOP_OLD") == "1" || HasBehavior(group, "TSpawnBehaviorTier")
            || HasBehavior(group, "TSpawnBehaviorIgnoreTierTable") || queryBehaviors.Contains("TSpawnBehaviorIgnoreTierTable")
            || candidates.Any(c => GameData.Str(data.Card(c), "Type") is not ("Item" or "Skill")))
            return null;
        var odds = data.TierOdds(run.Day);
        var roll = rng.NextDouble() * odds.Sum();
        var tier = 0;
        for (; tier < odds.Length - 1; tier++)
            if ((roll -= odds[tier]) <= 0)
                break;
        var fit = candidates.Where(c => data.TierRange(c) is var r && r.Low <= tier && tier <= r.High).ToList();
        if (fit.Count == 0)
            return null;
        var same = double.TryParse(Environment.GetEnvironmentVariable("RUNAI_TIER_W"), out var w) ? w : 2.0;
        var weights = fit.Select(c => data.TierRange(c).Low == tier ? same : 1.0).ToList();
        var x = rng.NextDouble() * weights.Sum();
        for (var i = 0; i < fit.Count; i++)
            if ((x -= weights[i]) <= 0)
                return new Pick(fit[i], tier);
        return new Pick(fit[^1], tier);
    }

    /// <summary>가진 카드 등급 맞춤: 고친 횟수, 기록이 부족해 지금 방식으로 둔 횟수(여러 등급으로 가짐 / Diamond 이상).</summary>
    public static int OwnedTierSet, OwnedTierMulti, OwnedTierHigh;

    /// <summary>
    /// 이미 가진 아이템이 상점에 뽑히면 가진 등급으로 낸다. 근거(관리 세션 집계, 시험 갈래 3판 제외): 앞 시간부터 가진 카드가
    /// 다시 나온 25장이 모두 가진 등급이었다(날짜 등급표로 따로 뽑으면 약 64%). 같은 카드를 여러 등급으로 가졌거나
    /// 가진 등급이 Diamond 이상이면 기록이 없어 미확인으로 두고 뽑은 등급 그대로 낸다. 등급 고정 묶음은 건드리지 않는다.
    /// 새로고침 없는 유료 화면은 기록 6장 중 2장이 다른 등급(b59051c3 12일)이라 걸지 않는다. 무료 보상은 기록이 0장이라 미확인(걸지 않음).
    /// RUNAI_OWNED_TIER=0이면 끈다(개발용 비교).
    /// </summary>
    /// <summary>가진 카드 등급 맞춤을 쓸지. 새로고침이 있는 돈 내는 상점 화면에서만 켠다(Rules.BuildOffers).</summary>
    public bool MatchOwnedTier { get; init; }

    /// <summary>
    /// 레벨업 보상용: 카드의 영웅 칸이 그 영웅이나 Common인 카드만 후보로 둔다.
    /// 근거: 기록 레벨업 후보 167장이 모두 그렇다. Jules에게 Dooley 카드 Core Initialization이 나오지 않는 이유(Jules Lv3 화면 3/3).
    /// </summary>
    public bool HeroCardsOnly { get; init; }

    /// <summary>레벨업 보상용: SelectionMethod가 Sequential인 질의는 묶음 순서대로 합쳐 Limit개까지만 뽑는다.</summary>
    public bool SequentialTotal { get; init; }

    private bool HeroCard(string template, RunState run)
    {
        var heroes = GameData.Strs(data.Card(template), "Heroes");
        return heroes.Contains("Common") || heroes.Contains(OpponentPool.GameHero(run.Hero));
    }

    private Pick Owned(Pick p, JsonElement group, RunState run)
    {
        if (!MatchOwnedTier || Environment.GetEnvironmentVariable("RUNAI_OWNED_TIER") == "0" || HasBehavior(group, "TSpawnBehaviorTier")
            || GameData.Str(data.Card(p.Template), "Type") != "Item")
            return p;
        var tiers = run.Items.Where(i => i.Template == p.Template).Select(i => i.Tier).Distinct().ToList();
        if (tiers.Count == 0)
            return p;
        if (tiers.Count > 1)
        {
            Interlocked.Increment(ref OwnedTierMulti);
            return p;
        }
        if (tiers[0] >= 3)
        {
            Interlocked.Increment(ref OwnedTierHigh);
            return p;
        }
        Interlocked.Increment(ref OwnedTierSet);
        return p with { Tier = tiers[0] };
    }

    private static bool IsIdList(JsonElement g) =>
        g.TryGetProperty("Filters", out var f) && f.ValueKind == JsonValueKind.Array
        && f.EnumerateArray().All(x => GameData.Str(x, "$type") == "TSpawnFilterIdList");

    private static bool IsSequential(JsonElement g) => GameData.Str(g, "SelectionMethod") == "Sequential";

    private static IEnumerable<string> Shuffle(List<string> list, Random rng, bool keepOrder) =>
        keepOrder ? list : list.OrderBy(_ => rng.Next()).ToList();

    private static int? Fixed(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Object)
            return null;
        if (v.TryGetProperty("Value", out var x) && x.ValueKind == JsonValueKind.Number)
            return (int)x.GetDouble();
        if (v.TryGetProperty("MaxValue", out var hi) && hi.ValueKind == JsonValueKind.Number)
            return (int)hi.GetDouble();
        return null;
    }

    private static HashSet<string> Behaviors(JsonElement e) =>
        e.TryGetProperty("Behaviors", out var b) && b.ValueKind == JsonValueKind.Array
            ? b.EnumerateArray().Select(x => GameData.Str(x, "$type")).ToHashSet()
            : [];

    private static bool HasBehavior(JsonElement g, string type) => Behaviors(g).Contains(type);

    private int RollTier(string template, JsonElement group, RunState run, Random rng, HashSet<string> queryBehaviors)
    {
        var (low, high) = data.TierRange(template);
        if (group.TryGetProperty("Behaviors", out var b) && b.ValueKind == JsonValueKind.Array)
            foreach (var x in b.EnumerateArray())
                if (GameData.Str(x, "$type") == "TSpawnBehaviorTier")
                {
                    var t = GameData.Strs(x, "Tiers").Select(n => Array.IndexOf(GameData.Tiers, n)).Where(i => i >= 0).ToList();
                    if (t.Count > 0)
                        return Math.Clamp(t[rng.Next(t.Count)], low, high);
                }
        var type = GameData.Str(data.Card(template), "Type");
        if (type is not ("Item" or "Skill") || HasBehavior(group, "TSpawnBehaviorIgnoreTierTable") || queryBehaviors.Contains("TSpawnBehaviorIgnoreTierTable"))
            return low;
        var odds = data.TierOdds(run.Day);
        var roll = rng.NextDouble() * odds.Sum();
        var tier = 0;
        for (; tier < odds.Length - 1; tier++)
            if ((roll -= odds[tier]) <= 0)
                break;
        // 추정: 카드에 없는 등급이 나오면 가장 가까운 있는 등급으로 맞춘다.
        return Math.Clamp(tier, low, high);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, List<string>> CandidateCache = new();

    /// <summary>후보 목록은 묶음 정의·영웅·제외 목록에만 달려 있어 캐시한다.</summary>
    private List<string> Candidates(JsonElement group, RunState run, HashSet<string> queryBehaviors)
    {
        var key = $"{run.Hero}|{run.Excluded.Count}|{string.Join(",", queryBehaviors.Order())}|{group.GetRawText()}";
        return CandidateCache.GetOrAdd(key, _ => Compute(group, run, queryBehaviors));
    }

    private List<string> Compute(JsonElement group, RunState run, HashSet<string> queryBehaviors)
    {
        var result = new List<string>();
        if (!group.TryGetProperty("Filters", out var filters) || filters.ValueKind != JsonValueKind.Array)
            return result;
        var behaviors = Behaviors(group);
        behaviors.UnionWith(queryBehaviors);
        foreach (var f in filters.EnumerateArray())
        {
            switch (GameData.Str(f, "$type"))
            {
                case "TSpawnFilterIdList":
                    result.AddRange(GameData.Strs(f, "Ids").Select(x => x.ToLowerInvariant()).Where(data.HasCard));
                    break;
                case "TSpawnFilterQuery":
                    var constraints = f.GetProperty("Constraints");
                    foreach (var pool in new[] { data.ItemIds, data.SkillIds })
                        foreach (var id in pool)
                        {
                            var card = data.Card(id);
                            if (GameData.Str(card, "SpawningEligibility") != "Always" || run.Excluded.Contains(id))
                                continue;
                            if (!behaviors.Contains("TSpawnBehaviorIgnoreHero") && !Mentions(constraints, "ConstraintHero"))
                            {
                                var heroes = GameData.Strs(card, "Heroes");
                                if (!heroes.Contains(run.Hero) && !heroes.Contains("Common"))
                                    continue;
                            }
                            if (Match(constraints, card, run))
                                result.Add(id);
                        }
                    break;
                default:
                    Count("filter " + GameData.Str(f, "$type"));
                    break;
            }
        }
        return result;
    }

    private static bool Mentions(JsonElement c, string type)
    {
        if (GameData.Str(c, "$type") == type)
            return true;
        return c.ValueKind == JsonValueKind.Object && c.TryGetProperty("Constraints", out var list) && list.ValueKind == JsonValueKind.Array
            && list.EnumerateArray().Any(x => Mentions(x, type));
    }

    private static bool Match(JsonElement c, JsonElement card, RunState run)
    {
        var isNot = c.TryGetProperty("IsNot", out var n) && n.ValueKind == JsonValueKind.True;
        bool hit;
        switch (GameData.Str(c, "$type"))
        {
            case "ConstraintAnd":
                return c.GetProperty("Constraints").EnumerateArray().All(x => Match(x, card, run));
            case "ConstraintOr":
                return c.GetProperty("Constraints").EnumerateArray().Any(x => Match(x, card, run));
            case "ConstraintCardType":
                hit = GameData.Strs(c, "Types").Contains(GameData.Str(card, "Type"));
                break;
            case "ConstraintTag":
                hit = GameData.Strs(c, "Tags").Intersect(GameData.Strs(card, "Tags")).Any();
                break;
            case "ConstraintHiddenTag":
                hit = GameData.Strs(c, "HiddenTags").Intersect(GameData.Strs(card, "HiddenTags")).Any();
                break;
            case "ConstraintHero":
                hit = GameData.Strs(c, "Heroes").Intersect(GameData.Strs(card, "Heroes")).Any();
                break;
            case "ConstraintIsOnlyHero":
                var heroes = GameData.Strs(card, "Heroes");
                hit = heroes.Count == 1 && GameData.Strs(c, "Heroes").Contains(heroes[0]);
                break;
            case "ConstraintSize":
                hit = GameData.Strs(c, "Sizes").Contains(GameData.Str(card, "Size"));
                break;
            case "ConstraintTier":
                // 등급은 뽑은 뒤 정해지므로 시작 등급으로 판정한다(추정).
                hit = GameData.Strs(c, "Tiers").Contains(GameData.Str(card, "StartingTier"));
                break;
            case "ConstraintId":
                hit = GameData.Strs(c, "Ids").Select(x => x.ToLowerInvariant()).Contains(GameData.Str(card, "Id").ToLowerInvariant());
                break;
            case "ConstraintEnchantmentEligible":
                // 목록 중 하나라도 그 카드 정의의 Enchantments에 있으면 맞음(2026-12-23, 전에는 항상 통과).
                hit = card.TryGetProperty("Enchantments", out var en) && en.ValueKind == JsonValueKind.Object
                    && GameData.Strs(c, "Enchantments").Any(x => en.TryGetProperty(x, out _));
                break;
            default:
                Count("constraint " + GameData.Str(c, "$type"));
                return true;
        }
        return hit != isNot;
    }

    /// <summary>묶음의 선행 조건. 알 수 없는 조건은 통과로 본다(추정).</summary>
    public static bool Prerequisites(JsonElement holder, RunState run)
    {
        if (!holder.TryGetProperty("Prerequisites", out var list) || list.ValueKind != JsonValueKind.Array)
            return true;
        foreach (var p in list.EnumerateArray())
        {
            switch (GameData.Str(p, "$type"))
            {
                case "TPrerequisiteRun":
                    var cond = p.GetProperty("Conditions");
                    switch (GameData.Str(cond, "$type"))
                    {
                        case "TRunConditionalPlayerHero":
                            // Operator: Any = 이 영웅들 중 하나일 때, None = 이 영웅들이 아닐 때.
                            // 근거: 레벨업 표에서 Jules는 None 묶음(Bronze item·Bronze Loot)을 받지 않고 Any 묶음(Chef Brolin)을 받는다(기록 레벨업 화면).
                            var listed = GameData.Strs(cond, "Heroes").Contains(OpponentPool.GameHero(run.Hero));
                            if (GameData.Str(cond, "Operator") == "None" ? listed : !listed)
                                return false;
                            break;
                        case "TRunConditionalCurrentDay":
                            var day = cond.GetProperty("CurrentDay").GetInt32();
                            if (!Compare(run.Day, GameData.Str(cond, "ComparisonOperator"), day))
                                return false;
                            break;
                        default:
                            Count("run condition " + GameData.Str(cond, "$type"));
                            break;
                    }
                    break;
                case "TPrerequisiteCardCount":
                    var subject = p.GetProperty("Subject");
                    var section = GameData.Str(subject, "TargetSection");
                    if (section == "")
                        break;
                    IEnumerable<Card> pool = section.Contains("Skill") ? run.Skills : run.Items;
                    var count = pool.Count(card => CardCondition(subject.TryGetProperty("Conditions", out var cc) ? cc : default, card));
                    var amount = p.TryGetProperty("Amount", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : 1;
                    if (!Compare(count, GameData.Str(p, "Comparison"), amount))
                        return false;
                    break;
                default:
                    Count("prerequisite " + GameData.Str(p, "$type"));
                    break;
            }
        }
        return true;
    }

    public static bool CardCondition(JsonElement c, Card card)
    {
        if (c.ValueKind != JsonValueKind.Object)
            return true;
        var isNot = c.TryGetProperty("IsNot", out var n) && n.ValueKind == JsonValueKind.True;
        bool hit;
        switch (GameData.Str(c, "$type"))
        {
            case "TCardConditionalAnd":
                return c.GetProperty("Conditions").EnumerateArray().All(x => CardCondition(x, card));
            case "TCardConditionalOr":
                return c.GetProperty("Conditions").EnumerateArray().Any(x => CardCondition(x, card));
            case "TCardConditionalId":
                hit = string.Equals(GameData.Str(c, "Id"), card.Template, StringComparison.OrdinalIgnoreCase);
                break;
            case "TCardConditionalTier":
                hit = GameData.Strs(c, "Tiers").Contains(GameData.Tiers[card.Tier]);
                break;
            case "TCardConditionalHiddenTag":
                hit = GameData.Strs(c, "Tags").Intersect(card.HiddenTags).Any();
                break;
            case "TCardConditionalTag":
                hit = GameData.Strs(c, "Tags").Intersect(card.Tags).Any();
                break;
            case "TCardConditionalType":
                hit = GameData.Str(c, "CardType") == card.Type;
                break;
            case "TCardConditionalHero":
                // Operator Any = 이 영웅들의 카드, None = 아닌 카드(레벨업 조건과 같은 읽기).
                var listed = GameData.Strs(c, "Heroes").Intersect(card.Heroes).Any();
                hit = GameData.Str(c, "Operator") == "None" ? !listed : listed;
                break;
            default:
                Count("card condition " + GameData.Str(c, "$type"));
                return true;
        }
        return hit != isNot;
    }

    public static bool Compare(int left, string op, int right) => op switch
    {
        "LessThan" => left < right,
        "LessThanOrEqual" => left <= right,
        "GreaterThan" => left > right,
        "GreaterThanOrEqual" => left >= right,
        "Equal" => left == right,
        "NotEqual" => left != right,
        _ => true,
    };

    /// <summary>이 스레드에서 지금까지 못 푼 부분 수. 만남 하나가 추정을 포함했는지 앞뒤 차이로 본다.</summary>
    [ThreadStatic]
    public static int ThreadUnsolved;

    /// <summary>이 스레드에서 마지막으로 못 푼 효과 이름(검토 화면 표시용).</summary>
    [ThreadStatic]
    public static string? ThreadLastUnsolved;

    public static void Count(string key)
    {
        ThreadUnsolved++;
        ThreadLastUnsolved = key;
        lock (Unknown)
            Unknown[key] = Unknown.GetValueOrDefault(key) + 1;
    }
}
