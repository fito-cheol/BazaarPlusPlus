using RunAi;
using Xunit;

namespace RunAi.Tests;

/// <summary>판 밖 효과로 오른 아이템 능력치가 가상 판에 남고 전투 엔진 보드에 실리는지(2026-12-23).</summary>
public class AttrBonusTests
{
    private const string LiquidCourage = "93857582-f36e-4833-82e3-c79d0fd19890";
    private const string SecurityBlanket = "02d7a406-a6eb-4b46-8975-1f69b0fde428";

    [Fact]
    public void Selling_liquid_courage_raises_shield_items_for_the_rest_of_the_day()
    {
        var rules = GameDataTests.MakeRules();
        var s = rules.NewRun("Vanessa", new Random(1));
        s.Items.Clear();
        var courage = new Card { Id = "lc", Template = LiquidCourage, Type = "Item", Tier = 0, Size = 1, Section = "Hand", Socket = 3, HiddenTags = [] };
        var blanket = new Card { Id = "sb", Template = SecurityBlanket, Type = "Item", Tier = 0, Size = 1, Section = "Stash", Socket = 0, HiddenTags = ["Shield"] };
        s.Items.Add(courage);
        s.Items.Add(blanket);
        s.Items.Remove(courage);
        rules.FireOwned(s, Rules.CardSold, new Random(1), courage);
        // 카드 정의: 팔면 손·보관함의 Shield 숨은 태그 아이템 ShieldApplyAmount + Custom_0(브론즈 5), 기간 UntilEndOfDay.
        Assert.Equal(5, blanket.DayBonus.GetValueOrDefault("ShieldApplyAmount"));
        Assert.Empty(blanket.AttrBonus);
        Assert.Equal(0, s.EffectsEstimated);
        var copy = s.Clone();
        copy.Items[0].DayBonus["ShieldApplyAmount"] = 99;
        Assert.Equal(5, blanket.DayBonus["ShieldApplyAmount"]);
    }

    [Fact]
    public void Engine_board_carries_the_bonus_on_top_of_the_tier_value()
    {
        var rules = GameDataTests.MakeRules();
        var data = GameDataTests.Shared;
        var s = rules.NewRun("Vanessa", new Random(1));
        s.Items.Clear();
        var blanket = new Card { Id = "sb", Template = SecurityBlanket, Type = "Item", Tier = 0, Size = 1, Section = "Hand", Socket = 3 };
        blanket.AttrBonus["ShieldApplyAmount"] = 5;
        s.Items.Add(blanket);
        var battle = new EngineFighter(data).Build(s, new Opponent { Label = "빈", Day = 1, Attributes = new() { ["Health"] = 1, ["HealthMax"] = 1 } });
        var card = battle.Cards.Single(c => c.Id == "sb");
        Assert.Equal(data.TierAttributes(SecurityBlanket, 0)["ShieldApplyAmount"] + 5, card.Attrs["ShieldApplyAmount"]);
    }

    [Fact]
    public void Icy_pedestal_enchants_an_eligible_item_and_the_engine_board_gets_its_stats()
    {
        const string YetarianTomb = "04f879e5-94fe-42ae-aa7a-273edbd6d410";
        var rules = GameDataTests.MakeRules();
        var data = GameDataTests.Shared;
        var s = rules.NewRun("Vanessa", new Random(1));
        s.Items.Clear();
        s.Pending.Clear();
        var blanket = new Card { Id = "sb", Template = SecurityBlanket, Type = "Item", Tier = 0, Size = 1, Section = "Hand", Socket = 3 };
        s.Items.Add(blanket);
        s.Phase = Phase.Choice;
        s.Offers = [new Offer("Encounter", YetarianTomb, "Yetarian Tomb", 0, 0)];
        rules.Apply(s, new GameAction("Encounter", 0), new NoFight(), new Random(1));
        var at = s.Offers.FindIndex(o => o.Kind == "Enchant" && o.Name == "sb");
        Assert.True(at >= 0, string.Join(",", s.Offers.Select(o => o.Kind + ":" + o.Name)));
        rules.Apply(s, new GameAction("Pick", at), new NoFight(), new Random(1));
        Assert.Equal("Icy", blanket.Enchant);
        var battle = new EngineFighter(data).Build(s, new Opponent { Label = "빈", Day = 1, Attributes = new() { ["Health"] = 1, ["HealthMax"] = 1 } });
        var card = battle.Cards.Single(c => c.Id == "sb");
        Assert.Equal("Icy", card.Enchant);
        Assert.Equal(data.TierAttributes(SecurityBlanket, 0).GetValueOrDefault("FreezeAmount") + 500, card.Attrs["FreezeAmount"]);
    }

