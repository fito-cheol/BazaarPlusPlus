using System.Text.Json;
using CombatSim.Core;
using Xunit;

namespace CombatSim.Tests;

/// <summary>힘 재기: 손으로 계산할 수 있는 보드로 공격력·방어력·방해력을 확인한다.</summary>
public class PowerMeterTests
{
    private const string Weapon = """{"Tiers":{"Bronze":{"AbilityIds":["0"],"AuraIds":[],"Attributes":{}}},"Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Medium","Prerequisites":null}},"Auras":{}}""";
    private const string Slower = """{"Tiers":{"Bronze":{"AbilityIds":["0"],"AuraIds":[],"Attributes":{}}},"Abilities":{"0":{"Trigger":{"$type":"TTriggerOnFightStarted"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardSlow","Target":{"$type":"TTargetCardSection","TargetSection":"OpponentHand"}},"Priority":"Medium","Prerequisites":null}},"Auras":{}}""";

    // 2초마다 피해, 전투 시작 때 3초 동안 자기 피해 +20(TCombatDuration).
    private const string Buffed = """{"Tiers":{"Bronze":{"AbilityIds":["0","1"],"AuraIds":[],"Attributes":{}}},"Abilities":{"0":{"Trigger":{"$type":"TTriggerOnCardFired"},"ActiveIn":"HandOnly","Action":{"$type":"TActionPlayerDamage","Target":{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}},"Priority":"Medium","Prerequisites":null},"1":{"Trigger":{"$type":"TTriggerOnFightStarted"},"ActiveIn":"HandOnly","Action":{"$type":"TActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add","Value":{"$type":"TFixedValue","Value":20.0},"Duration":{"$type":"TCombatDuration","DurationInMs":3000},"Target":{"$type":"TTargetCardSelf"}},"Priority":"Medium","Prerequisites":null}},"Auras":{}}""";

    // 아무것도 하지 않는 스킬(무기가 없어 쓸모없는 Left-Handed 같은 경우).
    private const string Inert = """{"Type":"Skill","Tiers":{"Bronze":{"AbilityIds":[],"AuraIds":[],"Attributes":{}}},"Abilities":{},"Auras":{}}""";

    private static PowerMeter Meter()
    {
        using var json = JsonDocument.Parse("{\"w\":" + Weapon + ",\"s\":" + Slower + ",\"b\":" + Buffed + ",\"n\":" + Inert + "}");
        return new PowerMeter(json.RootElement);
    }

    private static BattleData Board(int health, params CardData[] cards) => new()
    {
        Player = new() { ["Health"] = health, ["HealthMax"] = health, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 },
        PlayerAttrsAreBase = true,
        Cards = [.. cards],
    };

    private static CardData Card(string id, string template, int socket, params (string, int)[] attrs) => new()
    {
        Id = id, Template = template, Name = template, Type = "Item", IsPlayer = true, Socket = socket, AttrsAreBase = true,
        Attrs = attrs.Append(("Multicast", 1)).ToDictionary(a => a.Item1, a => a.Item2),
    };

    private static PowerPressure Pressure(int health = 100, double perSecond = 10, int dummies = 2) =>
        new(1, health, [.. Enumerable.Range(0, 31).Select(s => s * perSecond)], dummies, 2000, "시험");

    [Fact]
    public void 공격력_2초마다_10이면_10초에_40_체력100은_20초()
    {
        var r = Meter().Measure(Board(1000, Card("w1", "w", 0, ("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 10))), Pressure(), runs: 2);
        Assert.Null(r.Error);
        // 효과는 쿨다운이 끝난 다음 프레임(2.05초, 4.05초 …)에 나므로 10.0초까지는 4번.
        Assert.Equal(40, r.Damage[10]);
        Assert.Equal(40, r.Direct[10]);
        Assert.Equal(0, r.Burn[10] + r.Poison[10]);
        Assert.InRange(r.KillSeconds, 20.04, 20.06); // 10번째가 20.05초
        // 피해 속도가 일정하면 성장은 1.
        Assert.InRange(r.Growth, 0.99, 1.01);
    }

    [Fact]
    public void 방어력_초당10에_체력100은_10초_재생5면_약20초()
    {
        var meter = Meter();
        var bare = meter.Measure(Board(100), Pressure(), runs: 1);
        Assert.InRange(bare.SurviveSeconds, 9.9, 10.1);
        Assert.InRange(bare.SurviveNoDefense, 9.9, 10.1);
        var board = Board(100);
        board.Player["HealthRegen"] = 5;
        var regen = meter.Measure(board, Pressure(), runs: 1);
        // 초당 10을 받고 5를 되찾으니 순손실 5/초 → 약 20초(재생은 1초마다 한 번이라 조금 앞뒤).
        Assert.InRange(regen.SurviveSeconds, 18.5, 21);
        Assert.InRange(regen.Regenerated, 85, 105);
        Assert.InRange(regen.SurviveNoDefense, 9.9, 10.1);
    }

    [Fact]
    public void 방해력_시작때_10초_감속은_발동을_약4분의1_줄인다()
    {
        // 허수아비 카드 2장, 쿨다운 2초, 20초 → 각 10번. 처음 10초 동안 반 속도면 5초만큼만 가서 각 7번(7.5).
        var r = Meter().Measure(Board(1000, Card("s1", "s", 0, ("SlowAmount", 10000))), Pressure(), runs: 1);
        Assert.Null(r.Error);
        Assert.InRange(r.FireReduction, 0.2, 0.35);
        Assert.True(r.BySlow >= 0.8 * r.FireReduction, $"감속 몫 {r.BySlow}, 전체 {r.FireReduction}");
        Assert.Equal(0, r.ByDestroy);
    }

    [Fact]
    public void N초_동안_효과는_끝나면_되돌아간다_3초_동안_피해_더하기_20()
    {
        // 2.05초에 30(더해진 값), 3초 뒤 되돌아가 4.05·6.05·8.05초에 10씩 → 10초에 60. 되돌리지 않으면 120.
        var r = Meter().Measure(Board(1000, Card("b1", "b", 0, ("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 10))), Pressure(), runs: 1);
        Assert.Null(r.Error);
        Assert.Equal(60, r.Damage[10], 0);
    }

    [Fact]
    public void 아무것도_안_하는_스킬은_빈_스킬로_바꿔도_시드마다_똑같다()
    {
        var skill = Card("k1", "n", 0);
        skill.Type = "Skill";
        skill.Section = "Skills";
        var board = Board(1000, Card("w1", "w", 0, ("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 10), ("CritChance", 50)), skill);
        var c = Meter().Contributions(board, Pressure(), runs: 5).Single(x => x.Id == "k1");
        Assert.Null(c.Error);
        Assert.True(c.Damage20.AllZero && c.Health30.AllZero && c.FireReduction.AllZero);
    }
}
