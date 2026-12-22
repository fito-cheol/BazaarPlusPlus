using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.Localization;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class EncounterChoiceAdvisorTests
{
    public EncounterChoiceAdvisorTests() => L.Install(() => "en", () => BppChineseLocaleMode.Mainland);

    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static JObject Item(string hero) =>
        JObject.Parse(
            $$"""
            { "$type": "TCardItem", "SpawningEligibility": "Always", "Size": "Medium", "Heroes": ["{{hero}}"], "StartingTier": "Bronze",
              "Tiers": { "Bronze": { "Attributes": { "BuyPrice": 3 } }, "Silver": {}, "Gold": {}, "Diamond": {} } }
            """
        );

    // A merchant of the hero's items (only G(1) is the hero's); a free pick of one of G(1), G(2);
    // a skill pick; a monster with its rewards.
    private static MerchantPool Pool() =>
        new(
            new Dictionary<Guid, JObject>
            {
                [G(1)] = Item("Vanessa"),
                [G(2)] = Item("Common"),
                [G(5)] = JObject.Parse("""{ "$type": "TCardSkill" }"""),
                [G(50)] = JObject.Parse(
                    """
                    { "$type": "TCardEncounterEvent", "Type": "EventEncounter", "SelectionContext": { "SpawnContext": { "$type": "TSpawnContextQuery", "Groups": [
                      { "Filters": [ { "$type": "TSpawnFilterQuery", "Constraints": { "$type": "ConstraintCardType", "Types": ["Item"], "IsNot": false } } ], "RandomWeight": 1 } ] },
                      "Rules": { "SelectionIsFree": false } } }
                    """
                ),
                [G(60)] = JObject.Parse(
                    """
                    { "$type": "TCardEncounterEvent", "Type": "EventEncounter", "ExperienceAwardUponSelection": 1, "SelectionContext": { "SpawnContext": { "$type": "TSpawnContextQuery",
                      "Limit": { "$type": "TFixedValue", "Value": 1.0 },
                      "Groups": [ { "Filters": [ { "$type": "TSpawnFilterIdList", "Ids": ["00000000-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000002"] } ], "RandomWeight": 0 } ] },
                      "Rules": { "SelectionIsFree": true } } }
                    """
                ),
                [G(61)] = JObject.Parse(
                    """
                    { "$type": "TCardEncounterEvent", "Type": "EventEncounter", "SelectionContext": { "SpawnContext": { "$type": "TSpawnContextQuery",
                      "Groups": [ { "Filters": [ { "$type": "TSpawnFilterIdList", "Ids": ["00000000-0000-0000-0000-000000000005"] } ], "RandomWeight": 0 } ] },
                      "Rules": { "SelectionIsFree": false } } }
                    """
                ),
                [G(70)] = JObject.Parse("""{ "$type": "TCardEncounterCombat", "Type": "CombatEncounter", "RewardCombatGold": 3, "RewardCombatXp": 2 }"""),
            }
        );

    // Every build holds the two owned cards and G(1): G(1) is wanted (2 kinds owned: 50% threshold).
    private static readonly IReadOnlyList<IReadOnlyCollection<Guid>> Builds = Enumerable.Range(0, 50)
        .Select(i => (IReadOnlyCollection<Guid>)new HashSet<Guid> { G(10), G(11), G(1), G(200 + i) })
        .ToArray();

    private static EncounterChoice Advise(int? gold, Guid[] owned, params int[] candidates) =>
        EncounterChoiceAdvisor.Advise(
            Pool(),
            new EncounterChoiceAdvisor.Input(Builds, owned, "Vanessa", 1, Array.Empty<Guid>(), gold, new double[] { 1, 0, 0, 0 },
                candidates.Select(c => new EncounterChoiceAdvisor.Candidate(G(c), "i" + c)).ToArray())
        );

    private static readonly Guid[] TwoKinds = { G(10), G(11) };

    [Fact]
    public void PicksTheHigherChanceWhenEveryCandidateHasOne()
    {
        var choice = Advise(10, TwoKinds, 50, 60);
        Assert.Equal(EncounterChoiceKind.Pick, choice.Kind);
        Assert.Equal("S29", choice.Rule);
        Assert.Equal(0, choice.Pick);
        Assert.Equal(EncounterOptionKind.Shop, choice.Options[0].Kind);
        Assert.Equal(1.0, choice.Options[0].Chance!.Value, 6);
        Assert.Equal(EncounterOptionKind.FreeItems, choice.Options[1].Kind);
        Assert.Equal(0.5, choice.Options[1].Chance!.Value, 6);
        Assert.StartsWith("Suggest: go to", EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[0]);
    }

    [Fact]
    public void ShopWithoutGoldForTheCardIsNeverPicked()
    {
        var choice = Advise(0, TwoKinds, 50, 60);
        Assert.Equal(0.0, choice.Options[0].Chance);
        Assert.Equal(1, choice.Pick);
    }

    [Fact]
    public void NoGoldAnywhereAndNothingFreeGivesNoPick()
    {
        var choice = Advise(0, TwoKinds, 50);
        Assert.Equal(EncounterChoiceKind.NoChance, choice.Kind);
        Assert.Null(choice.Pick);
    }

    [Fact]
    public void SkillsAndMonstersMakeItUnjudgeableAndShowOnlyDataFacts()
    {
        var choice = Advise(10, TwoKinds, 50, 61, 70);
        Assert.Equal(EncounterChoiceKind.Mixed, choice.Kind);
        Assert.Null(choice.Pick);
        Assert.Equal(EncounterOptionKind.Skills, choice.Options[1].Kind);
        Assert.Equal(EncounterOptionKind.Monster, choice.Options[2].Kind);
        Assert.Equal(3, choice.Options[2].Gold);
        Assert.Equal(2, choice.Options[2].Experience);
        Assert.Null(choice.Options[2].Chance);
    }

    [Fact]
    public void NoOwnedCardsIsFewCardsWithoutNumbers()
    {
        var choice = Advise(15, Array.Empty<Guid>(), 50, 61, 60);
        Assert.Equal(EncounterChoiceKind.FewCards, choice.Kind);
        Assert.Equal("S30", choice.Rule);
        var lines = EncounterChoiceAdvisor.Describe(choice, id => id.ToString());
        Assert.Equal(2, lines.Count);
        Assert.DoesNotContain("%", lines[1]);
    }

    [Fact]
    public void MerchantsResolveAsBeforeWhileGiftsReadTierRules()
    {
        var pool = Pool();
        var state = new MerchantState(new[] { "Vanessa" }, 1, Array.Empty<Guid>(), Array.Empty<Guid>());
        Assert.Equal(MerchantPoolKind.NotShop, pool.Resolve(G(60), state).Kind);
        Assert.Equal(new[] { G(1), G(2) }, pool.Gift(G(60), state).Cards.Select(c => c.TemplateId).OrderBy(g => g));
        Assert.True(pool.Encounter(G(60))!.Free);
        Assert.Equal(4, ShopRules.Current!.EncounterRules.Count);
    }
}
