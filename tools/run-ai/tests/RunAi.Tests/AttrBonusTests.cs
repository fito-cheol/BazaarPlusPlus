using RunAi;
using Xunit;

namespace RunAi.Tests;

/// <summary>판 밖 효과로 오른 아이템 능력치가 가상 판에 남고 전투 엔진 보드에 실리는지(2026-12-23).</summary>
public class AttrBonusTests
{
    private const string LiquidCourage = "93857582-f36e-4833-82e3-c79d0fd19890";
    private const string SecurityBlanket = "02d7a406-a6eb-4b46-8975-1f69b0fde428";

    [Fact]
    public void Selling_liquid_courage_raises_shield_items_in_hand_and_stash()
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
        // 카드 정의: 팔면 손·보관함의 Shield 숨은 태그 아이템 ShieldApplyAmount + Custom_0(브론즈 5).
        Assert.Equal(5, blanket.AttrBonus.GetValueOrDefault("ShieldApplyAmount"));
        Assert.Equal(0, s.EffectsEstimated);
        var copy = s.Clone();
        copy.Items[0].AttrBonus["ShieldApplyAmount"] = 99;
        Assert.Equal(5, blanket.AttrBonus["ShieldApplyAmount"]);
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
}
