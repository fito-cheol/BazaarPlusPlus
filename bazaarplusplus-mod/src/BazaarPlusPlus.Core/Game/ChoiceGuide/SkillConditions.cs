using System.Globalization;
using BazaarPlusPlus.Localization;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.ChoiceGuide;

public enum SkillConditionKind
{
    /// <summary>The skill asks for a kind of item (Toy, Large, Burn...).</summary>
    Condition,

    /// <summary>All the player's items, or no item at all.</summary>
    None,

    /// <summary>A condition only known in combat (crit chance, enchantment, highest value...).</summary>
    Unreadable,
}

/// <summary>What a skill asks of the player's items. Partial: some of its conditions could not be read.</summary>
public sealed record SkillCondition(SkillConditionKind Kind, bool Partial, IReadOnlyCollection<Guid> Fits);

/// <summary>
/// Reads which item cards a skill points at, from the skill's own data (same rules as
/// tools/skill-fit/skill_fit.py, checked against it): the trigger subject first ("when you use a Toy"),
/// then the counted kind ("for each Food you have"), else effect targets and prerequisites.
/// Prerequisites that need none of a card and triggers on "non-X" items are left out; "has a cooldown"
/// alone counts as no condition. Display only: nothing here is about combat results.
/// </summary>
public sealed class SkillConditions
{
    private static readonly HashSet<string> OwnSections = new() { "SelfHand", "SelfHandAndStash", "SelfBoard", "AbsolutePlayerHandAndStash" };
    private static readonly HashSet<string> TargetTypes = new() { "TTargetCardSection", "TTargetCardRandom", "TTargetCardXMost", "TTargetCardPositional" };

    // Numbers only, copied out of the card data: holding a JObject child would keep the whole card alive.
    private sealed record ItemFacts(HashSet<string> Tags, HashSet<string> Hidden, string? Size, string[] Heroes, Dictionary<string, double>[] Attributes)
    {
        public bool HasCooldown => Attributes.Any(a => a.TryGetValue("CooldownMax", out var v) && v > 0);
    }

    private readonly Dictionary<Guid, ItemFacts> _items = new();
    private readonly Dictionary<Guid, string> _skills = new();
    private readonly Dictionary<Guid, string> _itemRules = new();
    private readonly HashSet<Guid> _speedOnly = new();
    private readonly Dictionary<Guid, SkillCondition> _itemCache = new();
    private readonly Dictionary<Guid, SkillCondition> _cache = new();
    private readonly object _lock = new();

    private sealed class Unreadable : Exception
    {
        public Unreadable(string what)
            : base(what) { }
    }

    public void Add(Guid id, JObject card)
    {
        switch ((string?)card["$type"])
        {
            case "TCardItem":
                _items[id] = new ItemFacts(
                    new HashSet<string>(Strings(card["Tags"])),
                    new HashSet<string>(Strings(card["HiddenTags"])),
                    (string?)card["Size"],
                    Strings(card["Heroes"]).ToArray(),
                    (card["Tiers"] as JObject)?.Properties()
                        .Select(p => (p.Value as JObject)?["Attributes"] as JObject)
                        .Where(a => a != null)
                        .Select(a => a!.Properties().Where(x => x.Value.Type is JTokenType.Integer or JTokenType.Float).ToDictionary(x => x.Name, x => (double)x.Value))
                        .ToArray() ?? Array.Empty<Dictionary<string, double>>()
                );
                _itemRules[id] = new JObject { ["Abilities"] = card["Abilities"]?.DeepClone(), ["Auras"] = card["Auras"]?.DeepClone() }.ToString(Newtonsoft.Json.Formatting.None);
                // Haste and Charge do nothing to an item without a cooldown: such pairs are left out.
                var actions = new[] { card["Abilities"], card["Auras"] }.OfType<JObject>().SelectMany(o => o.Properties()).Select(p => (string?)p.Value["Action"]?["$type"]).Where(t => t != null).ToArray();
                if (actions.Length > 0 && actions.All(t => t is "TActionCardHaste" or "TActionCardCharge"))
                    _speedOnly.Add(id);
                break;
            case "TCardSkill":
                // Kept as text and parsed when first asked (a skill choice screen), not held as a tree.
                _skills[id] = new JObject { ["Abilities"] = card["Abilities"]?.DeepClone(), ["Auras"] = card["Auras"]?.DeepClone() }.ToString(Newtonsoft.Json.Formatting.None);
                break;
        }
    }

    public bool IsSkill(Guid id) => _skills.ContainsKey(id);

