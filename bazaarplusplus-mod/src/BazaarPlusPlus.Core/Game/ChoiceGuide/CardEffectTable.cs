using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>
/// Card effect table measured outside the game by the combat engine (card-effects.json):
/// {"unit": "...", "health_per_percent": v, "cards": {"&lt;template&gt;": {"type": "Item|Skill",
///   "add": {"&lt;tier&gt;": {"v": value, "n": boards, "runs": runs}}, "up": {"&lt;tier&gt;": {...}}}}}.
/// add: the effect of putting the card at that tier on the board; up: of raising it from that tier to the next.
/// Values are in the table's unit (remaining health difference, percentage points). Missing entries return null.
/// </summary>
public sealed class CardEffectTable
{
    private readonly Dictionary<(Guid, string), double> _add = new();
    private readonly Dictionary<(Guid, string), double> _up = new();

    public string Unit { get; }

    /// <summary>Effect of 1% more max health, or null when the table does not give it.</summary>
    public double? HealthPerPercent { get; }

    public int Cards { get; }

    private CardEffectTable(string unit, double? healthPerPercent, int cards)
    {
        Unit = unit;
        HealthPerPercent = healthPerPercent;
        Cards = cards;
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
        var cards = root["cards"] as JObject ?? new JObject();
        var table = new CardEffectTable(
            (string?)root["unit"] ?? string.Empty,
            (double?)root["health_per_percent"],
            cards.Count
        );
        foreach (var card in cards.Properties())
        {
            if (!Guid.TryParse(card.Name, out var id) || card.Value is not JObject body)
                continue;
            void Read(string key, Dictionary<(Guid, string), double> into)
            {
                foreach (
                    var t in (body[key] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>()
                )
                    if (t.Value["v"] is JValue { Type: JTokenType.Float or JTokenType.Integer } v)
                        into[(id, t.Name)] = (double)v;
            }
            Read("add", table._add);
            Read("up", table._up);
        }
        return table;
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

    public double? Add(Guid card, int tier) =>
        _add.TryGetValue((card, Tier(tier)), out var v) ? v : null;

    public double? Up(Guid card, int tier) =>
        _up.TryGetValue((card, Tier(tier)), out var v) ? v : null;
}
