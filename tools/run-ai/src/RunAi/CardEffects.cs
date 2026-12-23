using System.Text.Json;

namespace RunAi;

/// <summary>
/// 전투 밖에서 가진 카드가 일으키는 효과: 시간·날짜 시작, 만남 고르기(상인 방문), 판매.
/// 근거는 카드 정의(Abilities·Tiers)다. 판매가(SellPrice) 올리기, 카드 주기, 플레이어 속성 바꾸기, 등급 올리기만 실행하고
/// 나머지는 「못 푼 효과」로 세어 추정 비율에 넣는다.
/// </summary>
public sealed partial class Rules
{
    public const string HourStarted = "TTriggerOnHourStarted";
    public const string DayStarted = "TTriggerOnDayStarted";
    public const string EncounterSelected = "TTriggerOnEncounterSelected";
    public const string CardSold = "TTriggerOnCardSold";

    /// <summary>카드의 지금 판매가: 기본 판매가(카드 정의 값, 없으면 표준표) + 카드 효과로 오른 값.</summary>
    public int SellPrice(Card c) => BaseSellPrice(c) + c.ValueBonus;

    private int BaseSellPrice(Card c) => data.CardPrice(c.Template, c.Type == "Skill" ? "Skill" : "Item", c.Size, c.Tier, buy: false);

    /// <summary>
    /// 지금 만남 카드의 판매 발동(2026-12-23): 예) Salvage Yard (Encounter)는 그 만남에서 판 카드의 태그에 따라 Chunk of Gold 등을 준다.
    /// 만남 카드의 능력치(Custom_0)는 그 만남이 이어지는 동안 s.EncounterCard에 남긴다. 능력은 번호 순서로 실행한다.
    /// 대상 조건(판 카드 TTargetCardTriggerSource의 Conditions)을 못 풀면 못 푼 효과로 센다.
    /// </summary>
    public void FireEncounterSold(RunState s, Card sold, Random rng)
    {
        if (s.Encounter is not { } enc || !data.HasCard(enc)
            || !data.Card(enc).TryGetProperty("Abilities", out var abilities) || abilities.ValueKind != JsonValueKind.Object)
            return;
        if (s.EncounterCard?.Template != enc)
            s.EncounterCard = new Card { Id = "encounter", Template = enc, Type = "Encounter", Tier = 0, Size = 0, Section = "Hand", Socket = -1 };
        var self = s.EncounterCard;
        foreach (var ab in abilities.EnumerateObject().OrderBy(x => int.TryParse(x.Name, out var k) ? k : int.MaxValue))
        {
            var a = ab.Value;
            var t = a.GetProperty("Trigger");
            if (GameData.Str(t, "$type") != CardSold || !t.TryGetProperty("Subject", out var subj) || GameData.Str(subj, "$type") != "TTargetCardTriggerSource")
                continue;
            s.EffectsTried++;
            var estimatedBefore = s.EffectsEstimated;
            var ok = true;
            if (subj.TryGetProperty("Conditions", out var cond) && cond.ValueKind == JsonValueKind.Object)
            {
                if (Solvable(cond))
                    ok = TargetCondition(cond, sold);
                else
                {
                    Estimated(s, "만남 판매 대상 조건");
                    ok = false;
                }
            }
            if (ok && PlayerPrerequisites(a, s, self))
            {
                s.EffectsRun++;
                RunCardAction(s, self, a.GetProperty("Action"), rng);
            }
            if (s.EffectsEstimated > estimatedBefore)
                s.EffectsUnsolvedTries++;
        }
    }

    /// <summary>가진 카드 중 trigger에 반응하는 능력을 실행한다. subject는 판매처럼 대상 카드가 있는 발동에 쓴다.</summary>
    public const string CardPurchased = "TTriggerOnCardPurchased";

    /// <summary>
    /// 퀘스트 진행(2026-12-23): 가진 카드의 Quests 항목 중 판 밖 트리거(팔기·사기·만남 고르기)에 맞는 것의 진행값(Quest_n)을 올린다.
    /// 목표에 닿으면 QuestCompletedCount +1, 보상 Attributes를 더하고, 보상 Tiers의 그 등급 Attributes로 값을 바꾼다(바꾸는지 더하는지는 추정).
    /// 보상 능력·오라는 전투 엔진이 진행값을 보고 켠다(Engine.cs 퀘스트 처리). 판 밖 보상 능력은 FireOwned가 함께 돈다.
    /// 전투 중 트리거(아이템 사용 등)의 진행은 엔진 안에서만 오르고 가상 판에 남지 않는다(모름).
    /// </summary>
    public const string FightEnded = "TTriggerOnFightEnded";

    /// <summary>전투가 끝난 뒤의 퀘스트 진행(예: Safe는 몬스터를 3번 이기면 끝남).</summary>
    public void QuestFightEnded(RunState s, bool pve, bool won)
    {
        _fight = (pve, won);
        try { QuestProgress(s, FightEnded, null, default); }
        finally { _fight = null; }
    }