    public SkillCondition? Of(Guid skill)
    {
        lock (_lock)
        {
            if (_cache.TryGetValue(skill, out var known))
                return known;
            if (!_skills.TryGetValue(skill, out var data))
                return null;
            return _cache[skill] = Classify(JObject.Parse(data));
        }
    }

    /// <summary>
    /// Pairs among the given cards where one item's own condition names the other ("Beach Ball ↔ Coral"),
    /// each pair once, in the order given. Haste/Charge items are not paired with items without a cooldown.
    /// </summary>
    public IReadOnlyList<(Guid A, Guid B)> Pairs(IReadOnlyList<Guid> cards)
    {
        var pairs = new List<(Guid, Guid)>();
        var seen = new HashSet<(Guid, Guid)>();
        foreach (var a in cards.Distinct())
        {
            if (ItemCondition(a) is not { Kind: SkillConditionKind.Condition, Partial: false } c)
                continue;
            foreach (var b in cards.Distinct())
                if (b != a && c.Fits.Contains(b)
                    && (!_speedOnly.Contains(a) || _items.TryGetValue(b, out var bf) && bf.HasCooldown)
                    && !seen.Contains((b, a)) && seen.Add((a, b)))
                    pairs.Add((a, b));
        }
        return pairs;
    }

    private SkillCondition? ItemCondition(Guid item)
    {
        lock (_lock)
        {
            if (_itemCache.TryGetValue(item, out var known))
                return known;
            if (!_itemRules.TryGetValue(item, out var data))
                return null;
            return _itemCache[item] = Classify(JObject.Parse(data));
        }
    }

    /// <summary>
    /// Screen text for a skill choice: "n of my cards" (with the board count when stash cards also fit:
    /// only the board fights), "no condition" or "condition unreadable".
    /// </summary>
    public string? Fact(Guid skill, IReadOnlyCollection<Guid> board, IReadOnlyCollection<Guid> stash) =>
        Of(skill) switch
        {
            null => null,
            { Kind: SkillConditionKind.None } => T("no condition", "조건 없음"),
            { Kind: SkillConditionKind.Unreadable } or { Partial: true } => T("condition unreadable", "조건 확인 못 함"),
            var c => Count(board.Count(c.Fits.Contains), stash.Count(c.Fits.Contains)),
        };

    private static string Count(int onBoard, int inStash) =>
        inStash == 0
            ? string.Format(CultureInfo.InvariantCulture, T("{0} of my cards", "내 카드 {0}장 해당"), onBoard)
            : string.Format(CultureInfo.InvariantCulture, T("{0} of my cards (board {1})", "내 카드 {0}장 해당(보드 {1})"), onBoard + inStash, onBoard);

    private static string T(string en, string ko) => L.Resolve(new LocalizedTextSet(en, en, null, en, en, ko, en));

    private SkillCondition Classify(JObject skill)
    {
        var sources = new List<(string Where, JObject? Cond)>();
        foreach (var key in new[] { "Abilities", "Auras" })
            if (skill[key] is JObject abilities)
                foreach (var ability in abilities.Properties())
                    Walk(ability.Value, "effect", sources);
        if (sources.Count == 0)
            return new SkillCondition(SkillConditionKind.None, false, Array.Empty<Guid>());
        sources = sources.Select(s => (s.Where, Cond: Generic(s.Cond) ? null : s.Cond)).Where(s => !(s.Where == "trigger" && Negative(s.Cond))).ToList();
        foreach (var first in new[] { "trigger", "count" })
            if (sources.Any(s => s.Where == first && s.Cond != null))
            {
                sources = sources.Where(s => s.Where == first).ToList();
                break;
            }
        var fits = new HashSet<Guid>();
        var unreadable = 0;
        var conditioned = false;
        foreach (var (_, cond) in sources)
        {
            if (cond == null)
                continue;
            conditioned = true;
            try
            {
                foreach (var item in _items)
                    if (Matches(cond, item.Value, item.Key))
                        fits.Add(item.Key);
            }
            catch (Unreadable)
            {
                unreadable++;
            }
        }
        if (!conditioned)
            return new SkillCondition(SkillConditionKind.None, false, Array.Empty<Guid>());
        if (unreadable > 0 && fits.Count == 0)
            return new SkillCondition(SkillConditionKind.Unreadable, true, Array.Empty<Guid>());
        return new SkillCondition(SkillConditionKind.Condition, unreadable > 0, fits);
    }

