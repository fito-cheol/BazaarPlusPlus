using BazaarPlusPlus.Game.ChoiceGuide;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class DeckCardEffectsTests
{
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    [Fact]
    public void Value_is_the_mean_weighted_by_overlap_with_my_board()
    {
        // Deck a shares the rare card 1 with me; b and c share only card 2, which every Vanessa deck holds (weight 0).
        var json = $$"""
            { "decks": { "a": { "hero": "Vanessa", "cards": ["{{G(1)}}", "{{G(
                2
            )}}"] }, "b": { "hero": "Vanessa", "cards": ["{{G(2)}}", "{{G(3)}}"] },
                         "c": { "hero": "Vanessa", "cards": ["{{G(
                2
            )}}"] }, "d": { "hero": "Dooley", "cards": ["{{G(1)}}"] } },
              "rows": [ { "deck": "a", "template": "{{G(
                9
            )}}", "kind": "insert", "to": "Bronze", "n": 5, "margin_pp": 10 },
                        { "deck": "b", "template": "{{G(
                9
            )}}", "kind": "insert", "to": "Bronze", "n": 5, "margin_pp": 0 },
                        { "deck": "d", "template": "{{G(
                9
            )}}", "kind": "insert", "to": "Bronze", "n": 5, "margin_pp": -50 } ] }
            """;
        var table = DeckCardEffects.Parse(json);
        Assert.Equal(
            10,
            table.Value(table.WeightsFor("Vanessa", new[] { G(1), G(2) }), G(9), 0, up: false)
        );
        // Sharing only card 3 (deck b): b alone counts.
        Assert.Equal(
            0,
            table.Value(table.WeightsFor("Vanessa", new[] { G(3) }), G(9), 0, up: false)
        );
        // No shared card: not worked out; another hero's deck is never used.
        Assert.Null(table.Value(table.WeightsFor("Vanessa", new[] { G(7) }), G(9), 0, up: false));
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
