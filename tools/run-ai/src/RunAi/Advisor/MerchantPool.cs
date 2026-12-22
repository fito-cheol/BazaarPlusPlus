#nullable enable

using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>Run facts a merchant's group prerequisites can ask about.</summary>
/// <param name="Heroes">Every name the hero goes by in card data (e.g. "TheDragons" and "Hero8").</param>
/// <param name="Day">The day the prerequisites are checked for.</param>
/// <param name="Skills">The player's skill template ids.</param>
/// <param name="Items">The player's board and stash item template ids.</param>
public sealed record MerchantState(
    IReadOnlyCollection<string> Heroes,
    int Day,
    IReadOnlyCollection<Guid> Skills,
    IReadOnlyCollection<Guid> Items
);

public enum MerchantPoolKind
{
    /// <summary>The encounter does not sell items.</summary>
    NotShop,

    /// <summary>A shop whose offer cannot be worked out (an unsupported rule): no odds.</summary>
    Unknown,

    Shop,
}

public sealed record MerchantPoolResult(MerchantPoolKind Kind, IReadOnlyList<MerchantGroup> Groups, string? Reason = null);

/// <summary>
/// Works out what a merchant can offer from the card data: its spawn groups with prerequisites
/// applied, each group's item cards and the tiers they can come at. Any rule it does not know makes
/// the merchant Unknown rather than a guess. Cards are read one at a time (<see cref="Add"/>) and
/// only the few facts it needs are kept, so the full card JSON is never held. JSON nulls are
/// treated as missing everywhere. Checked against recorded shops: 854 of 854 offered cards were
/// inside the worked-out list.
/// </summary>
public sealed class MerchantPool
{
    private static readonly string[] TierNames = { "Bronze", "Silver", "Gold", "Diamond" };

    private sealed record Item(string? Size, string[] Heroes, string[] Tags, string[] HiddenTags, int StartTier, int[] Tiers, int?[] OwnPrice);

    private readonly Dictionary<Guid, Item> _items = new();
    private readonly Dictionary<Guid, (string[] Tags, string[] HiddenTags)> _tags = new();
    private readonly Dictionary<Guid, JObject> _contexts = new();
    // run-ai: c674e08c NextShopOdds needs only the encounter's shown-card Limit, not the full EncounterFacts of the mod.
    private readonly Dictionary<Guid, EncounterLimit> _encounters = new();
    private readonly Dictionary<string, string> _strings = new(StringComparer.Ordinal);
    private readonly int?[,] _standard = new int?[3, 4];

    /// <param name="standardPrices">The game mode's StandardPrices (ItemBuyPrices by size and tier).</param>
    public MerchantPool(JToken? standardPrices = null)
    {
        var sizes = new[] { "Small", "Medium", "Large" };
        for (var s = 0; s < 3; s++)
            for (var t = 0; t < 4; t++)
                _standard[s, t] = Int(Child(Child(Child(standardPrices, "ItemBuyPrices"), sizes[s]), TierNames[t]));
    }

    /// <summary>Builds a pool from parsed cards (tests and tools).</summary>
    public MerchantPool(IReadOnlyDictionary<Guid, JObject> cards, JToken? standardPrices = null)
        : this(standardPrices)
    {
        foreach (var pair in cards)
            Add(pair.Key, pair.Value);
    }

    public int ItemCount => _items.Count;

    public int MerchantCount => _contexts.Count;

    /// <summary>Null-safe child access: a JSON null is a JValue, not a C# null, and counts as missing.</summary>
    public static JToken? Child(JToken? token, string key) =>
        token is JObject o && o.TryGetValue(key, out var v) && v.Type != JTokenType.Null ? v : null;

    private static string? Str(JToken? token) => token is JValue { Type: JTokenType.String } v ? (string?)v : null;

    private static int? Int(JToken? token) =>
        token is JValue { Type: JTokenType.Integer or JTokenType.Float } v ? (int)Convert.ToDouble(v.Value, System.Globalization.CultureInfo.InvariantCulture) : null;