    private static void Walk(JToken token, string where, List<(string, JObject?)> sources)
    {
        if (token is JArray array)
        {
            foreach (var child in array)
                Walk(child, where, sources);
            return;
        }
        if (token is not JObject o)
            return;
        var type = (string?)o["$type"] ?? string.Empty;
        if (type.StartsWith("TTrigger", StringComparison.Ordinal) && o["Subject"] != null)
            Target(o["Subject"], "trigger", sources);
        if (type == "TPrerequisiteCardCount" && !((int?)o["Amount"] == 0 && (string?)o["Comparison"] is "Equal" or "LessThanOrEqual"))
            Target(o["Subject"], "prerequisite", sources);
        if (type == "TReferenceValueCardCount")
        {
            Target(o["Target"], "count", sources);
            return;
        }
        foreach (var property in o.Properties())
        {
            if (property.Name == "Target" && property.Value is JObject t && TargetTypes.Contains((string?)t["$type"] ?? string.Empty))
                Target(t, where, sources);
            Walk(property.Value, where, sources);
        }
    }

    private static void Target(JToken? token, string where, List<(string, JObject?)> sources)
    {
        if (token is not JObject t || !TargetTypes.Contains((string?)t["$type"] ?? string.Empty))
            return;
        var section = (string?)t["TargetSection"];
        if (section == null || OwnSections.Contains(section))
            sources.Add((where, t["Conditions"] as JObject));
    }

    private static bool Negative(JObject? cond)
    {
        if (cond == null)
            return false;
        var type = (string?)cond["$type"];
        if (type is "TCardConditionalAnd" or "TCardConditionalOr")
        {
            var parts = (cond["Conditions"] as JArray)?.OfType<JObject>().ToArray() ?? Array.Empty<JObject>();
            return parts.Length > 0 && parts.All(Negative);
        }
        return (bool?)cond["IsNot"] == true || (string?)cond["Operator"] is "None" or "NotAny";
    }

    private static bool Generic(JObject? cond) =>
        cond != null
        && (string?)cond["$type"] == "TCardConditionalAttribute"
        && (string?)cond["Attribute"] == "CooldownMax"
        && (string?)cond["ComparisonOperator"] == "GreaterThan"
        && (double?)cond["ComparisonValue"]?["Value"] == 0;

    private static bool Matches(JObject cond, ItemFacts item, Guid id)
    {
        var type = (string?)cond["$type"];
        var not = (bool?)cond["IsNot"] == true;
        switch (type)
        {
            case "TCardConditionalAnd":
                return Parts(cond).All(c => Matches(c, item, id));
            case "TCardConditionalOr":
                return Parts(cond).Any(c => Matches(c, item, id));
            case "TCardConditionalTag":
            case "TCardConditionalHiddenTag":
            {
                var have = type == "TCardConditionalTag" ? item.Tags : item.Hidden;
                var want = Strings(cond["Tags"]).ToArray();
                var result = ((string?)cond["Operator"] ?? "Any") switch
                {
                    "Any" => want.Any(have.Contains),
                    "All" => want.All(have.Contains),
                    "None" or "NotAny" => !want.Any(have.Contains),
                    var other => throw new Unreadable("tag operator " + other),
                };
                return result != not;
            }
            case "TCardConditionalSize":
                return Strings(cond["Sizes"]).Contains(item.Size ?? string.Empty) != not;
            case "TCardConditionalType":
                return ((string?)cond["CardType"] == "Item") != not;
            case "TCardConditionalId":
                return (Guid.TryParse((string?)cond["Id"], out var wantId) && wantId == id) != not;
            case "TCardConditionalHero":
                return Strings(cond["Heroes"]).Any(item.Heroes.Contains);
            case "TCardConditionalAttribute":
            {
                if ((string?)cond["ComparisonValue"]?["$type"] != "TFixedValue")
                    throw new Unreadable("attribute against a non-fixed value");
                var name = (string?)cond["Attribute"] ?? string.Empty;
                var reference = (double?)cond["ComparisonValue"]?["Value"] ?? 0;
                var op = (string?)cond["ComparisonOperator"];
                return item.Attributes.Any(a =>
                {
                    var value = a.TryGetValue(name, out var v) ? v : 0;
                    return op switch
                    {
                        "GreaterThan" => value > reference,
                        "GreaterThanOrEqual" => value >= reference,
                        "LessThan" => value < reference,
                        "LessThanOrEqual" => value <= reference,
                        "Equal" => value == reference,
                        "NotEqual" => value != reference,
                        _ => throw new Unreadable("comparison " + op),
                    };
                });
            }
            default:
                throw new Unreadable(type ?? "?");
        }
    }

    private static IEnumerable<JObject> Parts(JObject cond) => (cond["Conditions"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>();

    private static IEnumerable<string> Strings(JToken? token) => (token as JArray)?.Values<string>().Where(s => s != null).Select(s => s!) ?? Enumerable.Empty<string>();
}
