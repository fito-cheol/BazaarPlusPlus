using System.Text.Json;

namespace CombatSim.Core;

/// <summary>
/// 게임 카드 정의(JSON)의 수치·대상·조건·발동을 실행 함수로 바꾼다.
/// 모르는 형식은 실행되는 순간 UnsupportedEffectException을 던지는 함수가 된다.
/// </summary>
public sealed class Compiler(Engine engine)
{
    public static string Type(JsonElement e) => e.GetProperty("$type").GetString()!;

    public static bool Missing(JsonElement e, string name, out JsonElement value) =>
        !e.TryGetProperty(name, out value) || value.ValueKind == JsonValueKind.Null;

    private static bool Flag(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string Text(JsonElement e, string name) => e.GetProperty(name).GetString()!;

    public static HashSet<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Select(x => x.GetString()!).ToHashSet()
            : [];

    private static double Default(JsonElement e) =>
        e.TryGetProperty("DefaultValue", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    public static bool Compare(string op, double a, double b) =>
        op switch
        {
            "Equal" => a == b,
            "NotEqual" => a != b,
            "GreaterThan" => a > b,
            "GreaterThanOrEqual" => a >= b,
            "LessThan" => a < b,
            "LessThanOrEqual" => a <= b,
            _ => throw new UnsupportedEffectException($"비교 {op}"),
        };

    // ---- 수치 ----

    public ValueFunc Value(JsonElement e)
    {
        var type = Type(e);
        var modify = Modify(e);
        var initial = Default(e);
        switch (type)
        {
            case "TFixedValue":
                var number = e.GetProperty("Value").GetDouble();
                return _ => number;
            case "TRangeValue":
                var min = e.GetProperty("MinValue").GetDouble();
                var max = e.GetProperty("MaxValue").GetDouble();
                return c => modify(Math.Floor(min + (engine.Random.NextDouble() * (max + 1 - min))), c);
            case "TReferenceValueAttributeChange":
                return c => Math.Abs(modify(c.Event?.Delta ?? initial, c));
            case "TReferenceValueCardAttribute":
            case "TReferenceValueCardAttributeUnscaled":
            {
                var attribute = Attr.Id(Text(e, "AttributeType"));
                if (Missing(e, "Target", out var targetJson))
                    return c => modify(initial, c);
                var target = Cards(targetJson);
                var unscaled = type.EndsWith("Unscaled");
                return c =>
                {
                    var list = target(c);
                    if (list.Count == 0 || !list[0].Has[attribute])
                        return modify(initial, c);
                    return modify(unscaled ? list[0].Unscaled[attribute] : list[0].V[attribute], c);
                };
            }
            case "TReferenceValueCardAttributeAggregate":
            {
                var attribute = Attr.Id(Text(e, "AttributeType"));
                var target = Cards(e.GetProperty("Target"));
                return c => modify(target(c) is { Count: > 0 } list ? list.Sum(x => x.V[attribute]) : initial, c);
            }
            case "TReferenceValueCardCount":
            case "TReferenceValueUniqueCardCount":
            case "TReferenceValueCardTagCount":
            {
                var target = Cards(e.GetProperty("Target"));
                var distinct = Flag(e, "Distinct");
                Func<List<Card>, double> count = type switch
                {
                    "TReferenceValueCardCount" => list => list.Count,
                    "TReferenceValueUniqueCardCount" => list => list.Select(x => x.Data.Template).Distinct().Count(),
                    _ when distinct => list => list.SelectMany(x => x.Tags).Distinct().Count(),
                    _ => list => list.Sum(x => x.Tags.Count),
                };
                return c => modify(target(c) is { Count: > 0 } list ? count(list) : initial, c);
            }
            case "TReferenceValuePlayerAttribute":
            case "TReferenceValuePlayerAttributeUnscaled":
            {
                var attribute = Attr.Id(Text(e, "AttributeType"));
                var target = Players(e.GetProperty("Target"));
                var unscaled = type.EndsWith("Unscaled");
                return c =>
                {
                    var list = target(c);
                    return modify(
                        list.Count == 0 ? initial : unscaled ? list[0].Unscaled[attribute] : list[0].V[attribute], c);
                };
            }
            default:
                return _ => throw new UnsupportedEffectException($"수치 {type}");
        }
    }

    private Func<double, Context, double> Modify(JsonElement e)
    {
        if (Missing(e, "Modifier", out var modifier))
            return (v, _) => v;
        var value = Value(modifier.GetProperty("Value"));
        var round = !modifier.TryGetProperty("ShouldRound", out var r) || r.ValueKind != JsonValueKind.False;
        double Round(float x) =>
            !round ? x : x is > 0 and < 1 ? 1 : Math.Round(x, MidpointRounding.AwayFromZero);
        switch (Text(modifier, "ModifyMode"))
        {
            case "Add":
                return (v, c) => v + value(c);
            case "Subtract":
                return (v, c) => v - value(c);
            // 게임은 float로 계산한다. 반올림 경계에서 결과가 갈리므로 float를 유지한다.
            case "Multiply":
                return (v, c) => Round((float)v * (float)value(c));
            case "Divide":
                return (v, c) =>
                {
                    var divisor = (float)value(c);
                    return divisor == 0 ? v : Round((float)v / divisor);
                };
            case var mode:
                return (_, _) => throw new UnsupportedEffectException($"수치 변형 {mode}");
        }
    }

    // ---- 카드 대상 ----

    public CardTarget Cards(JsonElement e) => Cards(e, _ => null, null, "");

    private CardTarget AllCards(JsonElement e) => Cards(e, _ => int.MaxValue, null, "");

    /// <param name="e">대상 정의.</param>
    /// <param name="limit">고를 수 있는 최대 수. null이면 제한 없음(무작위 대상은 1장).</param>
    /// <param name="priorities">먼저 고를 조건의 순서.</param>
    /// <param name="abilityId">기록 대조용 능력 번호.</param>
    public CardTarget Cards(JsonElement e, Func<Context, int?> limit, CardFilter[]? priorities, string abilityId)
    {
        var type = Type(e);
        var filter = Missing(e, "Conditions", out var conditions) ? null : Filter(conditions);
        var excludeSelf = Flag(e, "ExcludeSelf");
        CardTarget source;
        switch (type)
        {
            case "TTargetCardSelf":
                source = c => c.Self.Alive ? [c.Self] : [];
                break;
            case "TTargetCardTriggerSource":
                source = c => c.Event?.Source is { Alive: true } s ? [s] : [];
                break;
            case "TTargetCardTriggerTarget":
                source = c => c.Event?.TargetCards.Where(t => t.Alive).ToList() ?? [];
                break;
            case "TTargetCardOccupying":
                // 소켓 효과는 그 자리 카드가 파괴된 뒤에도 그 카드에 계속 붙는다(관찰: d7ec Micro Mach 파괴 뒤 소켓의 쿨다운 감소 10% 유지).
                source = c => c.Self.Owner.Hand
                    .Where(h => h.Left <= c.Self.Left && c.Self.Left <= h.Right).ToList();
                break;
            case "TTargetCardSection" or "TTargetCardRandom" or "TTargetCardXMost":
                source = Section(Text(e, "TargetSection"));
                break;
            case "TTargetCardPositional":
                source = Positional(e);
                break;
            default:
                return _ => throw new UnsupportedEffectException($"대상 {type}");
        }
        var random = type == "TTargetCardRandom";
        var xmost = type == "TTargetCardXMost" ? Text(e, "TargetMode") : null;
        return c =>
        {
            var list = source(c);
            if (excludeSelf)
                list.Remove(c.Self);
            if (filter != null && list.Count > 0)
                list = filter(list, c);
            if (xmost != null)
                return list.Count == 0 ? list : [xmost == "LeftMostCard" ? list.MinBy(x => x.Left)! : list.MaxBy(x => x.Left)!];
            var count = limit(c);
            if (random)
                return PickRandom(list, count is > 0 ? count.Value : 1, priorities, c, abilityId);
            if (count is not > 0 || list.Count <= count)
                return list;
            var picked = new List<Card>();
            foreach (var group in priorities?.Select(p => p(list, c)) ?? [list])
                foreach (var card in group.OrderBy(x => x.Left))
                    if (picked.Count < count && !picked.Contains(card))
                        picked.Add(card);
            return picked.Count > 0 ? picked : list.Take(count.Value).ToList();
        };
    }

    private List<Card> PickRandom(List<Card> list, int count, CardFilter[]? priorities, Context c, string abilityId)
    {
        if (abilityId != "" && engine.Oracle?.Targets(engine.Frame, c.Self.Id, abilityId) is { } known)
            return known.Select(engine.Find).OfType<Card>().ToList();
        var picked = new List<Card>();
        foreach (var group in priorities?.Select(p => p(list, c)) ?? [list])
        {
            var pool = group.Except(picked).ToList();
            while (picked.Count < count && pool.Count > 0)
            {
                var index = engine.Random.Next(pool.Count);
                picked.Add(pool[index]);
                pool.RemoveAt(index);
            }
        }
        return picked;
    }

    private static List<Card> Live(params IEnumerable<Card>[] groups) =>
        groups.SelectMany(x => x).Where(x => x.Alive).ToList();

    /// <summary>수리 대상을 고를 때만 켠다. 켜면 대상 구역에 파괴된 카드만 든다.</summary>
    public bool IncludeDisabled { get; set; }

    private CardTarget Section(string section) =>
        IncludeDisabled && section == "SelfHand" ? c => c.Self.Owner.Hand.Where(x => !x.Alive).ToList()
        : IncludeDisabled ? _ => throw new UnsupportedEffectException($"수리 대상 구역 {section}")
        : section switch
        {
            "SelfHand" => c => Live(c.Self.Owner.Hand),
            "SelfStash" => c => Live(c.Self.Owner.Stash),
            "SelfHandAndStash" => c => Live(c.Self.Owner.Hand, c.Self.Owner.Stash),
            "SelfSkills" => c => Live(c.Self.Owner.Skills),
            "SelfBoard" => c => Live(c.Self.Owner.Hand, c.Self.Owner.Skills),
            "SelfNeighbors" => c => Neighbors(c.Self, true, true),
            "SelfSocketEffects" => c => Live(c.Self.Owner.SocketEffects),
            "OpponentHand" => c => Live(c.Self.Owner.Foe.Hand),
            "OpponentSkills" => c => Live(c.Self.Owner.Foe.Skills),
            "OpponentBoard" => c => Live(c.Self.Owner.Foe.Hand, c.Self.Owner.Foe.Skills),
            "OpponentStash" => c => Live(c.Self.Owner.Foe.Stash),
            "OpponentHandAndStash" => c => Live(c.Self.Owner.Foe.Hand, c.Self.Owner.Foe.Stash),
            "AllHands" => _ => Live(engine.Opponent.Hand, engine.Player.Hand),
            "AllBoards" or "AllHandsAndSkills" => _ =>
                Live(engine.Player.Hand, engine.Player.Skills, engine.Opponent.Hand, engine.Opponent.Skills),
            "AbsolutePlayerHand" => _ => Live(engine.Player.Hand),
            "AbsolutePlayerHandAndStash" => _ => Live(engine.Player.Hand, engine.Player.Stash),
            "AbsolutePlayerSkills" => _ => Live(engine.Player.Skills),
            "AbsoluteOpponentHand" => _ => Live(engine.Opponent.Hand),
            // 상점·선택 화면의 카드. 전투 중에는 없다.
            "SelectionSet" => _ => [],
            "TriggerSourceNeighbors" => c => c.Event?.Source is { } s ? Neighbors(s, true, true) : [],
            _ => _ => throw new UnsupportedEffectException($"대상 구역 {section}"),
        };

    private static List<Card> Row(Card origin) =>
        origin.Data.Type == "SocketEffect" ? origin.Owner.SocketEffects
        : !origin.IsItem ? []
        : origin.InStash ? origin.Owner.Stash
        : origin.Owner.Hand;

    private static List<Card> Neighbors(Card origin, bool left, bool right) =>
        Row(origin).Where(x => x.Alive
            && ((left && x.Right == origin.Left - 1) || (right && x.Left == origin.Right + 1))).ToList();

    private static CardTarget Positional(JsonElement e)
    {
        var fromTrigger = Text(e, "Origin") == "TriggerSource";
        var includeOrigin = Flag(e, "IncludeOrigin");
        var mode = Text(e, "TargetMode");
        return c =>
        {
            if ((fromTrigger ? c.Event?.Source : c.Self) is not { } origin)
                return [];
            var list = mode switch
            {
                "Neighbor" => Neighbors(origin, true, true),
                "LeftCard" => Neighbors(origin, true, false),
                "RightCard" => Neighbors(origin, false, true),
                "AllLeftCards" => Row(origin).Where(x => x.Alive && x.Right < origin.Left).ToList(),
                "AllRightCards" => Row(origin).Where(x => x.Alive && x.Left > origin.Right).ToList(),
                _ => throw new UnsupportedEffectException($"위치 {mode}"),
            };
            if (includeOrigin && !list.Contains(c.Self))
                list.Add(c.Self);
            return list;
        };
    }

    // ---- 카드 조건 ----

    private static CardFilter Where(Func<Card, Context, bool> test) => (list, c) => list.Where(x => test(x, c)).ToList();

    private static Func<HashSet<string>, bool> ListTest(JsonElement e, string name)
    {
        var wanted = Strings(e, name);
        return (e.TryGetProperty("Operator", out var o) ? o.GetString() : "Any") switch
        {
            "All" => wanted.IsSubsetOf,
            "None" => have => !wanted.Overlaps(have),
            _ => wanted.Overlaps,
        };
    }

    public CardFilter Filter(JsonElement e)
    {
        var type = Type(e);
        var not = Flag(e, "IsNot");
        switch (type)
        {
            case "TCardConditionalAnd":
            {
                // 게임과 같은 순서: 단순 조건 → 묶음 조건 → 최고/최저 조건.
                var parts = e.GetProperty("Conditions").EnumerateArray()
                    .OrderBy(x => Type(x) switch
                    {
                        "TCardConditionalAttributeHighest" or "TCardConditionalAttributeLowest" => 2,
                        "TCardConditionalAnd" or "TCardConditionalOr" => 1,
                        _ => 0,
                    })
                    .Select(Filter).ToArray();
                return (list, c) => parts.Aggregate(list, (current, part) => part(current, c));
            }
            case "TCardConditionalOr":
            {
                var parts = e.GetProperty("Conditions").EnumerateArray().Select(Filter).ToArray();
                return (list, c) =>
                {
                    var union = parts.SelectMany(part => part(list, c)).ToHashSet();
                    return list.Where(union.Contains).ToList();
                };
            }
            case "TCardConditionalAttribute":
            {
                var attribute = Attr.Id(Text(e, "Attribute"));
                var op = Text(e, "ComparisonOperator");
                var json = e.GetProperty("ComparisonValue");
                if (Type(json) == "TReferenceValueCardAttribute" && Missing(json, "Target", out _))
                {
                    var other = Attr.Id(Text(json, "AttributeType"));
                    var modify = Modify(json);
                    return Where((x, c) => x.Has[attribute] && Compare(op, x.V[attribute], modify(x.V[other], c)));
                }
                var value = Value(json);
                return Where((x, c) => x.Has[attribute] && Compare(op, x.V[attribute], value(c)));
            }
            case "TCardConditionalAttributeHighest":
            {
                var attribute = Attr.Id(Text(e, "AttributeType"));
                return (list, _) => list.Where(x => x.Has[attribute] && x.V[attribute] > 0)
                    .OrderByDescending(x => x.V[attribute]).Take(1).ToList();
            }
            case "TCardConditionalAttributeLowest":
            {
                var attribute = Attr.Id(Text(e, "AttributeType"));
                return (list, _) => list.Where(x => x.Has[attribute]).OrderBy(x => x.V[attribute]).Take(1).ToList();
            }
            case "TCardConditionalTag":
            {
                var match = ListTest(e, "Tags");
                return Where((x, _) => match(x.Tags));
            }
            case "TCardConditionalHiddenTag":
            {
                var match = ListTest(e, "Tags");
                return Where((x, _) => match(x.HiddenTags));
            }
            case "TCardConditionalHero":
            {
                var match = ListTest(e, "Heroes");
                return Where((x, _) => match(x.Heroes));
            }
            case "TCardConditionalPlayerHero":
            {
                var same = Flag(e, "IsSameAsPlayerHero");
                return Where((x, c) => x.Heroes.Contains(c.Self.Owner.Hero) == same);
            }
            case "TCardConditionalSize":
            {
                var sizes = Strings(e, "Sizes");
                return Where((x, _) => sizes.Contains(x.Data.Size) != not);
            }
            case "TCardConditionalSizeLargest":
                return (list, _) => list.Where(x => x.Width == list.Max(y => y.Width)).ToList();
            case "TCardConditionalSizeSmallest":
                return (list, _) => list.Where(x => x.Width == list.Min(y => y.Width)).ToList();
            case "TCardConditionalTier":
            {
                var tiers = Strings(e, "Tiers");
                return Where((x, _) => tiers.Contains(x.Data.Tier) != not);
            }
            case "TCardConditionalState":
            {
                var alive = Strings(e, "States").Contains("Alive");
                var any = Text(e, "Operator") == "Any";
                return Where((x, _) => (alive == x.Alive) == any);
            }
            case "TCardConditionalId":
            {
                var id = Text(e, "Id").ToLowerInvariant();
                return Where((x, _) => (x.Data.Template == id) != not);
            }
            case "TCardConditionalType":
            {
                var wanted = Text(e, "CardType");
                return Where((x, _) => (x.Data.Type == wanted) != not);
            }
            case "TCardConditionalEnchantmentEligible":
            {
                // 그 카드 정의에 이 인챈트가 있으면 붙일 수 있다(카드 정의 기준, 기록 대조 없음).
                var wanted = Text(e, "Enchantment");
                return Where((x, _) => engine.HasEnchantment(x, wanted) != not);
            }
            case "TCardConditionalHasEnchantment":
            {
                var wanted = Missing(e, "Enchantment", out var v) ? null : v.GetString();
                return Where((x, _) => (x.Enchant == wanted) != not);
            }
            case "TCardConditionalTriggerSource":
                return Where((x, c) => (c.Event?.Source == x) != not);
            case "TCardConditionalTriggerEffectOwner":
            {
                var same = Text(e, "OwnerComparison") == "SameOwner";
                return Where((_, c) => (c.Event?.Source?.Owner == c.Self.Owner) == same);
            }
            case "TCardConditionalCanCrit":
                return Where((x, _) => x.CanCrit != not);
            default:
                return (_, _) => throw new UnsupportedEffectException($"조건 {type}");
        }
    }

    // ---- 플레이어 대상과 조건 ----

    public PlayerTarget Players(JsonElement e)
    {
        var type = Type(e);
        var mode = e.TryGetProperty("TargetMode", out var m) ? m.GetString() : null;
        PlayerTarget source = (type, mode) switch
        {
            ("TTargetPlayerRelative" or "TTargetPlayer", "Self") => c => [c.Self.Owner],
            ("TTargetPlayerRelative" or "TTargetPlayer", "Opponent") => c => [c.Self.Owner.Foe],
            ("TTargetPlayer", "Both") => _ => [engine.Player, engine.Opponent],
            ("TTargetPlayerAbsolute", "Player") or ("TTargetPlayer", "AbsolutePlayer") => _ => [engine.Player],
            ("TTargetPlayerAbsolute", "Encounter") => _ => [engine.Opponent],
            _ => _ => throw new UnsupportedEffectException($"플레이어 대상 {type}/{mode}"),
        };
        if (Missing(e, "Conditions", out var conditions))
            return source;
        var test = PlayerCondition(conditions);
        return c => source(c).Where(p => test(p, c)).ToList();
    }

    private Func<Player, Context, bool> PlayerCondition(JsonElement e)
    {
        switch (Type(e))
        {
            case "TPlayerConditionalAttribute":
                var attribute = Attr.Id(Text(e, "Attribute"));
                var op = Text(e, "ComparisonOperator");
                var value = Value(e.GetProperty("ComparisonValue"));
                return (p, c) => Compare(op, p.V[attribute], value(c));
            case "TPlayerConditionalAnd":
                var all = e.GetProperty("Conditions").EnumerateArray().Select(PlayerCondition).ToArray();
                return (p, c) => all.All(x => x(p, c));
            case "TPlayerConditionalOr":
                var any = e.GetProperty("Conditions").EnumerateArray().Select(PlayerCondition).ToArray();
                return (p, c) => any.Any(x => x(p, c));
            case var type:
                return (_, _) => throw new UnsupportedEffectException($"플레이어 조건 {type}");
        }
    }

    // ---- 전제 조건 ----

    public Condition Prerequisites(JsonElement effect)
    {
        if (Missing(effect, "Prerequisites", out var list))
            return _ => true;
        var parts = list.EnumerateArray().Select(Prerequisite).ToArray();
        return c => parts.All(p => p(c));
    }

    private Condition Prerequisite(JsonElement e)
    {
        switch (Type(e))
        {
            case "TPrerequisiteCardCount":
                var cards = AllCards(e.GetProperty("Subject"));
                var op = Text(e, "Comparison");
                var amount = e.GetProperty("Amount").GetInt32();
                return c => Compare(op, cards(c).Count, amount);
            case "TPrerequisiteCardAttributeComparator":
            {
                // 대상 카드마다 속성 Attribute와 AttributeOther를 비교한다(대상이 여럿이면 모두 만족해야 한다).
                var subjects = AllCards(e.GetProperty("Subject"));
                var left = Attr.Id(Text(e, "Attribute"));
                var right = Attr.Id(Text(e, "AttributeOther"));
                var comparison = Text(e, "Comparison");
                return c => subjects(c) is { Count: > 0 } list && list.All(x => Compare(comparison, x.V[left], x.V[right]));
            }
            case "TPrerequisitePlayer":
                var players = Players(e.GetProperty("Subject"));
                return c => players(c).Count > 0;
            case "TPrerequisiteRun":
                return RunCondition(e.GetProperty("Conditions"));
            case var type:
                return _ => throw new UnsupportedEffectException($"전제 {type}");
        }
    }

    private Condition RunCondition(JsonElement e)
    {
        switch (Type(e))
        {
            case "TRunConditionalSandstorm":
                var active = Flag(e, "IsActive");
                return _ => engine.SandstormActive == active;
            case "TRunConditionalCurrentDay":
                var op = Text(e, "ComparisonOperator");
                var day = e.GetProperty("CurrentDay").GetInt32();
                return _ => Compare(op, engine.Day, day);
            case "TRunConditionalCurrentEncounter":
            {
                // 전투 중 「지금 만남」은 그 전투다. 정의에 나오는 조건은 상인(Merchant 태그)과 상인·사건 만남 카드 id뿐이라
                // 전투 중에는 거짓으로 본다. 다른 모양의 조건은 계산 불가로 둔다.
                var notCombat = MerchantOnly(e.GetProperty("Conditions"));
                var negate = !Missing(e, "IsNot", out var n) && n.GetBoolean();
                return _ => notCombat ? negate : throw new UnsupportedEffectException("판 조건 TRunConditionalCurrentEncounter");
            }
            case "TRunConditionalPlayerHero":
                var heroes = Strings(e, "Heroes");
                return _ => heroes.Contains(engine.Player.Hero);
            case var type:
                return _ => throw new UnsupportedEffectException($"판 조건 {type}");
        }
    }

    /// <summary>조건이 「상인 태그」 또는 전투가 아닌 만남 카드 id로만 되어 있고 IsNot이 없으면 true.</summary>
    private bool MerchantOnly(JsonElement c)
    {
        if (!Missing(c, "IsNot", out var n) && n.GetBoolean())
            return false;
        return Type(c) switch
        {
            "TCardConditionalOr" => c.GetProperty("Conditions").EnumerateArray().All(MerchantOnly),
            "TCardConditionalTag" => Strings(c, "Tags").All(t => t == "Merchant"),
            "TCardConditionalId" => !Missing(c, "Id", out var id) && engine.CardType(id.GetString()!) == "EventEncounter",
            _ => false,
        };
    }

    // ---- 발동 조건 ----

    /// <summary>전투 밖에서만 일어나는 발동 조건. 이 효과는 전투 계산에서 뺀다.</summary>
    private static readonly HashSet<string> OutsideCombat =
    [
        "TTriggerOnCardPurchased", "TTriggerOnCardSold", "TTriggerOnBeforeCardSold", "TTriggerOnCardSelected",
        "TTriggerOnDayStarted", "TTriggerOnHourStarted", "TTriggerOnFightEnded", "TTriggerOnBeforeFightStarted",
        "TTriggerOnEncounterCardsDealt", "TTriggerOnEncounterSelected", "TTriggerOnEncounterEntered",
        "TTriggerOnEncounterExited", "TTriggerOnPlayerLeveledUp", "TTriggerOnRunStarted", "TTriggerOnRunCompleted",
    ];

    /// <summary>엔진이 실제로 내는 이벤트.</summary>
    private static readonly HashSet<string> Raised =
    [
        "BeforeItemUsed", "ItemUsed", "CardFired", "CardCritted", "CardAttributeChanged", "CardEnchanted",
        "CardPerformedDamage", "CardPerformedHeal", "CardPerformedOverHeal", "CardPerformedShield", "CardPerformedBurn",
        "CardPerformedPoison", "CardPerformedRegen", "CardPerformedRage", "CardPerformedTempo", "CardPerformedHaste",
        "CardPerformedSlow", "CardPerformedFreeze", "CardPerformedCharge", "CardPerformedReload", "CardHasted",
        "CardSlowed", "CardFrozen", "CardCharged", "CardReloaded", "CardStartedFlying", "CardStoppedFlying",
        "CardPerformedDestruction", "CardDisabled", "CardPerformedRepair", "CardRepaired", "BeforeCardDestroyed",
        "FightStarted", "PlayerAttributeChanged", "PlayerEnraged", "PlayerEnrageEnded", "PlayerDied", "Sandstorm",
        "PlayerDamaged",
    ];

    /// <summary>원인이 되는 효과(파괴·변신·강화 등)가 나오면 그 효과에서 먼저 「계산 불가」가 되는 이벤트.</summary>
    private static readonly HashSet<string> CausedByUnsupported =
    [
        "CardUpgraded", "CardTransformed", "CardAfterTransform", "CardQuestCompleted",
    ];

    public (HashSet<string> Kinds, Func<Context, GameEvent, bool> Matches)? Trigger(JsonElement e)
    {
        var type = Type(e);
        if (OutsideCombat.Contains(type))
            return null;
        if (type == "TTriggerOr")
        {
            var parts = e.GetProperty("Triggers").EnumerateArray().Select(Trigger).OfType<(HashSet<string> Kinds, Func<Context, GameEvent, bool> Matches)>().ToList();
            return parts.Count == 0
                ? null
                : (parts.SelectMany(p => p.Kinds).ToHashSet(),
                    (c, ev) => parts.Any(p => p.Kinds.Contains(ev.Kind) && p.Matches(c, ev)));
        }
        var kind = type["TTriggerOn".Length..];
        // 정의에 두 이름이 섞여 있다. 같은 「날기 시작할 때」로 본다(카드 정의만 보고 정함).
        if (kind == "CardStartsFlying")
            kind = "CardStartedFlying";
        if (!Raised.Contains(kind) && !CausedByUnsupported.Contains(kind))
            throw new UnsupportedEffectException($"발동 {type}");
        HashSet<string> kinds = [kind];
        // 기록한 전투는 모두 플레이어끼리의 전투(battles.combat_kind = PVPCombat)다. 몬스터 전투에서만 나는 발동은 걸지 않는다.
        if (!Missing(e, "CombatType", out var combat) && combat.GetString() != "PVP")
            return (kinds, (_, _) => false);
        if (kind == "CardFired")
            return (kinds, (c, ev) => ev.Source == c.Self);
        if (kind is "FightStarted" or "Sandstorm")
            return (kinds, (_, _) => true);
        if (Missing(e, "Subject", out var subject))
            return (kinds, (_, _) => throw new UnsupportedEffectException($"발동 {type}"));
        var change = Missing(e, "ChangeType", out var ct) ? "Any" : ct.GetString();
        bool Changed(double delta) => change switch { "Gain" => delta > 0, "Loss" => delta < 0, _ => true };
        if (kind == "PlayerDamaged")
        {
            // 직접 피해(카드 피해·모래폭풍)를 받았을 때. 화상·독 틱은 넣지 않았다(카드 정의만, 미확인).
            if (!Missing(e, "Source", out _))
                return (kinds, (_, _) => throw new UnsupportedEffectException($"발동 {type}(피해 출처)"));
            var damaged = Players(subject);
            var op = Missing(e, "ComparisonOperator", out var o) ? "GreaterThan" : o.GetString()!;
            var threshold = Missing(e, "ComparisonAmount", out var t) ? 0 : t.GetDouble();
            return (kinds, (c, ev) => ev.Player != null && damaged(c).Contains(ev.Player) && Compare(op, ev.Delta, threshold));
        }
        if (Type(subject).StartsWith("TTargetPlayer"))
        {
            var players = Players(subject);
            var attribute = Missing(e, "AttributeType", out var a) ? -1 : Attr.Id(a.GetString()!);
            return (kinds, (c, ev) => (attribute < 0 || ev.Attribute == attribute) && Changed(ev.Delta)
                && ev.Player != null && players(c).Contains(ev.Player));
        }
        if (kind == "CardAttributeChanged" && !(Missing(e, "PreviousValue", out _) && Missing(e, "CurrentValue", out _)))
            return (kinds, (_, _) => throw new UnsupportedEffectException($"발동 {type}(값 비교)"));
        var cards = AllCards(subject);
        CardTarget? targetCards = null;
        PlayerTarget? targetPlayers = null;
        if (!Missing(e, "Target", out var target))
        {
            if (Type(target).StartsWith("TTargetPlayer"))
                targetPlayers = Players(target);
            else
                targetCards = AllCards(target);
        }
        var changed = Missing(e, "AttributeChanged", out var ac) ? -1 : Attr.Id(ac.GetString()!);
        return (kinds, (c, ev) =>
            ev.Source != null
            && (changed < 0 || ev.Attribute == changed) && Changed(ev.Delta)
            && cards(c).Contains(ev.Source)
            && (targetCards == null || targetCards(c).Intersect(ev.TargetCards).Any())
            && (targetPlayers == null || (ev.Player != null && targetPlayers(c).Contains(ev.Player))));
    }
}
