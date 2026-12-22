using BazaarPlusPlus.Game.ChoiceGuide;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class SkillConditionsTests
{
    private static readonly Guid Toy = Guid.NewGuid(), Food = Guid.NewGuid(), Sword = Guid.NewGuid();

    private static SkillConditions With(params (Guid Id, string Json)[] skills)
    {
        var c = new SkillConditions();
        c.Add(Toy, JObject.Parse("{'$type':'TCardItem','Tags':['Toy'],'HiddenTags':[],'Size':'Small'}"));
        c.Add(Food, JObject.Parse("{'$type':'TCardItem','Tags':['Food'],'HiddenTags':[],'Size':'Small'}"));
        c.Add(Sword, JObject.Parse("{'$type':'TCardItem','Tags':['Weapon'],'HiddenTags':[],'Size':'Medium'}"));
        foreach (var (id, json) in skills)
            c.Add(id, JObject.Parse(json));
        return c;
    }

    private static string Section(string conditions) =>
        "{'$type':'TTargetCardSection','TargetSection':'SelfHand','Conditions':" + conditions + "}";

    [Fact]
    public void ATriggerOnAKindCountsMyCardsOfThatKind()
    {
        var skill = Guid.NewGuid();
        var c = With((skill, "{'$type':'TCardSkill','Abilities':{'0':{'Trigger':{'$type':'TTriggerOnCardFired','Subject':" + Section("{'$type':'TCardConditionalTag','Tags':['Toy'],'Operator':'Any'}") + "}}}}"));
        Assert.Equal("1 of my cards", c.Fact(skill, new[] { Toy, Sword }));
    }

    [Fact]
    public void ForEachFoodCountsTheFoodNotTheWeaponsThatGain()
    {
        var skill = Guid.NewGuid();
        var c = With((skill, "{'$type':'TCardSkill','Auras':{'0':{'Action':{'$type':'TAuraActionCardModifyAttribute','Value':{'$type':'TReferenceValueCardCount','Target':" + Section("{'$type':'TCardConditionalTag','Tags':['Food'],'Operator':'Any'}") + "},'Target':" + Section("{'$type':'TCardConditionalTag','Tags':['Weapon'],'Operator':'Any'}") + "}}}}"));
        Assert.Equal("1 of my cards", c.Fact(skill, new[] { Food, Toy }));
        Assert.Equal("0 of my cards", c.Fact(skill, new[] { Sword }));
    }

    [Fact]
    public void NoTargetIsNoConditionAndCombatOnlyIsUnreadable()
    {
        Guid none = Guid.NewGuid(), crit = Guid.NewGuid();
        var c = With(
            (none, "{'$type':'TCardSkill','Abilities':{}}"),
            (crit, "{'$type':'TCardSkill','Auras':{'0':{'Target':" + Section("{'$type':'TCardConditionalCanCrit'}") + "}}}"));
        Assert.Equal("no condition", c.Fact(none, new[] { Toy }));
        Assert.Equal("condition unreadable", c.Fact(crit, new[] { Toy }));
    }

    [Fact]
    public void ASkillThatNeedsNoneOfACardIsNotACondition()
    {
        var skill = Guid.NewGuid();
        var c = With((skill, "{'$type':'TCardSkill','Abilities':{'0':{'Prerequisites':[{'$type':'TPrerequisiteCardCount','Subject':" + Section("{'$type':'TCardConditionalTag','Tags':['Toy'],'Operator':'Any'}") + ",'Comparison':'Equal','Amount':0}]}}}"));
        Assert.Equal("no condition", c.Fact(skill, new[] { Toy }));
    }
}