    private static double? Num(JToken? token) =>
        token is JValue { Type: JTokenType.Integer or JTokenType.Float } v ? Convert.ToDouble(v.Value, System.Globalization.CultureInfo.InvariantCulture) : null;

    private static bool Bool(JToken? token) => token is JValue { Type: JTokenType.Boolean } v && (bool)v;

    private static IEnumerable<JObject> Objects(JToken? token) => token is JArray a ? a.OfType<JObject>() : Enumerable.Empty<JObject>();

    private static IEnumerable<string> Strings(JToken? token) =>
        token is JArray a ? a.OfType<JValue>().Where(v => v.Type == JTokenType.String).Select(v => (string)v!) : Enumerable.Empty<string>();

    private string[] Interned(JToken? token) => Strings(token).Select(s => _strings.TryGetValue(s, out var x) ? x : _strings[s] = s).ToArray();

    public static int TierIndex(string? name) => Array.IndexOf(TierNames, name);

    private static void StripNulls(JContainer token)
    {
        foreach (var property in token.DescendantsAndSelf().OfType<JProperty>().Where(p => p.Value.Type == JTokenType.Null).ToList())
            property.Remove();
    }

    /// <summary>Keeps what the pools need from one card, then lets the JSON go.</summary>
    public void Add(Guid id, JObject card)
    {
        _tags[id] = (Interned(Child(card, "Tags")), Interned(Child(card, "HiddenTags")));
        if (Str(Child(card, "$type")) == "TCardItem" && Str(Child(card, "SpawningEligibility")) == "Always")
        {
            var start = Math.Max(0, TierIndex(Str(Child(card, "StartingTier"))));
            var tiers = Child(card, "Tiers") as JObject;
            var listed = tiers?.Properties().Where(p => p.Value.Type != JTokenType.Null).Select(p => TierIndex(p.Name)).Where(t => t >= start).OrderBy(t => t).ToArray()
                ?? Array.Empty<int>();
            var prices = new int?[4];
            int? price = null;
            for (var t = 0; t < 4; t++)
                prices[t] = price = Int(Child(Child(Child(tiers, TierNames[t]), "Attributes"), "BuyPrice")) ?? price;
            _items[id] = new Item(
                Str(Child(card, "Size")) is { } size ? string.Intern(size) : null,
                Interned(Child(card, "Heroes")),
                _tags[id].Tags,
                _tags[id].HiddenTags,
                start,
                listed,
                prices
            );
        }
        if (Str(Child(card, "$type")) is { } cardType && cardType.StartsWith("TCardEncounter", StringComparison.Ordinal))
            _encounters[id] = new EncounterLimit(Int(Child(Child(Child(Child(card, "SelectionContext"), "SpawnContext"), "Limit"), "Value")));
        if (Child(Child(card, "SelectionContext"), "SpawnContext") is JObject context)
        {
            var copy = (JObject)context.DeepClone();
            StripNulls(copy);
            _contexts[id] = copy;
        }
    }

    /// <summary>The encounter's shown-card Limit from the data (run-ai subset of the mod's EncounterFacts).</summary>
    public EncounterLimit? Encounter(Guid id) => _encounters.TryGetValue(id, out var facts) ? facts : null;

    /// <summary>The card's own BuyPrice where it sets one, else the game mode's standard price.</summary>
    public int? BuyPrice(Guid card, int tier)
    {
        if (!_items.TryGetValue(card, out var item) || tier < 0 || tier >= 4)
            return null;
        var size = item.Size switch
        {
            "Small" => 0,
            "Medium" => 1,
            "Large" => 2,
            _ => -1,
        };
        return item.OwnPrice[tier] ?? (size >= 0 ? _standard[size, tier] : null);
    }

    // Enchanters and upgraders pick among the player's own items: not a shop.
    private sealed class NotShopRule : Exception { }

