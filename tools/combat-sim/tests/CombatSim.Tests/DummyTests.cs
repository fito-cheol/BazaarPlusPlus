using Xunit;
using System.Text.Json;
using CombatSim.Core;

namespace CombatSim.Tests;

public class DummyTests
{
    private static JsonElement Cards(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void 쿨다운_2초_피해_10_무기는_손계산과_같다()
    {
        // 쿨다운 2초 = 40프레임. 40·80·120·160프레임에 맞으므로 10초까지 4번 = 40, 2초까지 0, 3초까지 10.
        var cards = Cards("""
            {"w":{"Tiers":{"Bronze":{"AbilityIds":["0"],"AuraIds":[],"Attributes":{}}},
             "Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Priority":"Medium",
               "Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}}}},"Auras":{}}}
            """);
        var battle = new BattleData
        {
            Player = new() { ["Health"] = 1000, ["HealthMax"] = 1000 },
            Opponent = new() { ["Health"] = 5, ["HealthMax"] = 5 },
            Cards = [new CardData { Id = "a", Template = "w", Name = "Sword", Type = "Item", IsPlayer = true, Socket = 0,
                Attrs = new() { ["CooldownMax"] = 2000, ["Cooldown"] = 2000, ["DamageAmount"] = 10 } }],
        };
        var result = Dummy.Measure(Dummy.Board(battle, playerSide: true), cards, seconds: 10, runs: 3);
        Assert.Null(result.Unsupported);
        Assert.Equal(0, result.Curve[1].DamageMean);
        Assert.Equal(10, result.Curve[2].DamageMean);
        Assert.Equal(40, result.Curve[9].DamageMean);
        Assert.Equal((40, 40), (result.Curve[9].DamageP10, result.Curve[9].DamageP90));
        Assert.Equal(0, result.Curve[9].DefenseMean);
    }

    [Fact]
    public void 상대쪽_보드를_내_쪽으로_옮긴다()
    {
        var battle = new BattleData
        {
            Player = new() { ["Health"] = 1, ["HealthMax"] = 4321 },
            Opponent = new() { ["Health"] = 777 },
            Cards = [new CardData { Id = "p", IsPlayer = true }, new CardData { Id = "o", IsPlayer = false }],
        };
        var board = Dummy.Board(battle, playerSide: false);
        Assert.Equal(777, board.Player["Health"]);
        Assert.Equal(4321, board.Opponent["HealthMax"]);
        Assert.Equal(["o"], board.Cards.Select(c => c.Id));
        Assert.True(board.Cards[0].IsPlayer);
    }
}