    [ThreadStatic] private static (bool Pve, bool Won)? _fight;

    public void QuestProgress(RunState s, string trigger, Card? subject, JsonElement encounter)
    {
        foreach (var card in s.Items.Concat(s.Skills).ToList())
        {
            if (!data.HasCard(card.Template) || !data.Card(card.Template).TryGetProperty("Quests", out var quests) || quests.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var quest in quests.EnumerateArray())
                foreach (var entry in quest.GetProperty("Entries").EnumerateArray())
                {
                    if (!entry.TryGetProperty("Target", out var tg) || tg.ValueKind != JsonValueKind.Number)
                        continue;
                    var attr = GameData.Str(entry, "AttributeType");
                    var now = CardAttr(card, attr);
                    if (now >= tg.GetDouble() || !QuestTrigger(entry.GetProperty("Trigger"), trigger, card, subject, encounter, s))
                        continue;
                    if (entry.TryGetProperty("Prerequisites", out var pre) && pre.ValueKind == JsonValueKind.Array && pre.GetArrayLength() > 0)
                    {
                        Estimated(s, "퀘스트 항목 조건");
                        continue;
                    }
                    var add = entry.TryGetProperty("Update", out var up) && up.TryGetProperty("Value", out var uv) && GameData.Str(uv, "$type") == "TFixedValue"
                        ? (int)uv.GetProperty("Value").GetDouble() : 0;
                    if (add == 0)
                    {
                        Estimated(s, "퀘스트 진행값");
                        continue;
                    }
                    card.AttrBonus[attr] = card.AttrBonus.GetValueOrDefault(attr) + add;
                    if (now + add < tg.GetDouble() || !entry.TryGetProperty("Reward", out var reward) || reward.ValueKind != JsonValueKind.Object)
                        continue;
                    card.AttrBonus["QuestCompletedCount"] = card.AttrBonus.GetValueOrDefault("QuestCompletedCount") + 1;
                    if (reward.TryGetProperty("Attributes", out var ra) && ra.ValueKind == JsonValueKind.Object)
                        foreach (var p in ra.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number))
                            card.AttrBonus[p.Name] = card.AttrBonus.GetValueOrDefault(p.Name) + (int)p.Value.GetDouble();
                    if (reward.TryGetProperty("Tiers", out var rt) && rt.ValueKind == JsonValueKind.Object
                        && rt.TryGetProperty(GameData.Tiers[Math.Clamp(card.Tier, 0, GameData.Tiers.Length - 1)], out var level)
                        && level.TryGetProperty("Attributes", out var la) && la.ValueKind == JsonValueKind.Object)
                        foreach (var p in la.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number))
                            card.AttrBonus[p.Name] = card.AttrBonus.GetValueOrDefault(p.Name) + (int)p.Value.GetDouble() - CardAttr(card, p.Name);
                }
        }
    }

    private int CardAttr(Card card, string attr) =>
        data.TierAttributes(card.Template, card.Tier).GetValueOrDefault(attr) + card.AttrBonus.GetValueOrDefault(attr);

    private bool QuestTrigger(JsonElement t, string trigger, Card card, Card? subject, JsonElement encounter, RunState s)
    {
        var type = GameData.Str(t, "$type");
        if (type == "TTriggerOr")
            return t.TryGetProperty("Triggers", out var list) && list.ValueKind == JsonValueKind.Array
                && list.EnumerateArray().Any(x => QuestTrigger(x, trigger, card, subject, encounter, s));
        if (type != trigger)
            return false;
        if (trigger == EncounterSelected)
            return Matches(t, trigger, card, subject, encounter);
        if (trigger == FightEnded)
            return _fight is { } f
                && GameData.Str(t, "CombatType") is var ct && (ct == "" || ct == (f.Pve ? "PVE" : "PVP"))
                && GameData.Str(t, "CombatOutcome") is var co && (co == "" || co == (f.Won ? "Win" : "Lose"));
        if (subject == null || !t.TryGetProperty("Subject", out var subj))
            return false;
        switch (GameData.Str(subj, "$type"))
        {
            case "TTargetCardSelf":
                return card == subject;
            case "TTargetCardTriggerSource":
                if (subj.TryGetProperty("ExcludeSelf", out var ex) && ex.ValueKind == JsonValueKind.True && card == subject)
                    return false;
                if (!subj.TryGetProperty("Conditions", out var c) || c.ValueKind != JsonValueKind.Object)
                    return true;
                if (Solvable(c))
                    return TargetCondition(c, subject);
                Estimated(s, "퀘스트 대상 조건");
                return false;
            default:
                Estimated(s, "퀘스트 대상 " + GameData.Str(subj, "$type"));
                return false;
        }
    }

    /// <summary>끝난 퀘스트의 보상 능력(판 밖 발동에 쓰려고). 진행값이 목표 이상인 항목만.</summary>
    private IEnumerable<JsonProperty> QuestRewardAbilities(JsonElement def, Card card)
    {
        if (!def.TryGetProperty("Quests", out var quests) || quests.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var quest in quests.EnumerateArray())
            foreach (var entry in quest.GetProperty("Entries").EnumerateArray())
                if (entry.TryGetProperty("Target", out var tg) && tg.ValueKind == JsonValueKind.Number
                    && CardAttr(card, GameData.Str(entry, "AttributeType")) >= tg.GetDouble()
                    && entry.TryGetProperty("Reward", out var r) && r.ValueKind == JsonValueKind.Object
                    && r.TryGetProperty("Abilities", out var ab) && ab.ValueKind == JsonValueKind.Object)
                    foreach (var p in ab.EnumerateObject())
                        yield return p;
    }

    public void FireOwned(RunState s, string trigger, Random rng, Card? subject = null, JsonElement encounter = default)
    {
        if (trigger is CardSold or EncounterSelected or CardPurchased)
            QuestProgress(s, trigger, subject, encounter);
        var cards = s.Items.Concat(s.Skills).ToList();
        if (subject != null && !cards.Contains(subject))
            cards.Add(subject);
        foreach (var card in cards)
        {
            if (card != subject && !s.Items.Contains(card) && !s.Skills.Contains(card))
                continue;
            if (!data.HasCard(card.Template))
                continue;
            var def = data.Card(card.Template);
            var active = ActiveAbilityIds(def, card.Tier);
            var own = def.TryGetProperty("Abilities", out var abilities) && abilities.ValueKind == JsonValueKind.Object
                ? abilities.EnumerateObject().Where(ab => active.Contains(ab.Name)) : [];
            foreach (var ab in own.Concat(QuestRewardAbilities(def, card)))
            {
                var a = ab.Value;
                if (!Matches(a.GetProperty("Trigger"), trigger, card, subject, encounter))
                    continue;
                var where = GameData.Str(a, "ActiveIn");
                if (where == "HandOnly" && card.Section is not ("Hand" or "Skill"))
                    continue;
                if (where == "StashOnly" && card.Section != "Stash")
                    continue;
                // 조건 3의 분모(2026-12-23): 발동 시도 = 트리거·자리가 맞은 능력 하나. 그 시도 안에서(조건 판정 포함)
                // 못 푼 것이 하나라도 있으면 못 푼 시도 1번으로 센다. EffectsEstimated는 못 푼 부분 수라 시도 수보다 클 수 있다.
                s.EffectsTried++;
                var estimatedBefore = s.EffectsEstimated;
                if (PlayerPrerequisites(a, s, card))
                {
                    s.EffectsRun++;
                    RunCardAction(s, card, a.GetProperty("Action"), rng);
                }
                if (s.EffectsEstimated > estimatedBefore)
                    s.EffectsUnsolvedTries++;
            }
        }
    }

    private static HashSet<string> ActiveAbilityIds(JsonElement def, int tier)
    {
        var ids = new HashSet<string>();
        if (!def.TryGetProperty("Tiers", out var tiers) || tiers.ValueKind != JsonValueKind.Object)
            return ids;
        // 그 등급(없으면 바로 아래 등급)의 AbilityIds를 쓴다.
        for (var t = tier; t >= 0 && ids.Count == 0; t--)
            if (tiers.TryGetProperty(GameData.Tiers[t], out var level) && level.TryGetProperty("AbilityIds", out var list) && list.ValueKind == JsonValueKind.Array)
                foreach (var x in list.EnumerateArray())
                    ids.Add(x.GetString()!);
        return ids;
    }

    private static bool Matches(JsonElement t, string trigger, Card card, Card? subject, JsonElement encounter)
    {
        var type = GameData.Str(t, "$type");
        if (type == "TTriggerOr")
            return t.TryGetProperty("Triggers", out var list) && list.ValueKind == JsonValueKind.Array
                && list.EnumerateArray().Any(x => Matches(x, trigger, card, subject, encounter));
        if (type != trigger)
            return false;
        switch (trigger)
        {
            case CardSold:
                // 판매 발동은 「이 카드를 팔 때」(TTargetCardSelf)만 푼다.
                return t.TryGetProperty("Subject", out var subj) && GameData.Str(subj, "$type") == "TTargetCardSelf" && card == subject;
            case CardPurchased:
                // 카드 능력의 사기 발동은 「이 카드를 살 때」만 푼다(퀘스트 진행은 QuestProgress가 따로 본다).
                return t.TryGetProperty("Subject", out var bought) && GameData.Str(bought, "$type") == "TTargetCardSelf" && card == subject;
            case EncounterSelected:
                if (!t.TryGetProperty("Conditions", out var cond) || cond.ValueKind != JsonValueKind.Object)
                    return true;
                if (encounter.ValueKind != JsonValueKind.Object)
                    return false;
                // 만남 조건: 태그, Id, 등급(StartingTier). Id·등급은 2026-12-23 추가(Safe·Tour Schedule 퀘스트).
                switch (GameData.Str(cond, "$type"))
                {
                    case "TCardConditionalTag":
                        var tags = GameData.Strs(encounter, "Tags");
                        return GameData.Strs(cond, "Tags").Any(tags.Contains);
                    case "TCardConditionalId":
                        return string.Equals(GameData.Str(cond, "Id"), GameData.Str(encounter, "Id"), StringComparison.OrdinalIgnoreCase) != IsNot(cond);
                    case "TCardConditionalTier":
                        return GameData.Strs(cond, "Tiers").Contains(GameData.Str(encounter, "StartingTier")) != IsNot(cond);
                    default:
                        return false;
                }
            default:
                return true;
        }
    }

    /// <summary>TPrerequisitePlayer(골드 비교 등)는 카드 값을 알아야 해서 여기서 푼다. 나머지는 Spawner 규칙을 쓴다.</summary>
    private bool PlayerPrerequisites(JsonElement ability, RunState s, Card card)
    {
        if (!ability.TryGetProperty("Prerequisites", out var list) || list.ValueKind != JsonValueKind.Array)
            return true;
        foreach (var p in list.EnumerateArray())
        {
            var ptype = GameData.Str(p, "$type");
            if (ptype == "TPrerequisiteRun")
            {
                // 지금 만남 조건(2026-12-23): 예) Tinker's Package는 특정 만남에서만 발동.
                var rc = p.GetProperty("Conditions");
                if (GameData.Str(rc, "$type") != "TRunConditionalCurrentEncounter"
                    || !rc.TryGetProperty("Conditions", out var cc) || GameData.Str(cc, "$type") != "TCardConditionalId")
                {
                    Estimated(s, "조건 판 " + GameData.Str(rc, "$type"));
                    continue;
                }
                var match = string.Equals(GameData.Str(cc, "Id"), s.Encounter, StringComparison.OrdinalIgnoreCase) != IsNot(cc);
                if (match == IsNot(rc))
                    return false;
                continue;
            }
            if (ptype == "TPrerequisiteCardCount")
            {
                // 카드 수 조건(2026-12-23): 대상(자기 자신·구역) 중 조건에 맞는 카드 수를 Amount와 비교.
                var countSubject = p.GetProperty("Subject");
                int? count = null;
                if (GameData.Str(countSubject, "$type") == "TTargetCardSelf")
                {
                    if (!countSubject.TryGetProperty("Conditions", out var sc) || sc.ValueKind != JsonValueKind.Object)
                        count = 1;
                    else if (Solvable(sc))
                        count = TargetCondition(sc, card) ? 1 : 0;
                }
                else
                    count = Targets(s, card, countSubject)?.Count;
                if (count is not { } n)
                {
                    Estimated(s, "조건 카드 수 " + GameData.Str(countSubject, "$type"));
                    continue;
                }
                if (!Spawner.Compare(n, GameData.Str(p, "Comparison"), p.GetProperty("Amount").GetInt32()))
                    return false;
                continue;
            }
            if (ptype != "TPrerequisitePlayer")
            {
                Estimated(s, "조건 " + GameData.Str(p, "$type"));
                continue;
            }
            var subject = p.GetProperty("Subject");
            if (!subject.TryGetProperty("Conditions", out var c) || GameData.Str(c, "$type") != "TPlayerConditionalAttribute")
            {
                Estimated(s, "조건 플레이어 " + GameData.Str(c, "$type"));
                continue;
            }
            var have = GameData.Str(c, "Attribute") switch
            {
                "Gold" => s.Gold,
                "Level" => s.Level,
                "Income" => s.Income,
                _ => int.MinValue,
            };
            if (have == int.MinValue)
            {
                Estimated(s, "조건 플레이어 속성 " + GameData.Str(c, "Attribute"));
                continue;
            }
            var want = CardValue(s, card, c.GetProperty("ComparisonValue"));
            if (want is not { } w || !Spawner.Compare(have, GameData.Str(c, "ComparisonOperator"), w))
                return false;
        }
        return true;
    }

    /// <summary>범위 값(TRangeValue)을 뽑을 난수. RunCardAction이 들어올 때 정한다.</summary>
    [ThreadStatic] private static Random? _valueRng;

    private void RunCardAction(RunState s, Card card, JsonElement action, Random rng)
    {
        _valueRng = rng;
        switch (GameData.Str(action, "$type"))
        {
            case "TActionAnd":
                if (action.TryGetProperty("Actions", out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var x in list.EnumerateArray())
                        RunCardAction(s, card, x, rng);
                return;
            case "TActionCardModifyAttribute":
            {
                var targets = Targets(s, card, action.GetProperty("Target"));
                var amount = CardValue(s, card, action.GetProperty("Value"));
                var attr = GameData.Str(action, "AttributeType");
                var op = GameData.Str(action, "Operation");
                if (attr == "BuyPrice" || targets == null || amount == null
                    || op is not ("Add" or "Subtract" or "Multiply") || (op == "Multiply" && (attr == "SellPrice" || Duration(action) != null)))
                {
                    Estimated(s, $"카드 속성 {GameData.Str(action, "AttributeType")} 대상 {GameData.Str(action.GetProperty("Target"), "$type")}{(targets == null ? "(못 품)" : "")} 값 {GameData.Str(action.GetProperty("Value"), "$type")}{(amount == null ? "(못 품)" : "")} {GameData.Str(action, "Operation")}");
                    return;
                }
                var delta = op == "Subtract" ? -amount.Value : amount.Value;
                foreach (var t in targets)
                {
                    if (op == "Multiply")
                    {
                        // 곱하기(예: Salvage Yard가 판매마다 자기 Custom_0 × 0): 지금 값(등급 값 + 영구 증가)을 곱한 값으로 바꾼다.
                        var now = data.TierAttributes(t.Template, t.Tier).GetValueOrDefault(attr) + t.AttrBonus.GetValueOrDefault(attr);
                        t.AttrBonus[attr] = t.AttrBonus.GetValueOrDefault(attr) + now * amount.Value - now;
                        continue;
                    }
                    if (attr == "SellPrice")
                        t.ValueBonus = Math.Max(-BaseSellPrice(t), t.ValueBonus + delta);
                    else
                    {
                        // 능력치 증가(2026-12-23): 등급 기본값에 더해 전투 엔진에 넘긴다(Fighter.Build).
                        // 기간 없음 = 영구, UntilEndOfDay = 그날 끝까지(날이 바뀌면 지움). 그 밖의 기간은 판 밖에서 나오지 않는다(자료 확인).
                        var bonus = Duration(action) == "UntilEndOfDay" ? t.DayBonus : t.AttrBonus;
                        bonus[attr] = bonus.GetValueOrDefault(attr) + delta;
                    }
                }
                return;
            }
            case "TActionGameSpawnCards":
            {
                var ctx = action.GetProperty("SpawnContext");
                int? limit = ctx.TryGetProperty("Limit", out var lim) && lim.ValueKind == JsonValueKind.Object && GameData.Str(lim, "$type") != "TFixedValue"
                    ? CardValue(s, card, lim) : null;
                if (ctx.TryGetProperty("Limit", out lim) && lim.ValueKind == JsonValueKind.Object && GameData.Str(lim, "$type") != "TFixedValue" && limit == null)
                {
                    Estimated(s, "카드 주기 개수 " + GameData.Str(lim, "$type"));
                    return;
                }
                var picks = SingleIdCopies(ctx, limit, card) ?? new Spawner(data).Run(ctx, s, rng, limit);
                foreach (var p in picks)
                {
                    var type = GameData.Str(data.Card(p.Template), "Type");
                    if (type == "Item")
                    {
                        var before = s.Items.Count;
                        if (!Gain(s, p.Template, p.Tier, fuse: false))
                            s.LostToFullStash++;
                        else if (s.Items.Count > before)
                            EnchantSpawned(s, ctx, card, s.Items[^1], rng);
                    }
                    else if (type == "Skill")
                    {
                        s.Skills.Add(NewCard(s, p.Template, p.Tier, "Skill", -1));
                        s.SkillGains.Add($"D{s.Day} 카드효과 {s.Skills[^1].Name}");
                    }
                }
                return;
            }
            case "TActionPlayerModifyAttribute":
            {
                var amount = CardValue(s, card, action.GetProperty("Value"));
                if (amount is not { } v || GameData.Str(action, "Operation") is not ("Add" or "Subtract"))
                {
                    Estimated(s, $"플레이어 속성 {GameData.Str(action, "AttributeType")} 값 {GameData.Str(action.GetProperty("Value"), "$type")} {GameData.Str(action, "Operation")}");
                    return;
                }
                if (GameData.Str(action, "Operation") == "Subtract")
                    v = -v;
                switch (GameData.Str(action, "AttributeType"))
                {
                    case "Gold": s.Gold = Math.Max(0, s.Gold + v); break;
                    case "Income": s.Income += v; break;
                    case "Experience": s.Xp += v; break;
                    case "Prestige": s.Prestige = Math.Min(StartPrestige, s.Prestige + v); break;
                    case "HealthMax":
                        s.HealthMax += v;
                        if (Rules.IsUntilEndOfDay(action))
                            s.DayHealthMax += v;
                        break;
                    default: Estimated(s, "플레이어 속성 " + GameData.Str(action, "AttributeType")); break;
                }
                return;
            }
            case "TActionCardUpgrade":
            {
                var targets = Targets(s, card, action.GetProperty("Target"));
                if (targets == null)
                {
                    Estimated(s, "등급 올리기 대상 " + GameData.Str(action.GetProperty("Target"), "$type"));
                    return;
                }
                foreach (var t in targets.Where(t => t.Tier < data.TierRange(t.Template).High))
                    t.Tier++;
                return;
            }
            case "TActionCardTransform":
            {
                // 변신(2026-12-23): 대상 카드를 SpawnContext에서 뽑은 카드로 바꾼다. 결과는 발동할 때 뽑으므로 AI가 미리 알지 못한다.
                // 같은 id·자리를 쓰고, 등급은 이어받되(InheritTier) 새 카드에 없는 등급이면 가장 가까운 등급, 인챈트는 InheritEnchantment일 때만 남긴다.
                // 영구·그날 증가는 새 카드에 넘기지 않는다(미확인). 크기가 달라 그 자리에 안 들어가면 못 푼 효과로 센다.
                var targets = Targets(s, card, action.GetProperty("Target"));
                if (targets == null || !action.TryGetProperty("SpawnContext", out var spawn) || spawn.ValueKind != JsonValueKind.Object)
                {
                    Estimated(s, "변신 대상 " + GameData.Str(action.GetProperty("Target"), "$type"));
                    return;
                }
                bool? Inherit(string kind) => spawn.TryGetProperty("Behaviors", out var bs) && bs.ValueKind == JsonValueKind.Array
                    ? bs.EnumerateArray().Where(x => GameData.Str(x, "$type") == kind).Select(x => (bool?)(x.TryGetProperty("Inherits", out var i) && i.ValueKind == JsonValueKind.True)).FirstOrDefault()
                    : null;
                foreach (var t in targets.ToList())
                {
                    var pick = new Spawner(data).Run(spawn, s, rng, 1).FirstOrDefault();
                    if (pick == null || !data.HasCard(pick.Template))
                    {
                        Estimated(s, "변신 후보 없음");
                        continue;
                    }
                    var range = data.TierRange(pick.Template);
                    var tier = Inherit("TSpawnBehaviorInheritTier") == true ? Math.Clamp(t.Tier, range.Low, range.High) : pick.Tier;
                    var size = ItemSize(pick.Template);
                    var index = s.Items.IndexOf(t);
                    var sockets = t.Section == "Hand" ? UnlockedSockets(s.Level) : Enumerable.Range(0, StashSockets).ToArray();
                    var used = s.Items.Where(i => i.Section == t.Section && i != t).SelectMany(i => Enumerable.Range(i.Socket, i.Size)).ToHashSet();
                    var fits = Enumerable.Range(t.Socket, size).All(x => sockets.Contains(x) && !used.Contains(x));
                    if (index < 0 || !fits)
                    {
                        Estimated(s, "변신 크기 다름");
                        continue;
                    }
                    var next = NewCard(s, pick.Template, tier, t.Section, t.Socket);
                    next.Id = t.Id;
                    if (Inherit("TSpawnBehaviorInheritEnchantment") == true && t.Enchant != null)
                        next.Enchant = t.Enchant;
                    s.Items[index] = next;
                    _log?.Add($"    변신 {t.Name} → {next.Name}");
                }
                return;
            }
            default:
                Estimated(s, "행동 " + GameData.Str(action, "$type"));
                return;
        }
    }

    /// <summary>못 푼 효과를 세고 이유를 남긴다(2026-12-23: 이유별 횟수를 play 출력의 「못 푼 부분」 표에 냄).</summary>
    private static string? Duration(JsonElement action) =>
        action.TryGetProperty("Duration", out var d) && d.ValueKind == JsonValueKind.Object ? GameData.Str(d, "DurationType") : null;

    private static void Estimated(RunState s, string why)
    {
        s.EffectsEstimated++;
        s.EstimatedWhy[why] = s.EstimatedWhy.GetValueOrDefault(why) + 1;
        Spawner.Count("카드 효과 " + why);
    }

    /// <summary>IdList 한 장짜리 묶음 + 개수 참조(예: 돼지저금통 → 판매가만큼 잔돈)는 그 카드를 개수만큼 준다.</summary>
    private List<Spawner.Pick>? SingleIdCopies(JsonElement ctx, int? limit, Card card)
    {
        if (limit is not { } n || !ctx.TryGetProperty("Groups", out var groups) || groups.GetArrayLength() != 1)
            return null;
        var g = groups[0];
        if (!g.TryGetProperty("Filters", out var filters) || filters.GetArrayLength() != 1 || GameData.Str(filters[0], "$type") != "TSpawnFilterIdList")
            return null;
        var ids = GameData.Strs(filters[0], "Ids");
        if (ids.Count != 1 || !data.HasCard(ids[0]))
            return null;
        var inherit = ctx.TryGetProperty("Behaviors", out var bs) && bs.ValueKind == JsonValueKind.Array
            && bs.EnumerateArray().Any(b => GameData.Str(b, "$type") == "TSpawnBehaviorInheritTier" && b.TryGetProperty("Inherits", out var i) && i.ValueKind == JsonValueKind.True);
        var tier = inherit ? Math.Clamp(card.Tier, data.TierRange(ids[0]).Low, data.TierRange(ids[0]).High) : data.TierRange(ids[0]).Low;
        return Enumerable.Range(0, Math.Max(0, n)).Select(_ => new Spawner.Pick(ids[0].ToLowerInvariant(), tier)).ToList();
    }

    /// <summary>자기 자신·왼쪽·오른쪽 카드 대상. 그 밖의 대상은 null(못 푼 효과).</summary>
    private List<Card>? Targets(RunState s, Card card, JsonElement target)
    {
        switch (GameData.Str(target, "$type"))
        {
            case "TTargetCardSelf":
                return [card];
            case "TTargetCardPositional":
                var mode = GameData.Str(target, "TargetMode");
                var row = s.Items.Where(i => i.Section == card.Section && i != card).ToList();
                Card? pick = mode switch
                {
                    "LeftCard" => row.Where(i => i.Socket + i.Size == card.Socket).FirstOrDefault(),
                    "RightCard" => row.Where(i => i.Socket == card.Socket + card.Size).FirstOrDefault(),
                    _ => null,
                };
                if (mode is not ("LeftCard" or "RightCard"))
                    return null;
                var result = pick == null ? new List<Card>() : [pick];
                if (target.TryGetProperty("IncludeOrigin", out var inc) && inc.ValueKind == JsonValueKind.True)
                    result.Add(card);
                return result;
            case "TTargetCardSection":
            case "TTargetCardXMost":
            {
                // 2026-12-23: 손·보관함 구역 전체, 또는 손의 맨 왼쪽·오른쪽 카드. 조건은 태그·숨은 태그(Any)만 푼다.
                var section = GameData.Str(target, "TargetSection");
                var inHand = section is "SelfHand" or "SelfHandAndStash" or "AbsolutePlayerHand" or "AbsolutePlayerHandAndStash";
                var inStash = section is "SelfStash" or "SelfHandAndStash" or "AbsolutePlayerHandAndStash";
                if (!inHand && !inStash)
                    return null;
                var exclude = target.TryGetProperty("ExcludeSelf", out var ex) && ex.ValueKind == JsonValueKind.True;
                var pool = s.Items.Where(i => (inHand && i.Section == "Hand" || inStash && i.Section == "Stash") && !(exclude && i == card)).ToList();
                if (target.TryGetProperty("Conditions", out var cond) && cond.ValueKind == JsonValueKind.Object)
                {
                    if (!Solvable(cond))
                        return null;
                    pool = pool.Where(i => TargetCondition(cond, i)).ToList();
                }
                if (GameData.Str(target, "$type") == "TTargetCardSection")
                    return pool;
                var hand = pool.Where(i => i.Section == "Hand").OrderBy(i => i.Socket).ToList();
                return GameData.Str(target, "TargetMode") switch
                {
                    "LeftMostCard" => hand.Take(1).ToList(),
                    "RightMostCard" => hand.TakeLast(1).ToList(),
                    _ => null,
                };
            }
            default:
                return null;
        }
    }

    /// <summary>대상 조건 중 푸는 것: 그리고·또는, 태그·숨은 태그(Any), 능력치 비교(고정값), 치명타 가능(전투 엔진과 같은 정의).</summary>
    private static bool Solvable(JsonElement c) => GameData.Str(c, "$type") switch
    {
        "TCardConditionalAnd" or "TCardConditionalOr" => c.GetProperty("Conditions").EnumerateArray().All(Solvable),
        "TCardConditionalTag" or "TCardConditionalHiddenTag" => GameData.Str(c, "Operator") is "Any" or "" or "None",
        "TCardConditionalId" or "TCardConditionalSize" or "TCardConditionalTier" or "TCardConditionalType" => true,
        "TCardConditionalAttribute" => GameData.Str(c.GetProperty("ComparisonValue"), "$type") == "TFixedValue",
        "TCardConditionalCanCrit" or "TCardConditionalHasEnchantment" => true,
        _ => false,
    };

    private bool TargetCondition(JsonElement c, Card card)
    {
        var not = c.TryGetProperty("IsNot", out var n) && n.ValueKind == JsonValueKind.True;
        switch (GameData.Str(c, "$type"))
        {
            case "TCardConditionalAnd":
                return c.GetProperty("Conditions").EnumerateArray().All(x => TargetCondition(x, card));
            case "TCardConditionalOr":
                return c.GetProperty("Conditions").EnumerateArray().Any(x => TargetCondition(x, card));
            // Operator None = 그 태그가 하나도 없음(Salvage Yard 「Loot 태그 없는 작은 아이템」).
            case "TCardConditionalTag":
                return GameData.Strs(c, "Tags").Any(card.Tags.Contains) != (not ^ GameData.Str(c, "Operator") == "None");
            case "TCardConditionalHiddenTag":
                return GameData.Strs(c, "Tags").Any(card.HiddenTags.Contains) != (not ^ GameData.Str(c, "Operator") == "None");
            case "TCardConditionalId":
                return string.Equals(GameData.Str(c, "Id"), card.Template, StringComparison.OrdinalIgnoreCase) != not;
            // 카드 종류(2026-12-23, 퀘스트 「아이템을 팔 때」 등): 스킬 칸 카드는 Skill, 나머지는 카드 정의의 Type.
            case "TCardConditionalType":
                return string.Equals(GameData.Str(c, "CardType"), card.Section == "Skill" ? "Skill" : GameData.Str(data.Card(card.Template), "Type"), StringComparison.OrdinalIgnoreCase) != not;
            case "TCardConditionalSize":
                return GameData.Strs(c, "Sizes").Select(GameData.SizeOf).Contains(card.Size) != not;
            case "TCardConditionalTier":
                return GameData.Strs(c, "Tiers").Contains(GameData.Tiers[Math.Clamp(card.Tier, 0, GameData.Tiers.Length - 1)]) != not;
            case "TCardConditionalAttribute":
            {
                var attr = GameData.Str(c, "Attribute");
                var value = data.TierAttributes(card.Template, card.Tier).GetValueOrDefault(attr) + card.AttrBonus.GetValueOrDefault(attr) + card.DayBonus.GetValueOrDefault(attr);
                return Spawner.Compare(value, GameData.Str(c, "ComparisonOperator"), (int)c.GetProperty("ComparisonValue").GetProperty("Value").GetDouble()) != not;
            }
            case "TCardConditionalCanCrit":
                return CanCrit(card) != not;
            case "TCardConditionalHasEnchantment":
            {
                var want = GameData.Str(c, "Enchantment");
                var has = card.Enchant != null && (string.IsNullOrEmpty(want) || string.Equals(want, card.Enchant, StringComparison.OrdinalIgnoreCase));
                return has != not;
            }
            default:
                return false;
        }
    }

    /// <summary>전투 엔진 Engine.cs:345와 같은 정의: 숨은 태그 CanCrit, 또는 그 등급의 「쓸 때」 능력이 피해·방어막·회복·화상·독·재생이면.</summary>
    private static bool IsNot(JsonElement c) => c.TryGetProperty("IsNot", out var n) && n.ValueKind == JsonValueKind.True;

    private bool CanCrit(Card card)
    {
        if (card.HiddenTags.Contains("CanCrit"))
            return true;
        if (card.Type != "Item" || !data.HasCard(card.Template))
            return false;
        var def = data.Card(card.Template);
        if (!def.GetProperty("Tiers").TryGetProperty(GameData.Tiers[card.Tier], out var tier) || !tier.TryGetProperty("AbilityIds", out var ids)
            || !def.TryGetProperty("Abilities", out var abilities))
            return false;
        foreach (var id in ids.EnumerateArray())
            if (abilities.TryGetProperty(id.GetString()!, out var ab)
                && GameData.Str(ab.GetProperty("Trigger"), "$type") == "TTriggerOnCardFired"
                && CombatSim.Core.ActionBuilder.CritActions.Contains(GameData.Str(ab.GetProperty("Action"), "$type")))
                return true;
        return false;
    }

    /// <summary>카드 문맥이 있는 값: 고정·범위·카드 속성 참조(곱하기·더하기 보정). 못 풀면 null.</summary>
    private int? CardValue(RunState s, Card card, JsonElement v) =>
        CardNumber(s, card, v) is { } x ? (int)Math.Round(x, MidpointRounding.AwayFromZero) : null;

    /// <summary>카드 효과의 값: 고정값, 자기 카드 능력치, 플레이어 능력치 참조(Modifier 안의 값도 같은 방법으로 푼다).</summary>
    private double? CardNumber(RunState s, Card card, JsonElement v)
    {
        switch (GameData.Str(v, "$type"))
        {
            case "TFixedValue":
                return v.GetProperty("Value").GetDouble();
            case "TReferenceValuePlayerAttributeUnscaled":
                return Rules.PlayerNumber(s, v, x => CardNumber(s, card, x));
            case "TRangeValue" when _valueRng != null:
                // 범위 값은 끝값을 포함해 같은 확률로 뽑는다(Rules.Value와 같은 방법, 분포는 추정).
                return _valueRng.Next((int)v.GetProperty("MinValue").GetDouble(), (int)v.GetProperty("MaxValue").GetDouble() + 1);
            case "TReferenceValueCardAttribute":
            {
                if (GameData.Str(v.GetProperty("Target"), "$type") != "TTargetCardSelf")
                    return null;
                var name = GameData.Str(v, "AttributeType");
                double baseValue = name == "SellPrice"
                    ? SellPrice(card)
                    : data.TierAttributes(card.Template, card.Tier).TryGetValue(name, out var a) ? a
                    : v.TryGetProperty("DefaultValue", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : 0;
                return Rules.Modify(baseValue, v, x => CardNumber(s, card, x));
            }
            default:
                return null;
        }
    }
}