    private sealed class UnknownRule : Exception
    {
        public UnknownRule(string rule)
            : base(rule) { }
    }

    public MerchantPoolResult Resolve(Guid merchant, MerchantState state)
    {
        if (!_contexts.TryGetValue(merchant, out var context))
            return new MerchantPoolResult(MerchantPoolKind.NotShop, Array.Empty<MerchantGroup>());
        try
        {
            if (Str(Child(context, "$type")) != "TSpawnContextQuery")
                throw new UnknownRule(Str(Child(context, "$type")) ?? "context");
            var groups = new List<MerchantGroup>();
            var anyItem = false;
            foreach (var group in Objects(Child(context, "Groups")))
            {
                if (!Objects(Child(group, "Prerequisites")).All(p => Prerequisite(p, state)))
                    continue;
                var behaviors = Objects(Child(group, "Behaviors")).Select(b => Str(Child(b, "$type"))).ToArray();
                if (behaviors.Contains("TSpawnBehaviorTier"))
                    throw new UnknownRule("TSpawnBehaviorTier");
                var ignoreHero = behaviors.Contains("TSpawnBehaviorIgnoreHero");
                var ids = new HashSet<Guid>();
                foreach (var filter in Objects(Child(group, "Filters")))
                {
                    switch (Str(Child(filter, "$type")))
                    {
                        case "TSpawnFilterIdList":
                            foreach (var id in Strings(Child(filter, "Ids")))
                                if (Guid.TryParse(id, out var guid) && _items.ContainsKey(guid))
                                    ids.Add(guid);
                            break;
                        case "TSpawnFilterQuery":
                            if (Child(filter, "Constraints") is not JObject constraints)
                                throw new UnknownRule("query");
                            if (!Mentions(constraints, "Item"))
                                break;
                            anyItem = true;
                            foreach (var pair in _items)
                                if ((ignoreHero || pair.Value.Heroes.Any(state.Heroes.Contains)) && Matches(constraints, pair.Value))
                                    ids.Add(pair.Key);
                            break;
                        case "TSpawnFilterUpgrade":
                            throw new NotShopRule();
                        default:
                            throw new UnknownRule(Str(Child(filter, "$type")) ?? "filter");
                    }
                }
                anyItem |= ids.Count > 0;
                groups.Add(new MerchantGroup(Num(Child(group, "RandomWeight")) ?? 0, ids.Select(id => new MerchantCard(id, _items[id].Tiers) { StartTier = _items[id].StartTier }).ToArray()));
            }
            if (!anyItem)
                return new MerchantPoolResult(MerchantPoolKind.NotShop, Array.Empty<MerchantGroup>());
            // No random weights: an event that lays out fixed choices in order, not a merchant.
            return groups.Sum(g => g.Weight) > 0
                ? new MerchantPoolResult(MerchantPoolKind.Shop, groups)
                : new MerchantPoolResult(MerchantPoolKind.NotShop, Array.Empty<MerchantGroup>());
        }
        catch (NotShopRule)
        {
            return new MerchantPoolResult(MerchantPoolKind.NotShop, Array.Empty<MerchantGroup>());
        }
        catch (UnknownRule rule)
        {
            return new MerchantPoolResult(MerchantPoolKind.Unknown, Array.Empty<MerchantGroup>(), rule.Message);
        }
    }

    private static bool Overlaps(IEnumerable<string> have, JToken? wanted) => Strings(wanted).Any(have.Contains);

    private static bool Mentions(JObject constraint, string type) =>
        Str(Child(constraint, "$type")) switch
        {
            "ConstraintCardType" => Strings(Child(constraint, "Types")).Contains(type) != Bool(Child(constraint, "IsNot")),
            "ConstraintAnd" => Objects(Child(constraint, "Constraints")).Where(c => Str(Child(c, "$type")) == "ConstraintCardType").All(c => Mentions(c, type)),
            "ConstraintOr" => Objects(Child(constraint, "Constraints")).Any(c => Mentions(c, type)),
            _ => true,
        };

