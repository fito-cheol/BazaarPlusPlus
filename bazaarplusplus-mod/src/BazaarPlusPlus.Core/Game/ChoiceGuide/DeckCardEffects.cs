using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>
/// Card values measured per ten-win deck (prepared; not shown in game until the combat engine passes this method):
/// {"decks": {"&lt;deck id&gt;": {"hero": "Vanessa", "cards": ["&lt;template&gt;", ...]}},
///  "rows": [{"deck", "template", "kind": "insert"|"tier_up", "from", "to", "n", "margin_pp"}]}.
/// The screen value of a card is the mean of its per-deck values, weighted by how close each deck is to my board,
/// using TenWinFitAdvisor's overlap score (each shared card adds log(decks / decks holding it)). Decks of other heroes
/// are not used. Null when no deck of the hero with a value shares a card with my board.
/// </summary>
public sealed class DeckCardEffects
{
    private readonly Dictionary<string, (string? Hero, HashSet<Guid> Cards)> _decks = new(
        StringComparer.Ordinal
    );

    // (card, kind, tier) -> (deck, value)
    private readonly Dictionary<
        (Guid, bool Up, string Tier),
        List<(string Deck, double Value)>
    > _values = new();

    public int Rows { get; private set; }

    public int Decks => _decks.Count;

    public static DeckCardEffects Parse(string json)
    {
        var root = JObject.Parse(json);
        var table = new DeckCardEffects();
        foreach (
            var deck in (root["decks"] as JObject)?.Properties() ?? Enumerable.Empty<JProperty>()
        )
        {
            var cards = new HashSet<Guid>();
            foreach (
                var c in (deck.Value["cards"] as JArray)?.Values<string>()
                    ?? Enumerable.Empty<string?>()
            )
                if (Guid.TryParse(c, out var g))
                    cards.Add(g);
            table._decks[deck.Name] = ((string?)deck.Value["hero"], cards);
        }
        foreach (
            var row in (root["rows"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>()
        )
        {
            if (
                (string?)row["deck"] is not { } deck
                || !table._decks.ContainsKey(deck)
                || !Guid.TryParse((string?)row["template"], out var id)
                || row["margin_pp"]
                    is not JValue { Type: JTokenType.Float or JTokenType.Integer } margin
                || ((int?)row["n"] ?? 0) < CardEffectTable.MinimumSamples
            )
                continue;
            var up = (string?)row["kind"] == "tier_up";
            var tier = up ? (string?)row["from"] : (string?)row["to"];
            if (tier == null)
                continue;
            var key = (id, up, tier);
            if (!table._values.TryGetValue(key, out var list))
                table._values[key] = list = new List<(string, double)>();
            list.Add((deck, (double)margin));
            table.Rows++;
        }
        return table;
    }

    private static readonly string[] TierNames =
    {
        "Bronze",
        "Silver",
        "Gold",
        "Diamond",
        "Legendary",
    };

    /// <summary>Per-screen deck weights for my board: compute once per screen, then ask Value for each card.</summary>
    public Weights WeightsFor(string? hero, IEnumerable<Guid> owned)
    {
        var decks = _decks
            .Where(d =>
                hero != null
                && string.Equals(d.Value.Hero, hero, StringComparison.OrdinalIgnoreCase)
            )
            .ToArray();
        var ownedSet = owned.Where(id => id != Guid.Empty).Distinct().ToArray();
        var weight = ownedSet.ToDictionary(
            id => id,
            id =>
                decks.Count(d => d.Value.Cards.Contains(id)) is var held and > 0
                    ? Math.Log((double)decks.Length / held)
                    : 0
        );
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var d in decks)
        {
            var score = ownedSet.Where(d.Value.Cards.Contains).Sum(id => weight[id]);
            if (score > 0)
                scores[d.Key] = score;
        }
        return new Weights(scores);
    }

    /// <summary>Weighted mean of the card's per-deck values (insert at that tier, or tier_up from it), or null.</summary>
    public double? Value(Weights weights, Guid card, int tier, bool up)
    {
        if (
            tier < 0
            || tier >= TierNames.Length
            || !_values.TryGetValue((card, up, TierNames[tier]), out var list)
        )
            return null;
        double sum = 0,
            total = 0;
        foreach (var (deck, value) in list)
            if (weights.Score.TryGetValue(deck, out var w))
            {
                sum += w * value;
                total += w;
            }
        return total > 0 ? sum / total : null;
    }

    public sealed record Weights(IReadOnlyDictionary<string, double> Score);
}
