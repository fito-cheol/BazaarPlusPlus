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

    private static Rules MakeRules() => new(Data.Value, new OpponentPool([new Opponent { Label = "빈 보드", Day = 1, Attributes = new() { ["Health"] = 1, ["HealthMax"] = 1 } }]));

    private sealed class Always(bool win) : IFighter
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
