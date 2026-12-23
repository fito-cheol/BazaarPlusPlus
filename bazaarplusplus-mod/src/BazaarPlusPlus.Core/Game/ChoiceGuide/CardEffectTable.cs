using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>
/// Card effect table measured outside the game by the combat engine (card-effects*.json): {"note": ..., "rows": [
///   {"template", "type", "kind": "tier_up"|"insert", "from", "to", "n", "margin_pp", "win_pp", "hero"?, ...}]}.
/// Only margin_pp (remaining health difference change, percentage points) is used; rows without it (insert rows that
/// carry only win_pp) and rows with n below 3 are skipped. tier_up is keyed by its from tier, insert by its to tier.
/// A row of the asked hero is preferred; another hero's row is used otherwise and counted (OtherHeroUses).
/// </summary>
public sealed class CardEffectTable
{
    public const int MinimumSamples = 3;

    private readonly Dictionary<(Guid, string), List<(string? Hero, double Value)>> _add = new();
    private readonly Dictionary<(Guid, string), List<(string? Hero, double Value)>> _up = new();

    /// <summary>Effect of 1% more max health in the same unit, when the file gives it (health_per_percent), else null.</summary>
    public double? HealthPerPercent { get; }

    public int Rows { get; private set; }

    /// <summary>Lookups answered from another hero's row.</summary>
    public int OtherHeroUses { get; private set; }

    private CardEffectTable(double? healthPerPercent, int rows)
    {
        HealthPerPercent = healthPerPercent;
        Rows = rows;
    }

    private static readonly string[] TierNames =
    {
        "Bronze",
        "Silver",
        "Gold",
        "Diamond",
        "Legendary",
    };

    private static string Tier(int tier) =>
        tier >= 0 && tier < TierNames.Length ? TierNames[tier] : "?";

    public static CardEffectTable Parse(string json)
    {
        var root = JObject.Parse(json);
        var rows = root["rows"] as JArray ?? new JArray();
        var table = new CardEffectTable((double?)root["health_per_percent"], 0);
        var used = 0;
        foreach (var row in rows.OfType<JObject>())
        {
            if (!Guid.TryParse((string?)row["template"], out var id))
                continue;
            if (
                row["margin_pp"]
                is not JValue { Type: JTokenType.Float or JTokenType.Integer } margin
            )
                continue;
            if (((int?)row["n"] ?? 0) < MinimumSamples)
                continue;
            var hero = (string?)row["hero"];
            switch ((string?)row["kind"])
            {
                case "tier_up" when (string?)row["from"] is { } from:
                    Put(table._up, (id, from), hero, (double)margin);
                    used++;
                    break;
                case "insert" when (string?)row["to"] is { } to:
                    Put(table._add, (id, to), hero, (double)margin);
                    used++;
                    break;
            }
        }
        table.Rows = used;
        return table;
    }

    private static void Put(
        Dictionary<(Guid, string), List<(string?, double)>> into,
        (Guid, string) key,
        string? hero,
        double value
    )
    {
        if (!into.TryGetValue(key, out var list))
            into[key] = list = new List<(string?, double)>();
        list.Add((hero, value));
    }

    /// <summary>The table at a path, or null when the file is missing or cannot be read.</summary>
    public static CardEffectTable? Load(string path)
    {
        try
        {
            return File.Exists(path) ? Parse(File.ReadAllText(path)) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private double? Find(
        Dictionary<(Guid, string), List<(string? Hero, double Value)>> from,
        Guid card,
        int tier,
        string? hero
    )
    {
        if (!from.TryGetValue((card, Tier(tier)), out var list) || list.Count == 0)
            return null;
        foreach (var x in list)
            if (hero != null && string.Equals(x.Hero, hero, StringComparison.OrdinalIgnoreCase))
                return x.Value;
        if (list.Any(x => x.Hero != null))
            OtherHeroUses++;
        return list[0].Value;
    }

    /// <summary>Effect of putting the card at that tier on the board (insert rows with margin_pp), or null.</summary>
    public double? Add(Guid card, int tier, string? hero = null) => Find(_add, card, tier, hero);

    /// <summary>Effect of raising the card from that tier to the next (tier_up rows), or null.</summary>
    public double? Up(Guid card, int tier, string? hero = null) => Find(_up, card, tier, hero);
}