    [Fact]
    public void Selling_insect_wing_cuts_the_leftmost_item_cooldown_for_good_and_the_engine_uses_it()
    {
        // Insect Wing: 팔면 손 맨 왼쪽의 쿨다운 있는 아이템 PercentCooldownReduction + Custom_0(기간 없음 = 영구).
        // 전투 엔진 69d13cb9 뒤로는 기본값 보드에서 카드 자체의 쿨다운 감소가 시작 CooldownMax에 든다.
        const string InsectWing = "4826832f-f3a5-4c40-b8fa-737f002074fa";
        var rules = GameDataTests.MakeRules();
        var data = GameDataTests.Shared;
        var s = rules.NewRun("Vanessa", new Random(1));
        s.Items.Clear();
        var target = data.Cards.EnumerateObject().Select(p => p.Name)
            .First(id => GameData.Str(data.Card(id), "Type") == "Item" && GameData.Str(data.Card(id), "Size") == "Small"
                && data.TierRange(id).Low == 0 && data.TierAttributes(id, 0).GetValueOrDefault("CooldownMax") >= 3000);
        var item = new Card { Id = "t", Template = target, Type = "Item", Tier = 0, Size = 1, Section = "Hand", Socket = 0 };
        var wing = new Card { Id = "w", Template = InsectWing, Type = "Item", Tier = 0, Size = 1, Section = "Hand", Socket = 3 };
        s.Items.Add(item);
        s.Items.Add(wing);
        s.Items.Remove(wing);
        rules.FireOwned(s, Rules.CardSold, new Random(1), wing);
        var cut = item.AttrBonus.GetValueOrDefault("PercentCooldownReduction");
        Assert.True(cut > 0, $"영구 쿨다운 감소 없음, 못 푼 효과 {s.EffectsEstimated}");
        Assert.Empty(item.DayBonus);
        var battle = new EngineFighter(data).Build(s, new Opponent { Label = "빈", Day = 1, Attributes = new() { ["Health"] = 1, ["HealthMax"] = 1 } });
        Assert.Equal(cut, battle.Cards.Single(c => c.Id == "t").Attrs["PercentCooldownReduction"]);
        var engine = new CombatSim.Core.Engine(battle, data.Cards, 1);
        var cooldown = data.TierAttributes(target, 0)["CooldownMax"];
        Assert.InRange(engine.Find("t")!.V[CombatSim.Core.Attr.CooldownMax], cooldown * (1 - cut / 100.0) - 1, cooldown * (1 - cut / 100.0) + 1);
    }

    [Fact]
    public void Selling_a_raffle_ticket_gives_a_small_item()
    {
        // 기록: Raffle Ticket을 팔면 작은 아이템이 하나 생긴다(81c7a046#130 Memory Card, #466 Trumpet 등).
        const string RaffleTicket = "3174b74a-9e67-4db7-ba98-0d4935b2586d";
        var rules = GameDataTests.MakeRules();
        for (var seed = 1; seed <= 20; seed++)
        {
            var s = rules.NewRun("Vanessa", new Random(seed));
            s.Items.Clear();
            var ticket = new Card { Id = "rt", Template = RaffleTicket, Type = "Item", Tier = 0, Size = 1, Section = "Hand", Socket = 0 };
            s.Items.Add(ticket);
            s.Items.Remove(ticket);
            var estimated = s.EffectsEstimated;
            rules.FireOwned(s, Rules.CardSold, new Random(seed), ticket);
            Assert.True(s.Items.Count == 1, $"시드 {seed}: 아이템 {s.Items.Count}개, 못 푼 효과 {s.EffectsEstimated - estimated} {string.Join(",", s.EstimatedWhy.Keys)} 해석 못 함 {string.Join(",", Spawner.Unknown.Keys.Take(5))}");
        }
    }

    private sealed class NoFight : IFighter
    {
        public FightOutcome Fight(RunState run, Opponent opponent, Random rng) => FightOutcome.Loss;
    }
}
