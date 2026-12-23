using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>A board item as the game shows it now: template, tier (0 Bronze .. 4 Legendary) and current attributes.</summary>
public sealed record PowerCard(
    Guid Template,
    int Tier,
    IReadOnlyDictionary<string, double> Attributes
);

/// <summary>An owned skill: template and tier (0 Bronze .. 4 Legendary).</summary>
public sealed record PowerSkill(Guid Template, int Tier);

public sealed record PowerInput(
    string Hero,
    int Day,
    int Level,
    int MaxHealth,
    IReadOnlyList<PowerCard> Board,
    IReadOnlyList<PowerSkill> Skills
);

/// <summary>
/// Change kind ("max_health", "skill_upgrade", "grandmaster"), the offense and defense changes in percent and their sum
/// (first-order: small changes add), and why parts could not be worked out (each entry one skill or card).
/// </summary>
public sealed record PowerResult(
    string Kind,
    double OffensePercent,
    double DefensePercent,
    double TotalPercent,
    IReadOnlyList<string> Unsolved
)
{
    /// <summary>Grandmaster: upgrade pairs counted and pairs left out because a skill in them could not be worked out.</summary>
    public int Pairs { get; init; }

    public int PairsLeftOut { get; init; }
}

/// <summary>
/// Combat power from the numbers on the cards only; no fight is run (the official rules forbid it in game).
/// Offense: per board item (damage + burn + poison) × multicast × crit ÷ cooldown (seconds), summed.
/// Defense: max health + (shield + heal + regen per second) × <see cref="Horizon"/> seconds.
/// A change's power gain is the offense change % plus the defense change %, a first-order estimate for small changes.
/// Skill upgrades read the tier attribute difference from the data and apply it to the board items an aura
/// targets; anything that depends on a trigger (when an item is used, ...) is listed as not worked out.
/// </summary>
public static class PowerEstimate
{
    /// <summary>Seconds of shield and heal counted into defense (a fixed assumption, not measured).</summary>
    public const double Horizon = 20;

    private static readonly string[] TierNames =
    {
        "Bronze",
        "Silver",
        "Gold",
        "Diamond",
        "Legendary",
    };
    private static readonly string[] Handled =
    {
        "DamageAmount",
        "BurnApplyAmount",
        "PoisonApplyAmount",
        "ShieldApplyAmount",
        "HealAmount",
        "RegenApplyAmount",
        "CritChance",
        "Multicast",
        "PercentCooldownReduction",
        "FlatCooldownReduction",
        "CooldownMax",
    };

    private static double A(IReadOnlyDictionary<string, double> a, string k, double d = 0) =>
        a.TryGetValue(k, out var v) ? v : d;

    private static double Cooldown(IReadOnlyDictionary<string, double> a) =>
        Math.Max(0.5, A(a, "CooldownMax") / 1000.0);

    public static double Offense(IEnumerable<PowerCard> board) =>
        board.Sum(c => OffenseOf(c.Attributes));

    private static double OffenseOf(IReadOnlyDictionary<string, double> a)
    {
        if (A(a, "CooldownMax") <= 0)
            return 0;
        var multicast = Math.Max(1, A(a, "Multicast", 1));
        var crit = 1 + Math.Clamp(A(a, "CritChance"), 0, 100) / 100.0;
        return ((A(a, "DamageAmount") * crit) + A(a, "BurnApplyAmount") + A(a, "PoisonApplyAmount"))
            * multicast
            / Cooldown(a);
    }

    private static double SustainOf(IReadOnlyDictionary<string, double> a)
    {
        if (A(a, "CooldownMax") <= 0)
            return 0;
        var multicast = Math.Max(1, A(a, "Multicast", 1));
        return (A(a, "ShieldApplyAmount") + A(a, "HealAmount") + A(a, "RegenApplyAmount"))
            * multicast
            / Cooldown(a);
    }

    public static double Defense(int maxHealth, IEnumerable<PowerCard> board) =>
        maxHealth + board.Sum(c => SustainOf(c.Attributes)) * Horizon;

    /// <summary>Max health + amount (Snack Time).</summary>
    public static PowerResult MaxHealth(PowerInput input, int amount)
    {
        var defense = Defense(input.MaxHealth, input.Board);
        var d = defense > 0 ? 100.0 * amount / defense : 0;
        return new PowerResult("max_health", 0, d, d, Array.Empty<string>());
    }

    /// <summary>One skill up one tier: the aura's tier difference applied to the board items it targets.</summary>
    public static PowerResult SkillUpgrade(MerchantPool pool, PowerInput input, PowerSkill skill)
    {
        var unsolved = new List<string>();
        var changed = Apply(pool, input, skill, unsolved);
        if (changed == null)
            return new PowerResult("skill_upgrade", 0, 0, 0, unsolved);
        double o0 = Offense(input.Board),
            o1 = Offense(changed),
            d0 = Defense(input.MaxHealth, input.Board),
            d1 = Defense(input.MaxHealth, changed);
        var off = o0 > 0 ? 100 * (o1 - o0) / o0 : 0;
        var def = d0 > 0 ? 100 * (d1 - d0) / d0 : 0;
        return new PowerResult("skill_upgrade", off, def, off + def, unsolved);
    }

