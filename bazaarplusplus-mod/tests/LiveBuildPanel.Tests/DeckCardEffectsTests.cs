using BazaarPlusPlus.Game.ChoiceGuide;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class DeckCardEffectsTests
{
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    // Shared example (also written to deck-effects-example.json for the combat engine): 12 Vanessa decks d01..d12, card 9
    // worth i in deck di; card 8 only in d01, d02; card 1 in d01..d03 (weight log 4), card 2 in every deck (weight 0),
    // card 3 in d04..d09 (weight log 2); a Dooley deck with card 9 worth -50 is never used.
    public static string ExampleTable()
    {
        var decks = new JObject();
        var rows = new JArray();
        for (var i = 1; i <= 12; i++)
        {
            var id = $"d{i:D2}";
            var cards = new List<Guid> { G(2), G(9) };
            if (i <= 3)
                cards.Add(G(1));
            if (i == 1)
                cards.Add(G(4));
            if (i is >= 4 and <= 9)
                cards.Add(G(3));
            decks[id] = new JObject
            {
                ["hero"] = "Vanessa",
                ["cards"] = new JArray(cards.Select(c => c.ToString())),
            };
            rows.Add(Row(id, G(9), i));
            if (i <= 2)
                rows.Add(Row(id, G(8), 100));
            // Raising card 1 (held by d01-d03): worth 10, 20, 30.
            if (i <= 3)
                rows.Add(Row(id, G(1), 10 * i, up: true));
            // Card 7: d01 holds two copies, measured as 0 and 10 (deck value 5); d02 20, d03 30.
            if (i == 1)
                rows.Add(Row(id, G(7), 0));
            if (i <= 3)
                rows.Add(Row(id, G(7), 10 * i));
        }
        decks["z1"] = new JObject
        {
            ["hero"] = "Dooley",
            ["cards"] = new JArray(G(1).ToString(), G(9).ToString()),
        };
        rows.Add(Row("z1", G(9), -50));
        return new JObject { ["decks"] = decks, ["rows"] = rows }.ToString(
            Newtonsoft.Json.Formatting.None
        );
    }

    private static JObject Row(string deck, Guid card, double value, bool up = false) =>
        new()
        {
            ["deck"] = deck,
            ["template"] = card.ToString(),
            ["kind"] = up ? "tier_up" : "insert",
            ["from"] = up ? "Bronze" : null,
            ["to"] = up ? "Silver" : "Bronze",
            ["n"] = 60,
            ["margin_pp"] = value,
        };

    public static readonly (
        string Name,
        int[] Owned,
        int Card,
        double? Expected,
        bool Up
    )[] Examples =
    {
        ("rare card shared by d01-d03: their plain mean", new[] { 1 }, 9, 2.0, false),
        ("card 3 shared by d04-d09", new[] { 3 }, 9, 6.5, false),
        ("both: d01-d03 weigh log 4, d04-d09 log 2", new[] { 1, 3 }, 9, 51.0 / 12, false),
        ("only a card every deck holds: all scores 0", new[] { 2 }, 9, null, false),
        ("card 8 has values in 2 decks only", new[] { 1 }, 8, null, false),
        (
            "raising my card 1: card 1 itself is left out of closeness, only card 4 (d01) counts",
            new[] { 1, 4 },
            1,
            10.0,
            true
        ),
        (
            "card 7: two rows in d01 averaged first (5), decks counted not rows",
            new[] { 1 },
            7,
            55.0 / 3,
            false
        ),
    };

    [Fact]
    public void Shared_examples_give_the_expected_values()
    {
        var table = DeckCardEffects.Parse(ExampleTable());
        foreach (var (name, owned, card, expected, up) in Examples)
        {
            var got = table.Value(table.WeightsFor("Vanessa", owned.Select(G)), G(card), 0, up);
            if (expected == null)
                Assert.True(got == null, name);
            else
                Assert.True(
                    got != null && Math.Abs(got.Value - expected.Value) < 1e-9,
                    $"{name}: {got}"
                );
        }
        var file = new JObject
        {
            ["note"] =
                "DeckCardEffects reference: rows of one deck with the same card, kind and tier are averaged first; decks (not rows) are counted. Value = mean of the per-deck margin_pp over the top 10 hero decks by overlap score (ties by deck id, ordinal), weighted by score; null when fewer than 3 hero decks have the card or all scores are 0. Overlap score = sum over my board cards in the deck of ln(hero decks / hero decks holding that card), leaving out the candidate card itself. tier is the insert tier or the tier_up from tier.",
            ["table"] = JObject.Parse(ExampleTable()),
            ["examples"] = new JArray(
                Examples.Select(e => new JObject
                {
                    ["name"] = e.Name,
                    ["hero"] = "Vanessa",
                    ["board"] = new JArray(e.Owned.Select(n => G(n).ToString())),
                    ["candidate"] = G(e.Card).ToString(),
                    ["kind"] = e.Up ? "tier_up" : "insert",
                    ["tier"] = "Bronze",
                    ["expected"] = e.Expected is { } x ? Math.Round(x, 9) : null,
                })
            ),
        };
        File.WriteAllText(
            Path.Combine(Path.GetTempPath(), "deck-effects-example.json"),
            file.ToString()
        );
    }

    // Size and speed at the expected scale (1132 decks x 6 cards, about 7000 rows), with test values.
    [Fact]
    public void Scale_check_with_test_values()
    {
        var random = new Random(1);
        var cards = Enumerable.Range(1, 200).Select(G).ToArray();
        var decks = new JObject();
        var rows = new JArray();
        for (var d = 0; d < 1132; d++)
        {
            var deck = cards.OrderBy(_ => random.Next()).Take(8).ToArray();
            decks["d" + d] = new JObject
            {
                ["hero"] = "Vanessa",
                ["cards"] = new JArray(deck.Select(c => c.ToString())),
            };
            foreach (var c in deck.Take(6))
                rows.Add(
                    new JObject
                    {
                        ["deck"] = "d" + d,
                        ["template"] = c.ToString(),
                        ["kind"] = "insert",
                        ["to"] = "Gold",
                        ["n"] = 5,
                        ["margin_pp"] = Math.Round(random.NextDouble() * 20 - 5, 2),
                    }
                );
        }
        var json = new JObject { ["decks"] = decks, ["rows"] = rows }.ToString(
            Newtonsoft.Json.Formatting.None
        );
        DeckCardEffects.Parse(json); // warm-up
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var table = DeckCardEffects.Parse(json);
        var parse = clock.Elapsed.TotalMilliseconds;
        const int screens = 200;
        clock.Restart();
        for (var s = 0; s < screens; s++)
        {
            // One screen: weights for my 8 cards, then 3 candidates x 10 cards.
            var w = table.WeightsFor("Vanessa", cards.Skip(s % 150).Take(8));
            for (var k = 0; k < 30; k++)
                table.Value(w, cards[(s + k * 7) % cards.Length], 2, up: false);
        }
        var perScreen = clock.Elapsed.TotalMilliseconds / screens;
        File.WriteAllText(
            Path.Combine(Path.GetTempPath(), "bpp-deck-table-scale.txt"),
            $"{json.Length / 1024.0:F0} KB, {table.Rows} rows, {table.Decks} decks; parse {parse:F0} ms; screen {perScreen:F2} ms"
        );
        Assert.Equal(1132 * 6, table.Rows);
    }
}
