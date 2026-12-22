#nullable enable

using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>Run facts a merchant's group prerequisites can ask about.</summary>
public sealed record MerchantState(
    string Hero,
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
/// Works out what a merchant can offer from the card data (the cards table's JSON): its spawn groups
/// with prerequisites applied, each group's item cards and the tiers they can come at. Any rule it
/// does not know makes the merchant Unknown rather than a guess. Checked against recorded shops:
/// 854 of 854 offered cards were inside the worked-out list.
/// </summary>
public sealed class MerchantPool
{
    private static readonly string[] TierNames = { "Bronze", "Silver", "Gold", "Diamond" };
    private readonly IReadOnlyDictionary<Guid, JObject> _cards;
    private readonly Dictionary<Guid, JObject> _items;

    private readonly JObject? _standardPrices;

    /// <param name="cards">Every card of the data file by id.</param>
    /// <param name="standardPrices">The game mode's StandardPrices (ItemBuyPrices by size and tier).</param>
    public MerchantPool(IReadOnlyDictionary<Guid, JObject> cards, JObject? standardPrices = null)
    {
        _cards = cards;
        _standardPrices = standardPrices;
        _items = cards
            .Where(pair => (string?)pair.Value["$type"] == "TCardItem" && (string?)pair.Value["SpawningEligibility"] == "Always")
            .ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    // Enchanters and upgraders pick among the player's own items: not a shop.
    private sealed class NotShopRule : Exception { }

    private sealed class UnknownRule : Exception
    {
        public UnknownRule(string rule)
            : base(rule) { }
    }

    public static int TierIndex(string? name) => Array.IndexOf(TierNames, name);

    /// <summary>The tiers a card can be offered at: its listed tiers from its starting tier up.</summary>
    public static int[] Tiers(JObject card)
    {
        var start = Math.Max(0, TierIndex((string?)card["StartingTier"]));
        return (card["Tiers"] as JObject)?.Properties().Select(p => TierIndex(p.Name)).Where(t => t >= start).OrderBy(t => t).ToArray()
            ?? Array.Empty<int>();
    }

    /// <summary>A card attribute at a tier, inherited from lower tiers when not set there.</summary>
    public static int? Attribute(JObject card, int tier, string name)
    {
        int? value = null;
        for (var t = 0; t <= tier && t < TierNames.Length; t++)
            if (card["Tiers"]?[TierNames[t]]?["Attributes"]?[name] is { Type: JTokenType.Integer or JTokenType.Float } v)
                value = (int)(double)v;
        return value;
    }

    /// <summary>The card's own BuyPrice where it sets one, else the game mode's standard price.</summary>
    public int? BuyPrice(Guid card, int tier)
    {
        if (!_items.TryGetValue(card, out var item) || tier < 0 || tier >= TierNames.Length)
            return null;
        return Attribute(item, tier, "BuyPrice")
            ?? (_standardPrices?["ItemBuyPrices"]?[(string?)item["Size"] ?? ""]?[TierNames[tier]] is { Type: JTokenType.Integer or JTokenType.Float } v ? (int)(double)v : null);
    }

    public MerchantPoolResult Resolve(Guid merchant, MerchantState state)
    {
        if (!_cards.TryGetValue(merchant, out var card) || card["SelectionContext"]?["SpawnContext"] is not JObject context)
            return new MerchantPoolResult(MerchantPoolKind.NotShop, Array.Empty<MerchantGroup>());
        try
        {
            if ((string?)context["$type"] != "TSpawnContextQuery")
                throw new UnknownRule((string?)context["$type"] ?? "context");
            var groups = new List<MerchantGroup>();
            var anyItem = false;
            foreach (var group in context["Groups"]?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
            {
                if (!(group["Prerequisites"]?.OfType<JObject>() ?? Enumerable.Empty<JObject>()).All(p => Prerequisite(p, state)))
                    continue;
                var behaviors = group["Behaviors"]?.OfType<JObject>().Select(b => (string?)b["$type"]).ToArray() ?? Array.Empty<string?>();
                if (behaviors.Contains("TSpawnBehaviorTier"))
                    throw new UnknownRule("TSpawnBehaviorTier");
                var ignoreHero = behaviors.Contains("TSpawnBehaviorIgnoreHero");
                var ids = new HashSet<Guid>();
                foreach (var filter in group["Filters"]?.OfType<JObject>() ?? Enumerable.Empty<JObject>())
                {
                    switch ((string?)filter["$type"])
                    {
                        case "TSpawnFilterIdList":
                            foreach (var id in filter["Ids"]?.Values<string>() ?? Enumerable.Empty<string>())
                                if (Guid.TryParse(id, out var guid) && _items.ContainsKey(guid))
                                    ids.Add(guid);
                            break;
                        case "TSpawnFilterQuery":
                            if (filter["Constraints"] is not JObject constraints)
                                throw new UnknownRule("query");
                            if (!Mentions(constraints, "Item"))
                                break;
                            anyItem = true;
                            foreach (var pair in _items)
                                if ((ignoreHero || Has(pair.Value["Heroes"], state.Hero)) && Matches(constraints, pair.Value))
                                    ids.Add(pair.Key);
                            break;
                        case "TSpawnFilterUpgrade":
                            throw new NotShopRule();
                        default:
                            throw new UnknownRule((string?)filter["$type"] ?? "filter");
                    }
                }
                anyItem |= ids.Count > 0;
                var weight = (double?)group["RandomWeight"] ?? 0;
                groups.Add(new MerchantGroup(weight, ids.Select(id => new MerchantCard(id, Tiers(_items[id])) { StartTier = Math.Max(0, TierIndex((string?)_items[id]["StartingTier"])) }).ToArray()));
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

    private static bool Has(JToken? list, string? value) =>
        value != null && (list?.Values<string>().Contains(value) ?? false);

    private static bool Overlaps(JToken? list, JToken? wanted) =>
        (list?.Values<string>() ?? Enumerable.Empty<string>()).Intersect(wanted?.Values<string>() ?? Enumerable.Empty<string>()).Any();

    private static bool Mentions(JObject constraint, string type) =>
        (string?)constraint["$type"] switch
        {
            "ConstraintCardType" => Has(constraint["Types"], type) != ((bool?)constraint["IsNot"] ?? false),
            "ConstraintAnd" => constraint["Constraints"]!.OfType<JObject>().Where(c => (string?)c["$type"] == "ConstraintCardType").All(c => Mentions(c, type)),
            "ConstraintOr" => constraint["Constraints"]!.OfType<JObject>().Any(c => Mentions(c, type)),
            _ => true,
        };

    private static bool Matches(JObject constraint, JObject card)
    {
        var not = (bool?)constraint["IsNot"] ?? false;
        bool result = (string?)constraint["$type"] switch
        {
            "ConstraintAnd" => constraint["Constraints"]!.OfType<JObject>().All(c => Matches(c, card)),
            "ConstraintOr" => constraint["Constraints"]!.OfType<JObject>().Any(c => Matches(c, card)),
            "ConstraintCardType" => Has(constraint["Types"], "Item"),
            "ConstraintSize" => Has(constraint["Sizes"], (string?)card["Size"]),
            "ConstraintHero" => Overlaps(card["Heroes"], constraint["Heroes"]),
            "ConstraintTag" => Overlaps(card["Tags"], constraint["Tags"]),
            "ConstraintHiddenTag" => Overlaps(card["HiddenTags"], constraint["Tags"] ?? constraint["HiddenTags"]),
            "ConstraintEnchantmentEligible" => throw new NotShopRule(),
            var other => throw new UnknownRule(other ?? "constraint"),
        };
        return result != not;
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
        _cards.TryGetValue(id, out var card);
        var not = (bool?)condition["IsNot"] ?? false;
        JToken? Tags() => condition["Tags"] ?? (condition["Tag"] is { } one ? new JArray(one) : null);
        bool result = (string?)condition["$type"] switch
        {
            "TCardConditionalId" => Guid.TryParse((string?)condition["Id"], out var want) && want == id,
            "TCardConditionalHiddenTag" => Overlaps(card?["HiddenTags"], Tags()),
            "TCardConditionalTag" => Overlaps(card?["Tags"], Tags()),
            "TCardConditionalOr" => condition["Conditions"]!.OfType<JObject>().Any(c => Condition(c, id)),
            var other => throw new UnknownRule(other ?? "condition"),
        };
        return result != not;
    }

    private bool Prerequisite(JObject prerequisite, MerchantState state)
    {
        switch ((string?)prerequisite["$type"])
        {
            case "TPrerequisiteRun":
                var run = prerequisite["Conditions"] as JObject;
                if ((string?)run?["$type"] != "TRunConditionalCurrentDay")
                    throw new UnknownRule((string?)run?["$type"] ?? "run");
                return Compare((string?)run!["ComparisonOperator"], state.Day, (int?)run["CurrentDay"] ?? 0);
            case "TPrerequisiteCardCount":
                var subject = prerequisite["Subject"] as JObject;
                var section = (string?)subject?["TargetSection"];
                var ids = section switch
                {
                    "SelfSkills" => state.Skills,
                    "AbsolutePlayerHandAndStash" => state.Items,
                    _ => throw new UnknownRule("section " + section),
                };
                var conditions = subject!["Conditions"] as JObject;
                var count = conditions == null ? ids.Count : ids.Count(id => Condition(conditions, id));
                return Compare((string?)prerequisite["Comparison"], count, (int?)prerequisite["Amount"] ?? 0);
            default:
                throw new UnknownRule((string?)prerequisite["$type"] ?? "prerequisite");
        }
    }
}