    /// <summary>
    /// Grandmaster: two of the Bronze-Gold skills shown upgraded, one taken. The mean over every pair of the better
    /// one's gain (one eligible skill: its gain). Pairs with a skill not worked out are left out and counted.
    /// Gold below the price (when both are known) gives 0.
    /// </summary>
    public static PowerResult Grandmaster(
        MerchantPool pool,
        PowerInput input,
        int? gold = null,
        int? price = null
    )
    {
        if (gold is { } g && price is { } p && g < p)
            return new PowerResult("grandmaster", 0, 0, 0, new[] { "gold below price" });
        var eligible = input.Skills.Where(s => s.Tier is >= 0 and <= 2).ToList();
        var gains = eligible.Select(s => SkillUpgrade(pool, input, s)).ToList();
        var unsolved = gains.SelectMany(x => x.Unsolved).ToList();
        bool Solved(int i) => gains[i].Unsolved.Count == 0;
        var pairs = new List<PowerResult>();
        int left = 0;
        if (eligible.Count == 1)
        {
            if (Solved(0))
                pairs.Add(gains[0]);
            else
                left++;
        }
        for (var i = 0; i < eligible.Count; i++)
        for (var j = i + 1; j < eligible.Count; j++)
        {
            if (!Solved(i) || !Solved(j))
            {
                left++;
                continue;
            }
            pairs.Add(gains[i].TotalPercent >= gains[j].TotalPercent ? gains[i] : gains[j]);
        }
        if (pairs.Count == 0)
            return new PowerResult(
                "grandmaster",
                0,
                0,
                0,
                unsolved.Count > 0 ? unsolved : new List<string> { "no eligible skill" }
            )
            {
                PairsLeftOut = left,
            };
        return new PowerResult(
            "grandmaster",
            pairs.Average(x => x.OffensePercent),
            pairs.Average(x => x.DefensePercent),
            pairs.Average(x => x.TotalPercent),
            unsolved
        )
        {
            Pairs = pairs.Count,
            PairsLeftOut = left,
        };
    }

    // The board after the skill moves up one tier, or null when nothing can be worked out.
    private static List<PowerCard>? Apply(
        MerchantPool pool,
        PowerInput input,
        PowerSkill skill,
        List<string> unsolved
    )
    {
        var name = skill.Template.ToString()[..8];
        if (pool.SkillData(skill.Template) is not { } data || skill.Tier < 0 || skill.Tier >= 4)
        {
            unsolved.Add($"{name}: not in data");
            return null;
        }
        var now = TierAttributes(data, skill.Tier);
        var next = TierAttributes(data, skill.Tier + 1);
        var board = input
            .Board.Select(c => c with { Attributes = new Dictionary<string, double>(c.Attributes) })
            .ToList();
        var any = false;
        foreach (
            var aura in (data["Auras"] as JObject)
                ?.Properties()
                .Select(p => p.Value)
                .OfType<JObject>()
                ?? Enumerable.Empty<JObject>()
        )
        {
            var action = aura["Action"] as JObject;
            if ((string?)action?["$type"] != "TAuraActionCardModifyAttribute")
                continue;
            var attr = (string?)action["AttributeType"];
            var delta = Delta(action["Value"] as JObject, now, next);
            if (delta == null)
            {
                unsolved.Add($"{name}: value not a tier attribute");
                continue;
            }
            if (delta == 0)
                continue;
            if (attr == null || attr.StartsWith("Custom_", StringComparison.Ordinal))
            {
                unsolved.Add($"{name}: changes another card's {attr ?? "?"}");
                continue;
            }
            if (!Handled.Contains(attr))
            {
                unsolved.Add($"{name}: {attr}");
                continue;
            }
            var sign = (string?)action["Operation"] switch
            {
                "Add" => 1,
                "Subtract" => -1,
                _ => 0,
            };
            if (sign == 0)
            {
                unsolved.Add($"{name}: operation {(string?)action["Operation"]}");
                continue;
            }
            var targets = Targets(pool, board, action["Target"] as JObject, out var why);
            if (targets == null)
            {
                unsolved.Add($"{name}: target {why}");
                continue;
            }
            foreach (var c in targets)
                Change((Dictionary<string, double>)c.Attributes, attr, sign * delta.Value);
            any = true;
        }
        // Abilities fire on triggers (item used, fight started ...): not worked out from the card numbers.
        var abilities = (data["Abilities"] as JObject)?.Properties().Count() ?? 0;
        if (abilities > 0 && TierDiffers(now, next))
            unsolved.Add($"{name}: triggered ability");
        return any || unsolved.Count == 0 ? board : null;
    }

