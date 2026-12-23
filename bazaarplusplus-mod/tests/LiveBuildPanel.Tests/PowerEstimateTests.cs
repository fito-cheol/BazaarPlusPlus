using BazaarPlusPlus.Game.ChoiceGuide;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class PowerEstimateTests
{
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    // Deadly Waters shape: aquatic weapons get + Custom_0 damage (10/20/30/40 by tier).
    private const string Aura = """
        { "$type": "TCardSkill", "Auras": { "0": { "Action": { "$type": "TAuraActionCardModifyAttribute", "AttributeType": "DamageAmount", "Operation": "Add",
            "Value": { "$type": "TReferenceValueCardAttribute", "AttributeType": "Custom_0", "Target": { "$type": "TTargetCardSelf" } },
            "Target": { "$type": "TTargetCardSection", "TargetSection": "SelfHand", "Conditions": { "$type": "TCardConditionalTag", "Tags": ["Weapon"], "Operator": "Any" } } } } },
          "Tiers": { "Bronze": { "Attributes": { "Custom_0": 10 } }, "Silver": { "Attributes": { "Custom_0": 20 } }, "Gold": { "Attributes": { "Custom_0": 30 } }, "Diamond": { "Attributes": { "Custom_0": 40 } } } }
        """;

    // A skill that only fires when an item is used.
    private const string Triggered = """
        { "$type": "TCardSkill", "Abilities": { "0": { "Trigger": { "$type": "TTriggerOnItemUsed" }, "Action": { "$type": "TActionPlayerBurnApply" } } },
          "Tiers": { "Bronze": { "Attributes": { "Custom_0": 5 } }, "Silver": { "Attributes": { "Custom_0": 10 } } } }
        """;
    private const string Weapon = """{ "$type": "TCardItem", "Tags": ["Weapon"] }""";

    private static (MerchantPool, PowerInput) Setup()
    {
        var pool = new MerchantPool(
            new Dictionary<Guid, JObject>
            {
                [G(1)] = JObject.Parse(Aura),
                [G(2)] = JObject.Parse(Triggered),
                [G(10)] = JObject.Parse(Weapon),
                [G(11)] = JObject.Parse("""{ "$type": "TCardItem", "Tags": ["Tool"] }"""),
            }
        );
        var board = new[]
        {
            new PowerCard(
                G(10),
                0,
                new Dictionary<string, double> { ["DamageAmount"] = 100, ["CooldownMax"] = 5000 }
            ), // 20 per second
            new PowerCard(
                G(11),
                0,
                new Dictionary<string, double>
                {
                    ["ShieldApplyAmount"] = 50,
                    ["CooldownMax"] = 5000,
                }
            ), // 10 shield per second
        };
        return (
            pool,
            new PowerInput(
                "Vanessa",
                5,
                6,
                1000,
                board,
                new[] { new PowerSkill(G(1), 0), new PowerSkill(G(2), 0) }
            )
        );
    }

    [Fact]
    public void MaxHealthIsAShareOfDefense()
    {
        var (_, input) = Setup();
        // Defense 1000 + 10/s x 20 s = 1200; +240 is 20%.
        var r = PowerEstimate.MaxHealth(input, 240);
        Assert.Equal(20, r.DefensePercent, 6);
        Assert.Equal(20, r.TotalPercent, 6);
    }

    [Fact]
    public void AuraUpgradeAddsTheTierDifferenceToMatchingItems()
    {
        var (pool, input) = Setup();
        // Bronze 10 -> Silver 20: the weapon's damage 100 -> 110, offense 20 -> 22 per second = +10%.
        var r = PowerEstimate.SkillUpgrade(pool, input, new PowerSkill(G(1), 0));
        Assert.Equal(10, r.OffensePercent, 6);
        Assert.Equal(0, r.DefensePercent, 6);
        Assert.Empty(r.Unsolved);
    }

    [Fact]
    public void TriggeredSkillsAreNotWorkedOutAndGrandmasterLeavesTheirPairsOut()
    {
        var (pool, input) = Setup();
        var t = PowerEstimate.SkillUpgrade(pool, input, new PowerSkill(G(2), 0));
        Assert.Contains(t.Unsolved, u => u.Contains("triggered ability"));
        var gm = PowerEstimate.Grandmaster(pool, input);
        Assert.Equal(0, gm.Pairs);
        Assert.Equal(1, gm.PairsLeftOut);
        var one = PowerEstimate.Grandmaster(
            pool,
            input with
            {
                Skills = new[] { new PowerSkill(G(1), 0) },
            }
        );
        Assert.Equal(10, one.TotalPercent, 6);
        Assert.Equal(0, PowerEstimate.Grandmaster(pool, input, gold: 3, price: 5).TotalPercent);
    }

    [Fact]
    public void FreeItemGainAndUnreadBoardSaysNotWorkedOut()
    {
        var pool = new MerchantPool(
            new Dictionary<Guid, JObject>
            {
                [G(20)] = JObject.Parse(
                    """{ "$type": "TCardItem", "Size": "Small", "Tiers": { "Bronze": { "Attributes": { "DamageAmount": 10, "CooldownMax": 5000 } } } }"""
                ),
                [G(21)] = JObject.Parse(
                    """{ "$type": "TCardItem", "Size": "Small", "Tiers": { "Bronze": { "Attributes": { "DamageAmount": 20, "CooldownMax": 5000 } } } }"""
                ),
                [G(22)] = JObject.Parse(
                    """{ "$type": "TCardItem", "Size": "Small", "Tiers": { "Bronze": { "Attributes": { "CooldownMax": 5000 } } } }"""
                ),
            }
        );
        var board = EncounterPower.Board(pool, new[] { (G(20), 0) });
        var input = new PowerInput("Vanessa", 5, 6, 1000, board, Array.Empty<PowerSkill>());
        // Board offense 2/s; a free 4/s item fits in the free space: +200%.
        var v = EncounterPower.Free(pool, input, new[] { new MerchantCard(G(21), new[] { 0 }) }, 1);
        Assert.Equal(200, v.Percent!.Value, 6);
        Assert.Equal(0, EncounterPower.UnreadBoard(input));
        Assert.Equal(
            1,
            EncounterPower.UnreadBoard(
                input with
                {
                    Board = EncounterPower.Board(pool, new[] { (G(20), 0), (G(22), 0) }),
                }
            )
        );
        Assert.Equal(
            "power: not worked out",
            EncounterChoiceAdvisor.PowerText(new PowerValue(null, false, 1, 2, "board"))
        );
        Assert.Equal(
            "power +2.0 or more (1 of 3 not worked out)",
            EncounterChoiceAdvisor.PowerText(new PowerValue(2, false, 1, 3))
        );
    }
}

