using RunAi;
using Xunit;

namespace RunAi.Tests;

/// <summary>
/// 게임이 내려받은 카드 자료(local/GameData.db, `dotnet run --project src/RunAi -- prepare`로 복사)가 있어야 하는 시험.
/// </summary>
public class GameDataTests
{
    private static readonly Lazy<GameData> Data = new(() =>
    {
        var path = Path.Combine(Root(), "local", "GameData.db");
        Assert.True(File.Exists(path), "먼저 prepare로 local/GameData.db를 만드세요.");
        return new GameData(path);
    });

    [Fact]
    public void EconomyGainMatchesCardText()
    {
        // Caviar: 하루 시작마다 자기 판매가 +Custom_0(Silver 1, Gold 2). 모드 ShopCardTraits.Gain과 같은 판정이어야 한다.
        const string caviar = "f9015c36-ce33-4405-97f3-4acb6b9a4f8e";
        Assert.True(EconomyGainJson.IsEconomy(Data.Value, caviar));
        var silver = EconomyGainJson.Gain(Data.Value, caviar, 1);
        var gold = EconomyGainJson.Gain(Data.Value, caviar, 2);
        Assert.Equal(BazaarPlusPlus.Game.ChoiceGuide.EconomyEarn.SellPerDay, silver?.Earn);
        Assert.Equal(1, silver?.Amount);
        Assert.Equal(2, gold?.Amount);
    }

    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "split.json")) && Directory.Exists(Path.Combine(dir.FullName, "decode")))
                return dir.FullName;
        throw new DirectoryNotFoundException();
    }

    internal static GameData Shared => Data.Value;

    internal static Rules MakeRules() => new(Data.Value, new OpponentPool([new Opponent { Label = "빈 보드", Day = 1, Attributes = new() { ["Health"] = 1, ["HealthMax"] = 1 } }]));

    internal sealed class Always(bool win) : IFighter
    {
        public int Count;
        public FightOutcome Fight(RunState run, Opponent opponent, Random rng)
        {
            Count++;
            return new(win);
        }
    }

    [Fact]
    public void Standard_prices_follow_the_game_mode_table()
    {
        Assert.Equal(2, Data.Value.Price("Item", 1, 0, buy: true));
        Assert.Equal(16, Data.Value.Price("Item", 2, 2, buy: true));
        Assert.Equal(1, Data.Value.Price("Item", 1, 0, buy: false));
        Assert.Equal(5, Data.Value.Price("Skill", 2, 0, buy: true));
    }

    [Theory]
    [InlineData("8ece0ce0-1b20-41da-a3d9-262f2038af58", 7)] // Invest in Yourself (Day 3-4): 수입 +2
    [InlineData("036ce025-fc8a-4924-b1bd-a4f6f470ebc7", 4)] // Borrow (Day 1-2): 수입 −1
    public void Income_encounters_change_income(string template, int income)
    {
        var rules = MakeRules();
        var s = rules.NewRun("Jules", new Random(1));
        s.Offers[0] = new Offer("Encounter", template, "", 0, 0);
        rules.Apply(s, new GameAction("Encounter", 0), new Always(true), new Random(1));
        Assert.Equal(income, s.Income);
    }

    [Fact]
    public void New_run_starts_with_recorded_values_and_three_encounters()
    {
        var s = MakeRules().NewRun("Jules", new Random(1));
        Assert.Equal((15, 5, 20, 300, 1), (s.Gold, s.Income, s.Prestige, s.HealthMax, s.Level));
        Assert.Equal(Phase.Choice, s.Phase);
        Assert.Equal(3, s.Offers.Count);
    }

    [Fact]
    public void Losing_every_pvp_uses_fates_once_then_ends()
    {
        var rules = MakeRules();
        var r = Runner.Play(rules, new RandomAgent(), new Always(false), 3, "Karnok");
        Assert.True(r.Finished);
        Assert.Equal(0, r.Victories);
        // 명성 20: 1+2+3+4+5=15, 6일째 패배로 0 이하 → 운명(1) → 7일째 패배로 끝. 근거: 기록 명성 변화 -Day.
        Assert.Equal(7, r.Defeats);
    }

    [Fact]
    public void Winning_every_pvp_ends_at_ten_victories()
    {
        var r = Runner.Play(MakeRules(), new RandomAgent(), new Always(true), 5, "Jules");
        Assert.True(r.Finished);
        Assert.Equal(Rules.VictoriesToWin, r.Victories);
        Assert.Equal(0, r.Illegal);
    }

    [Fact]
    public void Random_runs_finish_without_illegal_moves()
    {
        var rules = MakeRules();
        for (var seed = 1; seed <= 20; seed++)
        {
            var r = Runner.Play(rules, new RandomAgent(), new CoinFighter(), seed, seed % 2 == 0 ? "Jules" : "Karnok");
            Assert.True(r.Finished, $"시드 {seed}가 {r.Steps}걸음에서 멈춤");
            Assert.Equal(0, r.Illegal);
        }
    }

    [Fact]
    public void Level_up_happens_at_eight_experience()
    {
        var rules = MakeRules();
        var s = rules.NewRun("Jules", new Random(2));
        var rng = new Random(2);
        var fighter = new Always(true);
        // 시작 경험치 2 + 시간마다 1: 6시간이 지나면 8이 되어 레벨 2.
        while (s.Day == 1 && s.Phase != Phase.Done)
        {
            var legal = rules.Legal(s).Where(a => a.Kind is "Encounter" or "Exit").ToList();
            rules.Apply(s, legal.Count > 0 ? legal[0] : rules.Legal(s)[0], fighter, rng);
        }
        Assert.True(s.Level >= 2);
    }

    [Theory]
    // 기록 레벨업 화면: Jules는 Lv3에 Chef Brolin만, Lv4에 B1&B2와 Silver item. 다른 영웅용 Bronze item은 받지 않는다.
    [InlineData("Jules", 3, "Chef Brolin (Level Up)", "Bronze item (Level Up)")]
    [InlineData("Jules", 4, "Silver item (Level Up)", "Argenta (Level Up)")]
    // Core Initialization은 Dooley 카드라 Jules에게 나오지 않는다(기록 Jules Lv3 화면 3/3이 Chef Brolin 1장).
    [InlineData("Jules", 3, "Chef Brolin (Level Up)", "Core Initialization")]
    [InlineData("Hero8", 3, "Add a Random Note", "Bronze item (Level Up)")]
    // Karnok: None 묶음(Dooley·Jules·Hero8가 아닐 때)은 통과하지만 Bronze item 카드의 영웅 칸에 Karnok이 없어 받지 않는다.
    // 영웅 칸에 Karnok이 있는 Tool Up (Bronze)는 받는다. 기록에 Karnok Lv3 화면이 없어 카드 자료로만 정한 기대값(미확인).
    [InlineData("Karnok", 3, "Tool Up (Bronze) (Level Up)", "Bronze item (Level Up)")]
    public void Level_up_rewards_follow_the_hero_and_the_previous_level_row(string hero, int newLevel, string expected, string absent)
    {
        var rules = MakeRules();
        var s = rules.NewRun(hero, new Random(3));
        s.Level = newLevel - 1;
        s.Xp = Rules.XpPerLevel;
        s.Pending.Clear();
        rules.CheckLevel(s, new Random(3));
        Assert.Equal(newLevel, s.Level);
        var names = s.Pending.SelectMany(p => p.Offers).Select(o => o.Name).ToList();
        Assert.Contains(names, n => n.StartsWith(expected));
        Assert.DoesNotContain(absent, names);
    }

    [Fact]
    public void Level_up_offers_stop_at_the_table_limit()
    {
        // 레벨업 표는 묶음을 순서대로 합쳐 Limit개(대부분 4개)까지 낸다. 기록 레벨업 첫 화면 57개 모두 4장 이하.
        var rules = MakeRules();
        foreach (var hero in new[] { "Jules", "Karnok", "Hero8" })
            for (var level = 2; level <= 15; level++)
            {
                var s = rules.NewRun(hero, new Random(level));
                s.Level = level - 1;
                s.Xp = Rules.XpPerLevel;
                s.Pending.Clear();
                rules.CheckLevel(s, new Random(level));
                var limit = (int)Data.Value.LevelUps[level - 1].GetProperty("Rewards").GetProperty("Limit").GetProperty("Value").GetDouble();
                Assert.All(s.Pending, p => Assert.InRange(p.Offers.Count, 1, limit));
            }
    }

    [Fact]
    public void Jules_starts_with_one_diamond_stove_or_cooler_on_an_open_socket()
    {
        const string stove = "c017c0dd-af3c-47e0-b510-3661d9dcd7f2", cooler = "d5515ae3-b98d-4272-8add-82f441969ffe";
        var rules = MakeRules();
        for (var seed = 1; seed <= 20; seed++)
        {
            var s = rules.NewRun("Jules", new Random(seed));
            var e = Assert.Single(s.SocketEffects);
            Assert.Contains(e.Template, new[] { stove, cooler });
            Assert.Equal(3, e.Tier);
            Assert.Contains(e.Socket, Rules.UnlockedSockets(1));
            Assert.Equal("SocketEffect", e.Type);
        }
        Assert.Empty(rules.NewRun("Karnok", new Random(1)).SocketEffects);
    }

    [Fact]
    public void Karnok_starts_with_karnoks_rage()
    {
        var s = MakeRules().NewRun("Karnok", new Random(1));
        var rage = Assert.Single(s.Skills);
        Assert.Equal("Karnok's Rage", rage.Name);
        Assert.Equal(3, rage.Tier);
        Assert.Empty(MakeRules().NewRun("Jules", new Random(1)).Skills);
    }

    [Fact]
    public void Socket_effects_reach_the_battle_board()
    {
        var rules = MakeRules();
        var s = rules.NewRun("Jules", new Random(1));
        var battle = new EngineFighter(Data.Value).Build(s, new Opponent { Label = "빈 보드", Day = 1, Attributes = new() { ["Health"] = 1, ["HealthMax"] = 1 } });
        var card = Assert.Single(battle.Cards, c => c.Type == "SocketEffect");
        Assert.Equal(s.SocketEffects[0].Socket, card.Socket);
        Assert.True(card.IsPlayer);
    }

    [Fact]
    public void Chef_brolin_add_stove_adds_a_second_socket_effect()
    {
        var rules = MakeRules();
        var fighter = new Always(true);
        var rng = new Random(5);
        var s = rules.NewRun("Jules", new Random(5));
        var steps = 0;
        var picked = false;
        var seen = new List<string>();
        while (s.Phase != Phase.Done && s.Level < 4 && steps++ < 2000)
        {
            var legal = rules.Legal(s);
            if (s.Level >= 3)
                seen.Add($"{s.Phase}:{string.Join(",", s.Offers.Select(o => o.Name))}");
            var want = legal.FirstOrDefault(a => a.Kind is "Pick" or "Buy" && a.Index >= 0
                && s.Offers[a.Index].Name is "Chef Brolin (Level Up)" or "[EncounterStep] Add Stove");
            if (want != null && s.Offers[want.Index].Name == "[EncounterStep] Add Stove")
                picked = true;
            var a = want ?? legal.FirstOrDefault(x => x.Kind is "Encounter" or "Exit") ?? legal[0];
            if (picked && want != null)
            {
                var before = s.SocketEffects.Count;
                rules.Apply(s, a, fighter, rng);
                Assert.Equal(before + 1, s.SocketEffects.Count);
                Assert.Equal("[Stove] Socket Effect", s.SocketEffects[^1].Name);
                return;
            }
            rules.Apply(s, a, fighter, rng);
        }
        Assert.Fail($"Add Stove를 고를 기회가 없었다(Lv{s.Level}, 단계 {steps}): {string.Join(" / ", seen)}");
    }

    [Fact]
    public void Choosing_argenta_at_level_up_opens_a_skill_pick()
    {
        // 기록: Argenta (Level Up)를 고르면 스킬 고르기가 이어진다(SelectionContext가 스킬 질의). 고치기 전에는 아무것도 주지 않았다.
        var rules = MakeRules();
        var fighter = new Always(true);
        var rng = new Random(7);
        var s = rules.NewRun("Jules", new Random(7));
        for (var steps = 0; s.Phase != Phase.Done && s.Level < 7 && steps < 3000; steps++)
        {
            var legal = rules.Legal(s);
            var argenta = legal.FirstOrDefault(a => a.Kind == "Pick" && s.Offers[a.Index].Name == "Argenta (Level Up)");
            if (argenta != null)
            {
                rules.Apply(s, argenta, fighter, rng);
                Assert.NotEmpty(s.Offers);
                Assert.All(s.Offers, o => Assert.Equal("Skill", o.Kind));
                return;
            }
            rules.Apply(s, legal.FirstOrDefault(x => x.Kind is "Encounter" or "Exit") ?? legal[0], fighter, rng);
        }
        Assert.Fail($"Argenta를 고를 기회가 없었다(Lv{s.Level})");
    }

    [Fact]
    public void Monster_loot_is_a_card_from_the_monsters_board()
    {
        var rules = MakeRules();
        var fighter = new Always(true);
        var rng = new Random(11);
        var s = rules.NewRun("Karnok", new Random(11));
        var checkedLoot = 0;
        for (var steps = 0; s.Phase != Phase.Done && s.Day <= 4 && steps < 3000; steps++)
        {
            var legal = rules.Legal(s);
            var fight = legal.FirstOrDefault(a => a.Kind == "Encounter" && Guid.TryParse(s.Offers[a.Index].Template, out _) && GameData.Str(Data.Value.Card(s.Offers[a.Index].Template), "Type") == "CombatEncounter");
            if (fight != null)
            {
                var monster = Opponent.FromMonster(Data.Value, Data.Value.Card(s.Offers[fight.Index].Template));
                rules.Apply(s, fight, fighter, rng);
                if (monster != null && monster.Cards.Any(c => c.Type is "Item" or "Skill") && s.Phase == Phase.Pick)
                {
                    var loot = Assert.Single(s.Offers);
                    Assert.Contains(monster.Cards, c => c.Template == loot.Template);
                    checkedLoot++;
                }
                continue;
            }
            rules.Apply(s, legal.FirstOrDefault(x => x.Kind is "Encounter" or "Exit") ?? legal[0], fighter, rng);
        }
        Assert.True(checkedLoot > 0, "몬스터 전리품을 볼 기회가 없었다");
    }

    [Fact]
    public void B1_and_b2_upgrades_only_a_bronze_item_and_logs_it()
    {
        const string b1b2 = "0c410bf1-d560-4bc3-80db-ee06e882a447";
        var rules = MakeRules();
        var s = rules.NewRun("Karnok", new Random(1));
        s.Items.Clear();
        // Bronze로 시작할 수 있는 아이템 2개를 Bronze·Silver로 하나씩 둔다.
        var bronzeCapable = Data.Value.ItemIds.Where(id => GameData.Str(Data.Value.Card(id), "Type") == "Item"
            && GameData.Str(Data.Value.Card(id), "StartingTier") == "Bronze" && GameData.Str(Data.Value.Card(id), "Size") == "Small").Take(2).ToList();
        Assert.True(rules.Gain(s, bronzeCapable[0], 0));
        Assert.True(rules.Gain(s, bronzeCapable[1], 1));
        s.Phase = Phase.Pick;
        s.Free = true;
        s.Offers = [new Offer("Step", b1b2, "B1&B2 - Upgrade a Bronze-tier item (Level Up)", 1, 0)];
        rules.Apply(s, new GameAction("Pick", 0), new Always(true), new Random(1));
        var offer = Assert.Single(s.Offers);
        Assert.Equal("Upgrade", offer.Kind);
        Assert.Equal(bronzeCapable[0], offer.Template);
        var log = new List<string>();
        rules.Apply(s, new GameAction("Pick", 0), new Always(true), new Random(1), log);
        Assert.Equal(1, s.Items.Single(i => i.Template == bronzeCapable[0]).Tier);
        Assert.Contains(log, l => l.Contains("등급 올림") && l.Contains("Bronze→Silver"));
    }

    [Fact]
    public void Monster_boards_include_their_skills()
    {
        // monsters 표의 Player.Skills는 배열이다. 180마리 중 163마리가 스킬을 가진다.
        var withSkills = Data.Value.Monsters.Values.Count(m => m.GetProperty("Player").TryGetProperty("Skills", out var sk)
            && sk.ValueKind == System.Text.Json.JsonValueKind.Array && sk.GetArrayLength() > 0);
        Assert.True(withSkills > 100);
        var encounters = Data.Value.Cards.EnumerateObject().Select(c => c.Value)
            .Where(c => GameData.Str(c, "Type") == "CombatEncounter").ToList();
        var boards = encounters.Select(e => Opponent.FromMonster(Data.Value, e)).Where(o => o != null).ToList();
        Assert.Contains(boards, o => o!.Cards.Any(c => c.Section == "Skills" && c.Type == "Skill"));
    }

    [Fact]
    public void An_uncomputable_fight_ends_the_run_as_undecided()
    {
        var r = Runner.Play(MakeRules(), new RandomAgent(), new Blocked(), 3, "Jules");
        Assert.True(r.Finished);
        Assert.False(r.Decided);
        Assert.Equal("막힌 효과", r.Undecided);
        Assert.Equal(0, r.Victories + r.Defeats);
    }

    [Fact]
    public void An_arrangement_plan_rejects_overlapping_sockets()
    {
        var rules = MakeRules();
        var s = rules.NewRun("Jules", new Random(1));
        s.Items.Add(new Card { Id = "a", Template = "x", Size = 2, Section = "Hand", Socket = 3 });
        s.Items.Add(new Card { Id = "b", Template = "y", Size = 1, Section = "Stash", Socket = 0 });
        Assert.False(Placement.Apply(s.Clone(), "a:Hand:3;b:Hand:4"));
        Assert.False(Placement.Apply(s.Clone(), "a:Hand:6;b:Stash:0"));
        var c = s.Clone();
        Assert.True(Placement.Apply(c, "a:Hand:4;b:Hand:3"));
        Assert.Equal(("Hand", 3), (c.Items[1].Section, c.Items[1].Socket));
    }

    [Fact]
    public void Masterpiece_gains_sell_value_each_hour_even_in_the_stash()
    {
        var rules = MakeRules();
        var s = rules.NewRun("Pygmalien", new Random(1));
        // 걸작(Masterpiece) 실버: 시간마다 판매가 +2, 보관함에서도 작동(카드 정의 ActiveIn=HandAndStash).
        var card = new Card { Id = "m", Template = "1e46dbf7-2fe0-4ec1-a657-c3c623eeca6e", Type = "Item", Tier = 1, Size = 2, Section = "Stash", Socket = 0 };
        s.Items.Add(card);
        var before = rules.SellPrice(card);
        rules.FireOwned(s, Rules.HourStarted, new Random(1));
        rules.FireOwned(s, Rules.HourStarted, new Random(1));
        Assert.Equal(before + 4, rules.SellPrice(card));
        Assert.Equal(0, s.EffectsEstimated);
    }

    private sealed class Blocked : IFighter
    {
        public FightOutcome Fight(RunState run, Opponent opponent, Random rng) => new(null, "막힌 효과");
    }

    private sealed class CoinFighter : IFighter
    {
        public FightOutcome Fight(RunState run, Opponent opponent, Random rng) => new(rng.NextDouble() < 0.5);
    }
}