    private static bool TierDiffers(Dictionary<string, double> a, Dictionary<string, double> b) =>
        a.Keys.Union(b.Keys).Any(k => A(a, k) != A(b, k));

    private static Dictionary<string, double> TierAttributes(JObject data, int tier)
    {
        // Tiers inherit upward: Silver keeps Bronze's attributes it does not set.
        var result = new Dictionary<string, double>();
        for (var t = 0; t <= tier && t < TierNames.Length; t++)
            if (data["Tiers"]?[TierNames[t]]?["Attributes"] is JObject attrs)
                foreach (var p in attrs.Properties())
                    if (p.Value.Type is JTokenType.Integer or JTokenType.Float)
                        result[p.Name] = (double)p.Value;
        return result;
    }

    private static double? Delta(
        JObject? value,
        Dictionary<string, double> now,
        Dictionary<string, double> next
    )
    {
        var type = (string?)value?["$type"];
        if (type == "TFixedValue")
            return 0;
        if (
            type != "TReferenceValueCardAttribute"
            || (string?)value!["Target"]?["$type"] != "TTargetCardSelf"
        )
            return null;
        var key = (string?)value["AttributeType"];
        if (key == null)
            return null;
        var d = A(next, key) - A(now, key);
        if (value["Modifier"] is JObject m)
        {
            if (
                (string?)m["ModifyMode"] != "Multiply"
                || (string?)m["Value"]?["$type"] != "TFixedValue"
            )
                return null;
            d *= (double)m["Value"]!["Value"]!;
        }
        return d;
    }

    private static void Change(Dictionary<string, double> a, string attr, double delta)
    {
        switch (attr)
        {
            case "PercentCooldownReduction":
                a["CooldownMax"] = A(a, "CooldownMax") * (1 - delta / 100.0);
                break;
            case "FlatCooldownReduction":
                a["CooldownMax"] = Math.Max(500, A(a, "CooldownMax") - delta);
                break;
            default:
                a[attr] = A(a, attr) + delta;
                break;
        }
    }

    // The player's own board items an aura targets, or null with why.
    private static List<PowerCard>? Targets(
        MerchantPool pool,
        List<PowerCard> board,
        JObject? target,
        out string why
    )
    {
        why = "";
        switch ((string?)target?["$type"])
        {
            case "TTargetCardSection"
                when (string?)target!["TargetSection"] is "SelfHand" or "SelfBoard":
                var list = new List<PowerCard>();
                foreach (var c in board)
                {
                    var m = Matches(pool, c, target["Conditions"] as JObject);
                    if (m == null)
                    {
                        why = "condition";
                        return null;
                    }
                    if (m.Value)
                        list.Add(c);
                }
                return list;
            case "TTargetCardSelf":
                return new List<PowerCard>(); // the skill itself
            default:
                why = (string?)target?["$type"] ?? "none";
                return null;
        }
    }

    private static bool? Matches(MerchantPool pool, PowerCard card, JObject? cond)
    {
        if (cond == null)
            return true;
        var (tags, hidden) = pool.TagsOf(card.Template);
        switch ((string?)cond["$type"])
        {
            case "TCardConditionalAnd":
                var all =
                    (cond["Conditions"] as JArray)
                        ?.OfType<JObject>()
                        .Select(c => Matches(pool, card, c))
                        .ToList()
                    ?? new();
                return all.Any(x => x == null) ? null : all.All(x => x == true);
            case "TCardConditionalOr":
                var any =
                    (cond["Conditions"] as JArray)
                        ?.OfType<JObject>()
                        .Select(c => Matches(pool, card, c))
                        .ToList()
                    ?? new();
                return any.Any(x => x == true) ? true
                    : any.Any(x => x == null) ? null
                    : false;
            case "TCardConditionalTag":
            case "TCardConditionalHiddenTag":
                var have = (string?)cond["$type"] == "TCardConditionalTag" ? tags : hidden;
                var want =
                    (cond["Tags"] as JArray)?.Select(t => (string?)t).Where(t => t != null).ToList()
                    ?? new();
                var r =
                    (string?)cond["Operator"] == "All"
                        ? want.All(have.Contains)
                        : want.Any(have.Contains);
                return cond["IsNot"]?.Type == JTokenType.Boolean && (bool)cond["IsNot"]! ? !r : r;
            case "TCardConditionalCanCrit":
                return A(card.Attributes, "DamageAmount") > 0;
            case "TCardConditionalTier":
                var tiers = (cond["Tiers"] as JArray)?.Select(t => (string?)t).ToList() ?? new();
                return tiers.Contains(TierNames[Math.Clamp(card.Tier, 0, 4)]);
            default:
                return null;
        }
    }
}
