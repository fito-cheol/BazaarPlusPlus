using System.Text.Json;
using CombatSim.Core;
using Xunit;

namespace CombatSim.Tests;

/// <summary>게임 데이터 없이 합성 카드로 규칙을 고정한다. 기대값은 재생 기록에서 관찰한 값이다.</summary>
public class EngineTests
{
    private const string Self = """{"$type":"TTargetPlayerRelative","TargetMode":"Self"}""";
    private const string Foe = """{"$type":"TTargetPlayerRelative","TargetMode":"Opponent"}""";
    private const string Fired = """{"$type":"TTriggerOnCardFired"}""";
    private const string FightStarted = """{"$type":"TTriggerOnFightStarted"}""";

    private static string Act(string type, string target) => $$"""{"$type":"{{type}}","Target":{{target}}}""";

    private static string Ability(string trigger, string action, string priority = "Medium", string prerequisites = "null") =>
        $$"""{"Trigger":{{trigger}},"ActiveIn":"HandOnly","Action":{{action}},"Priority":"{{priority}}","Prerequisites":{{prerequisites}}}""";

    private static string Definition(params string[] abilities)
    {
        var ids = string.Join(",", abilities.Select((_, i) => $"\"{i}\""));
        var body = string.Join(",", abilities.Select((a, i) => $"\"{i}\":{a}"));
        return "{\"Tiers\":{\"Bronze\":{\"AbilityIds\":[" + ids + "],\"AuraIds\":[],\"Attributes\":{}}},"
            + "\"Abilities\":{" + body + "},\"Auras\":{}}";
    }

    private static CardData Card(string id, string template, bool player = true, int socket = 0, params (string, int)[] attrs) =>
        new()
        {
            Id = id, Template = template, Name = template, Type = "Item", IsPlayer = player, Socket = socket,
            Attrs = attrs.Append(("Multicast", 1)).DistinctBy(a => a.Item1).ToDictionary(a => a.Item1, a => a.Item2),
        };

    private static (SimulationResult Result, List<(int Frame, string Type)> Trace, List<Dictionary<string, int>> States) Run(
        Dictionary<string, string> definitions, List<CardData> cards, int seed = 1,
        Dictionary<string, int>? player = null, Dictionary<string, int>? opponent = null)
    {
        using var json = JsonDocument.Parse(
            "{" + string.Join(",", definitions.Select(d => $"\"{d.Key}\":{d.Value}")) + "}");
        Dictionary<string, int> Stats(Dictionary<string, int>? extra)
        {
            var stats = new Dictionary<string, int>
            {
                ["Health"] = 1000, ["HealthMax"] = 1000, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000,
            };
            foreach (var (k, v) in extra ?? [])
                stats[k] = v;
            return stats;
        }
        var trace = new List<(int, string)>();
        var states = new List<Dictionary<string, int>>();
        var engine = new Engine(
            new BattleData { Cards = cards, Player = Stats(player), Opponent = Stats(opponent) }, json.RootElement, seed)
        {
            Trace = (frame, _, _, type, _) => trace.Add((frame, type)),
            FrameEnded = e =>
            {
                var state = new Dictionary<string, int>();
                foreach (var p in new[] { e.Player, e.Opponent })
                    foreach (var name in new[] { "Health", "Shield", "Burn", "Poison", "Rage", "Enraged", "Tempo" })
                        state[$"{p.Side}.{name}"] = p.V[Attr.Id(name)];
                foreach (var c in e.AllCards)
                    foreach (var name in new[] { "Cooldown", "Haste", "Slow", "Freeze", "Ammo", "Quest_1", "DamageAmount" })
                        state[$"{c.Id}.{name}"] = c.V[Attr.Id(name)];
                states.Add(state);
            },
        };
        return (engine.Run(), trace, states);
    }

    private static readonly string Damage = Act("TActionPlayerDamage", Foe);

    // 오라가 더해지지 않은 기본값으로 넣은 보드(가상 판 AI). 옆 카드 피해 +5 오라와 최대 체력 +100 오라.
    private const string NeighborDamage = """{"Id":"a","ActiveIn":"HandOnly","Prerequisites":null,"Action":{"$type":"TAuraActionCardModifyAttribute","AttributeType":"DamageAmount","Operation":"Add","Value":{"$type":"TFixedValue","Value":5.0},"Target":{"$type":"TTargetCardPositional","Origin":"Self","TargetMode":"Neighbor","IncludeOrigin":false,"Conditions":null}}}""";
    private const string MoreHealth = """{"Id":"h","ActiveIn":"HandOnly","Prerequisites":null,"Action":{"$type":"TAuraActionPlayerModifyAttribute","AttributeType":"HealthMax","Operation":"Add","Value":{"$type":"TFixedValue","Value":100.0},"Target":{"$type":"TTargetPlayerRelative","TargetMode":"Self","Conditions":null}}}""";