    private static bool Matches(JObject constraint, Item card)
    {
        bool result = Str(Child(constraint, "$type")) switch
        {
            "ConstraintAnd" => Objects(Child(constraint, "Constraints")).All(c => Matches(c, card)),
            "ConstraintOr" => Objects(Child(constraint, "Constraints")).Any(c => Matches(c, card)),
            "ConstraintCardType" => Strings(Child(constraint, "Types")).Contains("Item"),
            "ConstraintSize" => card.Size != null && Strings(Child(constraint, "Sizes")).Contains(card.Size),
            "ConstraintHero" => Overlaps(card.Heroes, Child(constraint, "Heroes")),
            "ConstraintTag" => Overlaps(card.Tags, Child(constraint, "Tags")),
            "ConstraintHiddenTag" => Overlaps(card.HiddenTags, Child(constraint, "Tags") ?? Child(constraint, "HiddenTags")),
            "ConstraintEnchantmentEligible" => throw new NotShopRule(),
            var other => throw new UnknownRule(other ?? "constraint"),
        };
        return result != Bool(Child(constraint, "IsNot"));
    }

    private static bool Compare(string? op, int a, int b) =>
        op switch
        {
            "GreaterThanOrEqual" => a >= b,
            "GreaterThan" => a > b,
            "Equal" => a == b,
            "LessThan" => a < b,
            "LessThanOrEqual" => a <= b,
            var other => throw new UnknownRule(other ?? "comparison"),
        };

    private bool Condition(JObject condition, Guid id)
    {
        var tags = _tags.TryGetValue(id, out var t) ? t : (Array.Empty<string>(), Array.Empty<string>());
        JToken? Wanted() => Child(condition, "Tags") ?? (Child(condition, "Tag") is { } one ? new JArray(one) : null);
        bool result = Str(Child(condition, "$type")) switch
        {
            "TCardConditionalId" => Guid.TryParse(Str(Child(condition, "Id")), out var want) && want == id,
            "TCardConditionalHiddenTag" => Overlaps(tags.Item2, Wanted()),
            "TCardConditionalTag" => Overlaps(tags.Item1, Wanted()),
            "TCardConditionalOr" => Objects(Child(condition, "Conditions")).Any(c => Condition(c, id)),
            var other => throw new UnknownRule(other ?? "condition"),
        };
        return result != Bool(Child(condition, "IsNot"));
    }

    private bool Prerequisite(JObject prerequisite, MerchantState state)
    {
        switch (Str(Child(prerequisite, "$type")))
        {
            case "TPrerequisiteRun":
                var run = Child(prerequisite, "Conditions") as JObject;
                if (Str(Child(run, "$type")) != "TRunConditionalCurrentDay")
                    throw new UnknownRule(Str(Child(run, "$type")) ?? "run");
                return Compare(Str(Child(run, "ComparisonOperator")), state.Day, Int(Child(run, "CurrentDay")) ?? 0);
            case "TPrerequisiteCardCount":
                var subject = Child(prerequisite, "Subject");
                var section = Str(Child(subject, "TargetSection"));
                var ids = section switch
                {
                    "SelfSkills" => state.Skills,
                    "AbsolutePlayerHandAndStash" => state.Items,
                    _ => throw new UnknownRule("section " + section),
                };
                var count = Child(subject, "Conditions") is JObject conditions ? ids.Count(id => Condition(conditions, id)) : ids.Count;
                return Compare(Str(Child(prerequisite, "Comparison")), count, Int(Child(prerequisite, "Amount")) ?? 0);
            default:
                throw new UnknownRule(Str(Child(prerequisite, "$type")) ?? "prerequisite");
        }
    }
}

/// <summary>run-ai subset of the mod's EncounterFacts: only the shown-card Limit.</summary>
public sealed record EncounterLimit(int? Limit);