public sealed class CardEffectTableTests
{
    private const string Card = "00000000-0000-0000-0000-000000000001";

    private static string Row(string hero, string source, double v) =>
        $$"""{ "template": "{{Card}}", "type": "Item", "kind": "insert", "from": null, "to": "Bronze", "n": 5, "margin_pp": {{v}}, "hero": "{{hero}}", "source": "{{source}}" }""";

    private static double? Pick(bool otherHero, params string[] rows)
    {
        var table = CardEffectTable.Parse("{ \"rows\": [" + string.Join(",", rows) + "] }");
        table.AllowOtherHero = otherHero;
        return table.Add(Guid.Parse(Card), 0, "Vanessa");
    }

    [Fact]
    public void Same_hero_runs_then_tenwin_and_other_heroes_only_when_allowed()
    {
        var all = new[]
        {
            Row("Dooley", "tenwin", 4),
            Row("Dooley", "runs", 3),
            Row("Vanessa", "tenwin", 2),
            Row("Vanessa", "runs", 1),
        };
        Assert.Equal(1, Pick(false, all));
        Assert.Equal(2, Pick(false, all[0], all[1], all[2]));
        Assert.Null(Pick(false, all[0], all[1]));
        Assert.Equal(3, Pick(true, all[0], all[1]));
        Assert.Equal(4, Pick(true, all[0]));
    }

    [Fact]
    public void Load_reports_why_when_the_file_is_bad()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        File.WriteAllText(path, "{ not json");
        try
        {
            var load = CardEffectTable.Load(path);
            Assert.Null(load.Table);
            Assert.Equal("data folder", load.Source);
            Assert.NotNull(load.Error);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