    private static Engine AuraBoard(bool attrsAreBase, out JsonDocument json)
    {
        json = JsonDocument.Parse("{\"w\":" + Definition(Ability(Fired, Damage))
            + ",\"b\":{\"Tiers\":{\"Bronze\":{\"AbilityIds\":[],\"AuraIds\":[\"a\",\"h\"],\"Attributes\":{}}},\"Abilities\":{},\"Auras\":{\"a\":" + NeighborDamage + ",\"h\":" + MoreHealth + "}}}");
        var stats = new Dictionary<string, int> { ["Health"] = 1000, ["HealthMax"] = 1000, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 };
        var weapon = Card("w1", "w", socket: 0, attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 10)]);
        var buffer = Card("b1", "b", socket: 1);
        weapon.AttrsAreBase = buffer.AttrsAreBase = attrsAreBase;
        return new Engine(new BattleData { Cards = [weapon, buffer], Player = new(stats), Opponent = new(stats), PlayerAttrsAreBase = attrsAreBase },
            json.RootElement, 1);
    }

    [Fact]
    public void 기본값으로_넣은_보드는_시작_때_오라를_더한다()
    {
        var engine = AuraBoard(attrsAreBase: true, out var json);
        using (json)
        {
            Assert.Equal(15, engine.Find("w1")!.V[Attr.Id("DamageAmount")]);
            Assert.Equal(1100, engine.Player.V[Attr.HealthMax]);
            Assert.Equal(1100, engine.Player.V[Attr.Health]);
            Assert.Equal(1000, engine.Opponent.V[Attr.HealthMax]);
        }
    }

    [Fact]
    public void 기록_값으로_넣은_보드는_오라가_이미_들어_있다고_본다()
    {
        // 기본(기록 값): 10과 1000을 오라 포함 값으로 보고 그대로 둔다. 가상 판 AI 보드를 이렇게 넣으면 오라가 사라진다(고치기 전 오류).
        var engine = AuraBoard(attrsAreBase: false, out var json);
        using (json)
        {
            Assert.Equal(10, engine.Find("w1")!.V[Attr.Id("DamageAmount")]);
            Assert.Equal(1000, engine.Player.V[Attr.HealthMax]);
        }
    }

    private static BattleData RecordedAuraBoard()
    {
        // 기록 값: 무기 피해 15(기본 10 + 옆 카드 오라 5), 체력 1100(기본 1000 + 오라 100).
        var stats = new Dictionary<string, int> { ["Health"] = 1100, ["HealthMax"] = 1100, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 };
        var foe = new Dictionary<string, int> { ["Health"] = 1000, ["HealthMax"] = 1000, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 };
        return new BattleData
        {
            Cards = [Card("w1", "w", socket: 0, attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 15)]), Card("b1", "b", socket: 1)],
            Player = stats, Opponent = foe,
        };
    }

    [Fact]
    public void 기본값_보드로_바꿔도_시작_값은_기록과_같다()
    {
        AuraBoard(true, out var json);
        using (json)
        {
            var based = BaseBoard.From(RecordedAuraBoard(), json.RootElement);
            Assert.Equal(10, based.Cards[0].Attrs["DamageAmount"]);
            Assert.Equal(1000, based.Player["HealthMax"]);
            var engine = new Engine(based, json.RootElement, 1);
            Assert.Equal(15, engine.Find("w1")!.V[Attr.Id("DamageAmount")]);
            Assert.Equal(1100, engine.Player.V[Attr.HealthMax]);
        }
    }

    [Fact]
    public void 기본값_보드에서_오라_카드를_빼면_그_오라만큼만_준다()
    {
        AuraBoard(true, out var json);
        using (json)
        {
            var based = BaseBoard.From(RecordedAuraBoard(), json.RootElement);
            based.Cards = [.. based.Cards.Where(c => c.Id != "b1")];
            var engine = new Engine(based, json.RootElement, 1);
            Assert.Equal(10, engine.Find("w1")!.V[Attr.Id("DamageAmount")]);
            Assert.Equal(1000, engine.Player.V[Attr.HealthMax]);
            // 기록 값에서 바로 빼면(고치기 전) 오라가 기본값에 굳어 15가 남는다.
            var recorded = RecordedAuraBoard();
            recorded.Cards = [.. recorded.Cards.Where(c => c.Id != "b1")];
            Assert.Equal(15, new Engine(recorded, json.RootElement, 1).Find("w1")!.V[Attr.Id("DamageAmount")]);
        }
    }

    [Fact]
    public void 아이템은_쿨다운이_끝난_다음_프레임에_효과를_낸다()
    {
        var (_, trace, states) = Run(
            new() { ["t"] = Definition(Ability(Fired, Damage)) },
            [Card("a", "t", attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 10)])]);
        Assert.Equal([40, 80, 120], trace.Take(3).Select(t => t.Frame));
        Assert.Equal(1000, states[39]["O.Health"]);
        Assert.Equal(990, states[40]["O.Health"]);
    }

    [Theory]
    [InlineData(0, 0, 0, 50)]
    [InlineData(1000, 0, 0, 100)]
    [InlineData(0, 1000, 0, 25)]
    [InlineData(1000, 1000, 0, 50)]
    [InlineData(1000, 0, 1000, 0)]
    [InlineData(50, 0, 0, 50)]
    [InlineData(0, 50, 0, 50)]
    [InlineData(0, 0, 50, 0)]
    public void 가속은_두_배_감속은_절반_빙결은_정지(int haste, int slow, int freeze, double expected) =>
        Assert.Equal(expected, Engine.Progress(50, haste, slow, freeze));

    [Fact]
    public void 가속해도_한_번_쓰는_데_1초는_걸린다()
    {
        var (_, _, states) = Run(
            new() { ["t"] = Definition() },
            [Card("a", "t", attrs: [("CooldownMax", 1850), ("Cooldown", 1850), ("Haste", 5000)])]);
        Assert.Equal(1758, states[0]["a.Cooldown"]);
    }

    [Fact]
    public void 멀티캐스트는_5프레임_간격으로_반복한다()
    {
        var (_, trace, _) = Run(
            new() { ["t"] = Definition(Ability(Fired, Damage)) },
            [Card("a", "t", attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 10), ("Multicast", 3)])]);
        Assert.Equal([40, 45, 50, 80], trace.Take(4).Select(t => t.Frame));
    }

    [Fact]
    public void 탄약이_없으면_쓰지_않는다()
    {
        var (_, trace, states) = Run(
            new() { ["t"] = Definition(Ability(Fired, Damage)) },
            [Card("a", "t", attrs: [("CooldownMax", 1000), ("Cooldown", 1000), ("DamageAmount", 10), ("AmmoMax", 2), ("Ammo", 2)])]);
        Assert.Equal(2, trace.Count);
        Assert.Equal(0, states[100]["a.Ammo"]);
    }

    [Fact]
    public void 화상은_10프레임마다_피해를_주고_3퍼센트씩_준다()
    {
        var (_, _, states) = Run([], [], opponent: new() { ["Burn"] = 100 });
        Assert.Equal((900, 97), (states[0]["O.Health"], states[0]["O.Burn"]));
        Assert.Equal((900, 97), (states[9]["O.Health"], states[9]["O.Burn"]));
        Assert.Equal((803, 95), (states[10]["O.Health"], states[10]["O.Burn"]));
    }

    private static string QuestDefinition(string reward) =>
        Definition(Ability(Fired, Act("TActionPlayerShieldApply", Self)))[..^1]
        + ",\"Quests\":[{\"Entries\":[{\"AttributeType\":\"Quest_1\",\"Target\":3,\"Trigger\":" + Fired
        + ",\"Update\":{\"Value\":{\"$type\":\"TFixedValue\",\"Value\":1.0}},\"Reward\":{\"Abilities\":{\"q1\":" + reward + "}}}]}]}";

    [Fact]
    public void 끝난_퀘스트는_보상_효과를_켜고_안_끝난_퀘스트는_진행값을_올린다()
    {
        var definitions = new Dictionary<string, string> { ["q"] = QuestDefinition(Ability(Fired, Damage)) };
        CardData Quest(int progress) => Card("a", "q", attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("ShieldApplyAmount", 1), ("DamageAmount", 7), ("Quest_1", progress)]);
        var (_, done, _) = Run(definitions, [Quest(3)]);
        Assert.Contains(done, t => t.Type == "TActionPlayerDamage");
        var (_, open, states) = Run(definitions, [Quest(1)]);
        Assert.DoesNotContain(open, t => t.Type == "TActionPlayerDamage");
        Assert.Equal(2, states[45]["a.Quest_1"]);
    }

    [Fact]
    public void 쓰러지면_사망_시_부활이_체력을_회복량으로_맞추고_전투가_이어진다()
    {
        var died = """{"$type":"TTriggerOnPlayerDied","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self"}}""";
        var definitions = new Dictionary<string, string>
        {
            ["hit"] = Definition(Ability(Fired, Damage)),
            ["rev"] = Definition(Ability(died, Act("TActionPlayerReviveHeal", Self))),
        };
        var (result, _, states) = Run(definitions,
            [Card("o", "hit", false, attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 50)]),
             Card("r", "rev", attrs: [("HealAmount", 300)])],
            player: new() { ["Health"] = 10 });
        Assert.Equal(300, states[40]["P.Health"]);
        Assert.True(result.Frames > 41);
    }

    [Fact]
    public void 정해진_인챈트는_붙일_수_있는_카드에만_붙는다()
    {
        var target = """{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":true,"Conditions":{"$type":"TCardConditionalEnchantmentEligible","Enchantment":"Heavy"}}""";
        var enchant = """{"$type":"TActionCardEnchant","Enchantment":"Heavy","PreventOverride":false,"Target":""" + target + "}";
        var heavy = Definition(Ability(Fired, Damage))[..^1]
            + ",\"Enchantments\":{\"Heavy\":{\"Attributes\":{\"DamageAmount\":7},\"Abilities\":{},\"Auras\":{},\"Tags\":[],\"HiddenTags\":[]}}}";
        var (_, _, states) = Run(
            new() { ["e"] = Definition(Ability(Fired, enchant)), ["w"] = heavy, ["x"] = Definition(Ability(Fired, Damage)) },
            [Card("a", "e", attrs: [("CooldownMax", 1000), ("Cooldown", 1000)]),
             Card("b", "w", socket: 2, attrs: [("CooldownMax", 9000), ("Cooldown", 9000), ("DamageAmount", 3)]),
             Card("c", "x", socket: 4, attrs: [("CooldownMax", 9000), ("Cooldown", 9000), ("DamageAmount", 3)])]);
        Assert.Equal(10, states[30]["b.DamageAmount"]);
        Assert.Equal(3, states[30]["c.DamageAmount"]);
    }

    [Fact]
    public void 날기_시작할_때_발동은_두_이름_모두_같다()
    {
        var fly = """{"$type":"TActionCardFlyingStart","Target":{"$type":"TTargetCardSelf"}}""";
        foreach (var name in new[] { "TTriggerOnCardStartsFlying", "TTriggerOnCardStartedFlying" })
        {
            var started = "{\"$type\":\"" + name + "\",\"Subject\":{\"$type\":\"TTargetCardSelf\"}}";
            var (_, trace, _) = Run(
                new() { ["f"] = Definition(Ability(Fired, fly), Ability(started, Damage)) },
                [Card("a", "f", attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 5)])]);
            Assert.Contains(trace, t => t.Type == "TActionPlayerDamage");
        }
    }

    [Fact]
    public void 속성_비교_전제는_자기_카드의_두_속성을_비교한다()
    {
        var greater = """[{"$type":"TPrerequisiteCardAttributeComparator","Subject":{"$type":"TTargetCardSelf"},"Attribute":"Custom_1","AttributeOther":"Custom_2","Comparison":"GreaterThan"}]""";
        var definitions = new Dictionary<string, string> { ["g"] = Definition(Ability(Fired, Damage, prerequisites: greater)) };
        CardData Gun(int one, int two) => Card("a", "g", attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 5), ("Custom_1", one), ("Custom_2", two)]);
        Assert.Contains(Run(definitions, [Gun(3, 2)]).Trace, t => t.Type == "TActionPlayerDamage");
        Assert.DoesNotContain(Run(definitions, [Gun(2, 2)]).Trace, t => t.Type == "TActionPlayerDamage");
    }

    [Fact]
    public void 피해를_받으면_피해_시_발동이_나간다()
    {
        var damaged = """{"$type":"TTriggerOnPlayerDamaged","Subject":{"$type":"TTargetPlayerRelative","TargetMode":"Self"},"ComparisonAmount":0,"ComparisonOperator":"GreaterThan"}""";
        var definitions = new Dictionary<string, string> { ["hit"] = Definition(Ability(Fired, Damage)), ["back"] = Definition(Ability(damaged, Damage)) };
        var opponent = Card("o", "hit", false, attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 5)]);
        var alone = Run(definitions, [opponent]).Trace.Count(t => t.Type == "TActionPlayerDamage");
        var both = Run(definitions, [opponent, Card("b", "back", attrs: [("DamageAmount", 3)])]).Trace.Count(t => t.Type == "TActionPlayerDamage");
        Assert.True(alone > 0);
        Assert.True(both > alone);
    }

    /// <summary>쓰면 자기 자신을 "y"로 바꾸는 카드와, 등급별 피해가 다른 "y" 정의.</summary>
    private static WinRange TransformRange(int bronzeDamage, int goldDamage) =>
        TransformRange(["y"], ("y", [("Bronze", bronzeDamage), ("Gold", goldDamage)]));

    /// <summary>쓰면 자기 자신(Gold)을 ids 중 하나로 바꾸는 카드. targets는 바뀔 카드마다 등급별 피해.</summary>
    private static WinRange TransformRange(string[] ids, params (string Id, (string Tier, int Damage)[] Tiers)[] targets)
    {
        var (battle, cards) = TransformBattle(ids, targets);
        return WinRange.Compute(battle, cards, 20);
    }

    private static (BattleData Battle, JsonElement Cards) TransformBattle(string[] ids, params (string Id, (string Tier, int Damage)[] Tiers)[] targets)
    {
        var transform = """{"$type":"TActionCardTransform","Target":{"$type":"TTargetCardSelf"},"SpawnContext":{"$type":"TSpawnContextQuery","SelectionMethod":"Sequential","Limit":{"$type":"TFixedValue","Value":1.0},"Groups":[{"$type":"TSpawnGroup","Filters":[{"$type":"TSpawnFilterIdList","Ids":IDS}],"SelectionMethod":"Random","RandomWeight":0}],"Behaviors":[]}}"""
            .Replace("IDS", "[" + string.Join(",", ids.Select(i => $"\"{i}\"")) + "]");
        string Target(string id, (string Tier, int Damage)[] tiers) =>
            "{\"Type\":\"Item\",\"InternalName\":\"" + id + "\",\"Size\":\"Small\",\"StartingTier\":\"" + tiers[0].Tier + "\",\"Tags\":[],\"HiddenTags\":[],\"Heroes\":[],\"Tiers\":{"
            + string.Join(",", tiers.Select((t, n) => $"\"{t.Tier}\":{{\"AbilityIds\":[\"0\"],\"AuraIds\":[],\"Attributes\":{{" + (n == 0 ? "\"CooldownMax\":1000,\"Multicast\":1," : "") + $"\"DamageAmount\":{t.Damage}}}}}"))
            + "},\"Abilities\":{\"0\":" + Ability(Fired, Damage) + "},\"Auras\":{}}";
        var definitions = new Dictionary<string, string> { ["x"] = Definition(Ability(Fired, transform)).Replace("\"Bronze\":", "\"Gold\":"), ["o"] = Definition(Ability(Fired, Damage)) };
        foreach (var (id, tiers) in targets)
            definitions[id] = Target(id, tiers);
        using var json = JsonDocument.Parse("{" + string.Join(",", definitions.Select(d => $"\"{d.Key}\":{d.Value}")) + "}");
        var me = Card("x", "x", attrs: [("CooldownMax", 1000), ("Cooldown", 1000)]);
        me.Tier = "Gold";
        var stats = new Dictionary<string, int> { ["Health"] = 1000, ["HealthMax"] = 1000, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 };
        var battle = new BattleData
        {
            Cards = [me, Card("o", "o", false, attrs: [("CooldownMax", 1000), ("Cooldown", 1000), ("DamageAmount", 50)])],
            Player = new(stats), Opponent = new(stats),
        };
        return (battle, json.RootElement.Clone());
    }

    [Fact]
    public void 결과에_닿은_가정_칸이_같은_가정끼리는_결과가_같다()
    {
        // 바뀔 카드 둘 중 하나는 Gold가 없어 「다시 뽑기」 가정도 읽힌다.
        var (battle, cards) = TransformBattle(["y", "z"], ("y", [("Bronze", 500), ("Gold", 900)]), ("z", [("Bronze", 300)]));
        var all = TransformAssumption.All.SelectMany(a => new[] { a, a with { RedrawMissingTier = true } }).ToList();
        for (var seed = 1; seed <= 20; seed++)
        {
            var runs = all.Select(a => (A: a, R: Engine.Simulate(battle, cards, seed, a))).ToList();
            Assert.Contains(runs, x => x.R.Transformed);
            foreach (var (a, ra) in runs)
            {
                Assert.Equal(0, ra.AssumptionReads & TransformAssumption.ReadEnchant); // 원래 카드에 인챈트가 없음
                foreach (var (b, rb) in runs.Where(x => x.A.SameOn(a, ra.AssumptionReads)))
                    Assert.Equal((ra.Outcome, ra.Frames, ra.Reason), (rb.Outcome, rb.Frames, rb.Reason));
            }
        }
    }

    [Fact]
    public void 변신_가정_조합이_모두_같은_승패면_판정한다()
    {
        var range = TransformRange(500, 900);
        Assert.True(range.TransformedRuns == 20, string.Join(" / ", range.Results.Select(r => $"{r.Outcome} {r.Reason}").Distinct()));
        Assert.Equal(8, range.Combos.Count);
        Assert.False(range.Split);
        Assert.Equal(1.0, range.MinWinRate);
    }

    [Fact]
    public void 물려받을_등급이_없고_바뀔_카드가_하나면_가장_가까운_등급으로_계산하고_따로_센다()
    {
        // 원래 Gold, 새 카드는 Bronze·Silver만 있다. 「원래 등급」 조합은 가장 가까운 Silver(900)로 나온다.
        var range = TransformRange(["y"], ("y", [("Bronze", 500), ("Silver", 900)]));
        Assert.Equal(0.0, range.UnsupportedRate);
        Assert.Equal(20, range.SingleTierRuns);
        Assert.Equal(8, range.Combos.Count);
        Assert.False(range.Split);
    }

    [Fact]
    public void 물려받을_등급이_없으면_그_등급을_가진_후보로_다시_뽑는_가정도_돌린다()
    {
        // y에는 Gold가 없고(가장 가까운 Silver 1), z에는 Gold(900)가 있다. 다시 뽑으면 늘 z라 이기고, y가 나오면 진다.
        var range = TransformRange(["y", "z"], ("y", [("Bronze", 1), ("Silver", 1)]), ("z", [("Bronze", 1), ("Gold", 900)]));
        Assert.Equal(0, range.SingleTierRuns);
        Assert.Contains(range.Combos, c => c.Assumption.RedrawMissingTier && c.WinRate == 1.0);
        Assert.True(range.Split);
    }

    [Fact]
    public void 변신_가정_조합끼리_승패가_갈리면_판단_불가다()
    {
        // 원래 등급(Gold)을 이어받으면 이기고, 새 카드 시작 등급(Bronze)이면 진다.
        var range = TransformRange(1, 900);
        Assert.True(range.Split);
        Assert.Equal(0.0, range.MinWinRate);
        Assert.Equal(1.0, range.MaxWinRate);
    }

    [Fact]
    public void 화상_제거는_제거량만큼_줄이고_0_아래로_내리지_않는다()
    {
        var definitions = new Dictionary<string, string>
        {
            ["r"] = Definition(Ability(Fired, Act("TActionPlayerBurnRemove", Self)), Ability(Fired, Act("TActionPlayerPoisonRemove", Self))),
        };
        var card = Card("a", "r", attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("BurnRemoveAmount", 20), ("PoisonRemoveAmount", 50)]);
        var (_, _, states) = Run(definitions, [card], player: new() { ["Burn"] = 30, ["Poison"] = 30, ["Health"] = 900 });
        var (_, _, baseline) = Run([], [], player: new() { ["Burn"] = 30, ["Poison"] = 30, ["Health"] = 900 });
        Assert.Equal(baseline[45]["P.Burn"] - 20, states[45]["P.Burn"]);
        Assert.Equal(0, states[45]["P.Poison"]);
    }

    [Fact]
    public void 작은_회복도_화상을_적어도_1_줄인다()
    {
        // 화상 8에 회복 5: 5%는 0.25라 반올림하면 0이지만, 실제로는 8 → 7(62e5 82프레임).
        var (_, _, states) = Run(
            new() { ["h"] = Definition(Ability(Fired, Act("TActionPlayerHeal", Self))) },
            [Card("a", "h", attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("HealAmount", 5)])],
            player: new() { ["Burn"] = 8, ["Health"] = 500 });
        var (_, _, baseline) = Run([], [], player: new() { ["Burn"] = 8, ["Health"] = 500 });
        // 화상이 10프레임마다 스스로 줄어드는 것과 겹치지 않게, 회복이 없을 때와 비교한다.
        Assert.Equal(baseline[45]["P.Burn"] - 1, states[45]["P.Burn"]);
    }

    [Fact]
    public void 화상은_방어막에_절반만_들어가고_1이면_멈춘다()
    {
        var (_, _, states) = Run([], [], opponent: new() { ["Burn"] = 7, ["Shield"] = 1000 });
        Assert.Equal((1000, 997, 6), (states[0]["O.Health"], states[0]["O.Shield"], states[0]["O.Burn"]));
        (_, _, states) = Run([], [], opponent: new() { ["Burn"] = 1, ["Shield"] = 1000 });
        Assert.Equal((1000, 1), (states[10]["O.Shield"], states[10]["O.Burn"]));
    }

    [Fact]
    public void 독은_20프레임마다_방어막을_무시한다()
    {
        var (_, _, states) = Run([], [], opponent: new() { ["Poison"] = 30, ["Shield"] = 500 });
        Assert.Equal((970, 500, 30), (states[19]["O.Health"], states[19]["O.Shield"], states[19]["O.Poison"]));
        Assert.Equal(940, states[20]["O.Health"]);
    }

    [Fact]
    public void 회복은_화상과_독을_회복량의_5퍼센트만큼_줄인다()
    {
        var (_, _, states) = Run(
            new() { ["t"] = Definition(Ability(FightStarted, Act("TActionPlayerHeal", Self))) },
            [Card("a", "t", attrs: [("HealAmount", 90)])], player: new() { ["Poison"] = 192 });
        Assert.Equal(188, states[0]["P.Poison"]);
    }

    [Fact]
    public void 치명타는_사용_한_번에_한_번_굴려_모든_효과에_적용한다()
    {
        var definitions = new Dictionary<string, string>
        {
            ["t"] = Definition(Ability(Fired, Damage), Ability(Fired, Act("TActionPlayerShieldApply", Self))),
        };
        var crits = 0;
        for (var seed = 0; seed < 200; seed++)
        {
            var (_, _, states) = Run(
                definitions,
                [Card("a", "t", attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 10), ("ShieldApplyAmount", 10), ("CritChance", 50)])],
                seed);
            Assert.Equal(1000 - states[40]["O.Health"], states[40]["P.Shield"]);
            crits += states[40]["P.Shield"] == 20 ? 1 : 0;
        }
        Assert.InRange(crits, 70, 130);
    }

    [Fact]
    public void 감속_이벤트는_대상마다_나고_같은_효과는_5프레임_간격으로_나간다()
    {
        const string hand = """{"$type":"TTargetCardSection","TargetSection":"SelfHand"}""";
        var definitions = new Dictionary<string, string>
        {
            ["slow"] = Definition(
                Ability(FightStarted, Act("TActionCardSlow", """{"$type":"TTargetCardSection","TargetSection":"OpponentHand"}""")),
                Ability($$"""{"$type":"TTriggerOnCardPerformedSlow","Subject":{{hand}}}""", Act("TActionPlayerShieldApply", Self))),
            ["dummy"] = Definition(),
        };
        var (_, trace, _) = Run(definitions,
        [
            Card("a", "slow", attrs: [("SlowAmount", 1000), ("ShieldApplyAmount", 5)]),
            Card("x", "dummy", false, 0), Card("y", "dummy", false, 1), Card("z", "dummy", false, 2),
        ]);
        Assert.Equal([1, 6, 11], trace.Where(t => t.Type == "TActionPlayerShieldApply").Select(t => t.Frame));
    }

    [Fact]
    public void 조건은_이벤트가_난_순간에_판정한다()
    {
        const string self = """{"$type":"TTargetCardSelf"}""";
        const string used = """{"$type":"TTriggerOnItemUsed","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfHand"}}""";
        const string first = """[{"$type":"TPrerequisiteCardCount","Subject":{"$type":"TTargetCardSelf","Conditions":{"$type":"TCardConditionalAttribute","Attribute":"Custom_0","ComparisonOperator":"Equal","ComparisonValue":{"$type":"TFixedValue","Value":0}}},"Comparison":"Equal","Amount":1}]""";
        var count = $$"""{"$type":"TActionCardModifyAttribute","AttributeType":"Custom_0","Operation":"Add","Value":{"$type":"TFixedValue","Value":1},"Target":{{self}}}""";
        var (_, trace, _) = Run(
            new()
            {
                ["once"] = Definition(Ability(used, count, "Immediate"), Ability(used, Act("TActionPlayerShieldApply", Self), prerequisites: first)),
                ["t"] = Definition(Ability(Fired, Damage)),
            },
            [
                Card("a", "once", attrs: [("Custom_0", 0), ("ShieldApplyAmount", 5)]),
                Card("b", "t", socket: 1, attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 1)]),
            ]);
        Assert.Equal([41], trace.Where(t => t.Type == "TActionPlayerShieldApply").Select(t => t.Frame));
    }

    [Fact]
    public void 분노는_100에서_5초_동안_유지된다()
    {
        var (_, _, states) = Run(
            new() { ["t"] = Definition(Ability(Fired, Act("TActionPlayerRageApply", Self))) },
            [Card("a", "t", attrs: [("CooldownMax", 10000), ("Cooldown", 1000), ("RageApplyAmount", 120)])]);
        var start = states.FindIndex(s => s["P.Enraged"] == 1);
        Assert.Equal(20, start);
        Assert.All(states.Skip(start).Take(100), s => Assert.Equal((1, 100), (s["P.Enraged"], s["P.Rage"])));
        Assert.Equal((0, 0), (states[start + 100]["P.Enraged"], states[start + 100]["P.Rage"]));
    }

    [Fact]
    public void 모래폭풍은_30초에_시작해_점점_세진다()
    {
        var (result, _, states) = Run([], [], player: new() { ["Health"] = 500, ["HealthMax"] = 500 });
        Assert.Equal(1000, states[599]["O.Health"]);
        Assert.Equal(999, states[600]["O.Health"]);
        Assert.Equal(990, states[640]["O.Health"]);
        Assert.Equal(987, states[643]["O.Health"]);
        Assert.Equal(Outcome.OpponentWins, result.Outcome);
    }

    [Fact]
    public void 모르는_효과는_추측하지_않고_계산_불가로_끝낸다()
    {
        var (result, _, _) = Run(
            new() { ["t"] = Definition(Ability(FightStarted, Act("TActionCardTransform", """{"$type":"TTargetCardSelf"}"""))) },
            [Card("a", "t")]);
        Assert.Equal(Outcome.Unsupported, result.Outcome);
        Assert.Equal("효과 TActionCardTransform", result.Reason);
    }

    private const string SelfCard = """{"$type":"TTargetCardSelf"}""";
    private const string FoeHand = """{"$type":"TTargetCardSection","TargetSection":"OpponentHand"}""";
    private const string OwnHand = """{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":true}""";

    [Fact]
    public void 파괴된_카드는_쓰이지_않고_가속이_사라진다()
    {
        var (_, trace, states) = Run(
            new() { ["d"] = Definition(Ability(FightStarted, Act("TActionCardDisable", FoeHand))), ["t"] = Definition(Ability(Fired, Damage)) },
            [Card("a", "d", attrs: [("DisableTargets", 1)]),
             Card("b", "t", false, attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 10), ("Haste", 1000)])]);
        Assert.DoesNotContain(trace, t => t.Type == "TActionPlayerDamage");
        Assert.Equal(0, states[5]["b.Haste"]);
        Assert.Equal(1000, states[300]["P.Health"]);
    }

    [Fact]
    public void 파괴_직전_효과는_파괴된_뒤에도_나간다()
    {
        var before = """{"$type":"TTriggerOnBeforeCardDestroyed","Subject":{"$type":"TTargetCardSelf"}}""";
        var (_, _, states) = Run(
            new() { ["t"] = Definition(Ability(FightStarted, Act("TActionCardDisable", SelfCard)), Ability(before, Damage, "Immediate")) },
            [Card("a", "t", attrs: [("DisableTargets", 1), ("DamageAmount", 100)])]);
        Assert.Equal(900, states[5]["O.Health"]);
    }

    [Fact]
    public void 수리하면_다시_살아나고_쿨다운이_처음부터_시작한다()
    {
        var (_, trace, states) = Run(
            new()
            {
                ["d"] = Definition(Ability(FightStarted, Act("TActionCardDisable", """{"$type":"TTargetCardSection","TargetSection":"SelfHand","ExcludeSelf":true}"""))),
                ["r"] = Definition(Ability(Fired, Act("TActionCardRepair", OwnHand))),
                ["t"] = Definition(Ability(Fired, Damage)),
            },
            [Card("x", "d", attrs: [("DisableTargets", 1)]),
             Card("r", "r", socket: 2, attrs: [("CooldownMax", 3000), ("Cooldown", 3000), ("RepairTargets", 1)]),
             Card("b", "t", socket: 1, attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 10)])]);
        // 3초(60프레임)에 수리되고, 그때부터 2초 뒤에 처음 쓴다.
        Assert.Equal(101, trace.First(t => t.Type == "TActionPlayerDamage").Frame);
    }

    [Fact]
    public void 카드가_모래폭풍을_일으키면_그_자리에서_시작한다()
    {
        var (_, _, states) = Run(
            new() { ["s"] = Definition(Ability(Fired, Act("TActionCardBeginSandstorm", SelfCard))) },
            [Card("a", "s", attrs: [("CooldownMax", 5000), ("Cooldown", 5000)])]);
        Assert.Equal(1000, states[99]["O.Health"]);
        Assert.Equal(999, states[100]["O.Health"]);
        Assert.Equal(998, states[105]["O.Health"]);
    }

    [Fact]
    public void 몬스터_전투에서만_나는_효과는_걸지_않는다()
    {
        var pve = """{"$type":"TTriggerOnFightStarted","CombatType":"PVE"}""";
        var pvp = """{"$type":"TTriggerOnFightStarted","CombatType":"PVP"}""";
        var (_, _, states) = Run(
            new() { ["t"] = Definition(Ability(pve, Damage), Ability(pvp, Damage)) },
            [Card("a", "t", attrs: [("DamageAmount", 10)])]);
        Assert.Equal(990, states[5]["O.Health"]);
    }

    [Fact]
    public void 남은_쿨다운이_최대값보다_길면_최대값에서_시작한다()
    {
        var (_, trace, _) = Run(
            new() { ["t"] = Definition(Ability(Fired, Damage)) },
            [Card("a", "t", attrs: [("CooldownMax", 2000), ("Cooldown", 6000), ("DamageAmount", 10)])]);
        Assert.Equal(40, trace.First().Frame);
    }

    [Fact]
    public void 멀티캐스트의_즉시_효과는_사용_순간_횟수만큼_나간다()
    {
        var count = Act("TActionPlayerShieldApply", Self);
        var (_, trace, _) = Run(
            new() { ["t"] = Definition(Ability(Fired, count, "Immediate"), Ability(Fired, Damage)) },
            [Card("a", "t", attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("Multicast", 2), ("ShieldApplyAmount", 1), ("DamageAmount", 1)])]);
        Assert.Equal([39, 39], trace.Where(t => t.Type == "TActionPlayerShieldApply").Take(2).Select(t => t.Frame));
        Assert.Equal([40, 45], trace.Where(t => t.Type == "TActionPlayerDamage").Take(2).Select(t => t.Frame));
    }

    [Fact]
    public void 날던_카드가_파괴되면_비행을_멈출_때_효과가_나간다()
    {
        var stopped = """{"$type":"TTriggerOnCardStoppedFlying","Subject":{"$type":"TTargetCardSection","TargetSection":"SelfHand"}}""";
        var (_, trace, _) = Run(
            new()
            {
                ["d"] = Definition(Ability(Fired, Act("TActionCardDisable", FoeHand))),
                ["f"] = Definition(Ability(stopped, Damage)),
            },
            [Card("x", "d", attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DisableTargets", 1)]),
             Card("b", "f", false, attrs: [("CooldownMax", 9000), ("Cooldown", 9000), ("Flying", 1)]),
             Card("w", "f", false, socket: 2, attrs: [("DamageAmount", 5)])]);
        // 파괴된 b가 아니라 살아 있는 w의 효과가 다음 프레임에 나간다.
        Assert.Equal(41, trace.First(t => t.Type == "TActionPlayerDamage").Frame);
    }

    [Fact]
    public void Tempo는_21프레임마다_1씩_오른다()
    {
        var (_, _, states) = Run([], [], 3, player: new() { ["TempoGainCooldownMax"] = 1000, ["Tempo"] = 0 });
        var gains = Enumerable.Range(1, 80).Where(f => Tempo(states[f]) > Tempo(states[f - 1])).ToList();
        Assert.InRange(gains[0], 1, 20);
        Assert.Equal([21, 21], gains.Zip(gains.Skip(1), (a, b) => b - a).Take(2));
        static int Tempo(Dictionary<string, int> s) => s["P.Tempo"];
    }

    [Fact]
    public void 같은_시드는_같은_결과를_낸다()
    {
        var definitions = new Dictionary<string, string> { ["t"] = Definition(Ability(Fired, Damage)) };
        SimulationResult Once() => Run(definitions,
        [
            Card("a", "t", attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 50), ("CritChance", 50)]),
            Card("b", "t", false, attrs: [("CooldownMax", 2000), ("Cooldown", 2000), ("DamageAmount", 50), ("CritChance", 50)]),
        ], 7).Result;
        Assert.Equal(Once(), Once());
    }

    [Fact]
    public void 기본값_보드에서_카드_자체_쿨다운_감소_5퍼센트가_시작_값에_든다()
    {
        // 오라 없이 카드에 PercentCooldownReduction 5만 있는 기본값 보드: 3000 → 2850(8c38 Darts는 2849, 게임 반올림 차이).
        using var cards = JsonDocument.Parse("""{"x":{"Tiers":{"Bronze":{"AbilityIds":[],"AuraIds":[],"Attributes":{}}},"Abilities":{},"Auras":{}}}""");
        var battle = new BattleData
        {
            Player = new() { ["Health"] = 100, ["HealthMax"] = 100 }, PlayerAttrsAreBase = true,
            Opponent = new() { ["Health"] = 100, ["HealthMax"] = 100 }, OpponentAttrsAreBase = true,
            Cards = [new CardData { Id = "c", Template = "x", Name = "x", Type = "Item", IsPlayer = true, Socket = 0, AttrsAreBase = true,
                Attrs = new() { ["CooldownMax"] = 3000, ["Cooldown"] = 3000, ["PercentCooldownReduction"] = 5 } }],
        };
        var engine = new Engine(battle, cards.RootElement, 1);
        Assert.InRange(engine.Find("c")!.V[Attr.CooldownMax], 2849, 2850);
    }
}
