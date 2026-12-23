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

    private readonly Dictionary<
        (Guid, string),
        List<(string? Hero, string? Source, double Value)>
    > _add = new();
    private readonly Dictionary<
        (Guid, string),
        List<(string? Hero, string? Source, double Value)>
    > _up = new();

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
            var source = (string?)row["source"];
            switch ((string?)row["kind"])
            {
                case "tier_up" when (string?)row["from"] is { } from:
                    Put(table._up, (id, from), hero, source, (double)margin);
                    used++;
                    break;
                case "insert" when (string?)row["to"] is { } to:
                    Put(table._add, (id, to), hero, source, (double)margin);
                    used++;
                    break;
            }
        }
        table.Rows = used;
        return table;
    }

    private static void Put(
        Dictionary<(Guid, string), List<(string?, string?, double)>> into,
        (Guid, string) key,
        string? hero,
        string? source,
        double value
    )
    {
        if (!into.TryGetValue(key, out var list))
            into[key] = list = new List<(string?, string?, double)>();
        list.Add((hero, source, value));
    }

    /// <summary>Resource name of the table built into the DLL (Game/ChoiceGuide/card-effects.json, when present).</summary>
    public const string EmbeddedName = "BazaarPlusPlus.CardEffects.json";

    /// <summary>
    /// The table to use: a card-effects.json in the data folder first (for tests), else the one built into the DLL.
    /// Never throws: Error says why nothing was read; Source names where the table came from, Date its file time.
    /// </summary>
    public static CardEffectLoad Load(string? dataFolderPath)
    {
        try
        {
            if (dataFolderPath != null && File.Exists(dataFolderPath))
                return new CardEffectLoad(
                    Parse(File.ReadAllText(dataFolderPath)),
                    "data folder",
                    File.GetLastWriteTimeUtc(dataFolderPath),
                    null
                );
        }
        catch (Exception error)
        {
            return new CardEffectLoad(
                null,
                "data folder",
                null,
                error.GetType().Name + ": " + error.Message
            );
        }
        try
        {
            var assembly = typeof(CardEffectTable).Assembly;
            using var stream = assembly.GetManifestResourceStream(EmbeddedName);
            if (stream == null)
                return new CardEffectLoad(
                    null,
                    "none",
                    null,
                    "no table in the data folder or the DLL"
                );
            using var reader = new StreamReader(stream);
            var date = string.IsNullOrEmpty(assembly.Location)
                ? (DateTime?)null
                : File.GetLastWriteTimeUtc(assembly.Location);
            return new CardEffectLoad(Parse(reader.ReadToEnd()), "dll", date, null);
        }
        catch (Exception error)
        {
            return new CardEffectLoad(
                null,
                "dll",
                null,
                error.GetType().Name + ": " + error.Message
            );
        }
    }

    /// <summary>
    /// Use another hero's row when the asked hero has none (replay comparison only; off in game: the same card's value
    /// differs a lot by deck, so another hero's row is "not worked out").
    /// </summary>
    public bool AllowOtherHero { get; set; }

    // Order: (1) asked hero, runs; (2) asked hero, tenwin; then, only with AllowOtherHero, other heroes the same way.
    private static int Rank((string? Hero, string? Source, double Value) x, string? hero)
    {
        var same = hero != null && string.Equals(x.Hero, hero, StringComparison.OrdinalIgnoreCase);
        var source = x.Source switch
        {
            "runs" => 0,
            "tenwin" => 1,
            _ => 2,
        };
        return (same ? 0 : 3) + source;
    }

    private double? Find(
        Dictionary<(Guid, string), List<(string? Hero, string? Source, double Value)>> from,
        Guid card,
        int tier,
        string? hero
    )
    {
        if (!from.TryGetValue((card, Tier(tier)), out var list) || list.Count == 0)
            return null;
        var best = list.OrderBy(x => Rank(x, hero)).First();
        if (hero != null && string.Equals(best.Hero, hero, StringComparison.OrdinalIgnoreCase))
            return best.Value;
        if (!AllowOtherHero)
            return null;
        OtherHeroUses++;
        return best.Value;
    }

    /// <summary>Effect of putting the card at that tier on the board (insert rows with margin_pp), or null.</summary>
    public double? Add(Guid card, int tier, string? hero = null) => Find(_add, card, tier, hero);

    /// <summary>Effect of raising the card from that tier to the next (tier_up rows), or null.</summary>
    public double? Up(Guid card, int tier, string? hero = null) => Find(_up, card, tier, hero);
}

/// <summary>What CardEffectTable.Load found: the table (or null), where from, the file time, and why it failed.</summary>
public sealed record CardEffectLoad(
    CardEffectTable? Table,
    string Source,
    DateTime? Date,
    string? Error
);
