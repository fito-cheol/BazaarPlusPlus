using BazaarPlusPlus.Game.ChoiceGuide;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class MerchantPoolTests
{
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static JObject Item(string size, string hero, string start = "Bronze", int price = 3) =>
        JObject.Parse(
            $$"""
            { "$type": "TCardItem", "SpawningEligibility": "Always", "Size": "{{size}}", "Heroes": ["{{hero}}"], "StartingTier": "{{start}}",
              "Tiers": { "Bronze": { "Attributes": { "BuyPrice": {{price}} } }, "Silver": { "Attributes": { "BuyPrice": {{price * 2}} } }, "Gold": {}, "Diamond": {} } }
            """
        );

    // Medium items for the hero; a second group only when the player has skill G(90), ignoring hero.
    private static readonly JObject Merchant = JObject.Parse(
        """
        { "$type": "TCardEncounterEvent", "SelectionContext": { "SpawnContext": { "$type": "TSpawnContextQuery", "Groups": [
          { "Filters": [ { "$type": "TSpawnFilterQuery", "Constraints": { "$type": "ConstraintAnd", "Constraints": [
              { "$type": "ConstraintSize", "Sizes": ["Medium"], "IsNot": false }, { "$type": "ConstraintCardType", "Types": ["Item"], "IsNot": false } ] } } ],
            "RandomWeight": 12 },
          { "Filters": [ { "$type": "TSpawnFilterIdList", "Ids": ["00000000-0000-0000-0000-000000000004"] } ],
            "Prerequisites": [ { "$type": "TPrerequisiteCardCount", "Subject": { "TargetSection": "SelfSkills",
              "Conditions": { "$type": "TCardConditionalId", "Id": "00000000-0000-0000-0000-000000000090", "IsNot": false } }, "Comparison": "GreaterThanOrEqual", "Amount": 1 } ],
            "Behaviors": [ { "$type": "TSpawnBehaviorIgnoreHero" } ], "RandomWeight": 6 } ] } } }
        """
    );

    private static MerchantPool Pool(JObject? merchant = null) =>
        new(
            new Dictionary<Guid, JObject>
            {
                [G(1)] = Item("Medium", "Vanessa"),
                [G(2)] = Item("Medium", "Common"),
                [G(3)] = Item("Small", "Vanessa"),
                [G(4)] = Item("Large", "Dooley"),
                [G(50)] = merchant ?? Merchant,
                [G(51)] = JObject.Parse("""{ "$type": "TCardEncounterCombat" }"""),
            }
        );

    private static MerchantState State(params Guid[] skills) => new("Vanessa", 3, skills, Array.Empty<Guid>());

    [Fact]
    public void QueryTakesTheHerosOwnCardsOnly()
    {
        var result = Pool().Resolve(G(50), State());
        Assert.Equal(MerchantPoolKind.Shop, result.Kind);
        Assert.Single(result.Groups);
        Assert.Equal(new[] { G(1) }, result.Groups[0].Cards.Select(c => c.TemplateId));
    }

    [Fact]
    public void PrerequisiteOpensTheSecondGroup()
    {
        var result = Pool().Resolve(G(50), State(G(90)));
        Assert.Equal(2, result.Groups.Count);
        Assert.Equal(G(4), result.Groups[1].Cards.Single().TemplateId);
    }

    [Fact]
    public void UnknownRuleGivesUnknownAndNonShopIsNotShop()
    {
        var odd = (JObject)Merchant.DeepClone();
        odd["SelectionContext"]!["SpawnContext"]!["Groups"]![0]!["Filters"]![0]!["Constraints"]!["Constraints"]![0]!["$type"] = "ConstraintTier";
        Assert.Equal(MerchantPoolKind.Unknown, Pool(odd).Resolve(G(50), State()).Kind);
        // An enchanter picks among the player's items: not a shop.
        odd["SelectionContext"]!["SpawnContext"]!["Groups"]![0]!["Filters"]![0]!["Constraints"]!["Constraints"]![0]!["$type"] = "ConstraintEnchantmentEligible";
        Assert.Equal(MerchantPoolKind.NotShop, Pool(odd).Resolve(G(50), State()).Kind);
        Assert.Equal(MerchantPoolKind.NotShop, Pool().Resolve(G(51), State()).Kind);
    }

    [Fact]
    public void PriceFallsBackToTheStandardTable()
    {
        var prices = JObject.Parse("""{ "ItemBuyPrices": { "Medium": { "Bronze": 4, "Gold": 16 } } }""");
        var cards = new Dictionary<Guid, JObject> { [G(5)] = JObject.Parse("""{ "$type": "TCardItem", "SpawningEligibility": "Always", "Size": "Medium", "Tiers": { "Gold": {} } }""") };
        Assert.Equal(16, new MerchantPool(cards, prices).BuyPrice(G(5), 2));
        Assert.Null(new MerchantPool(cards).BuyPrice(G(5), 2));
    }

    [Fact]
    public void PricesInheritFromLowerTiers()
    {
        Assert.Equal(6, Pool().BuyPrice(G(1), 1));
        Assert.Equal(6, Pool().BuyPrice(G(1), 3));
    }

    [Fact]
    public void StartTierWeighsDouble()
    {
        // Silver tier holds a silver-start card (weight 2) and a bronze-start card (weight 1).
        var group = new MerchantGroup(1, new[] { new MerchantCard(G(1), new[] { 1 }) { StartTier = 1 }, new MerchantCard(G(2), new[] { 1 }) { StartTier = 0 } });
        Assert.Equal(2.0 / 3, MerchantOdds.PerSlot(new[] { group }, new double[] { 0, 1, 0, 0 }, new[] { G(1) })!.Value, 6);
    }

    [Fact]
    public void NextShopsAverageTodayAndTomorrowShopsOnly()
    {
        var rows = new[]
        {
            new DayHourRow(G(70), 3, new[] { G(50), G(51) }),
            new DayHourRow(G(70), 4, new[] { G(50) }),
            new DayHourRow(G(70), 6, new[] { G(50) }), // too late
            new DayHourRow(G(71), 3, new[] { G(51) }),
        };
        Assert.Equal(G(70), NextShopOdds.PickSet(rows, 3, G(50)));
        var result = NextShopOdds.Compute(Pool(), rows, G(70), State(), _ => new double[] { 1, 0, 0, 0 }, (id, _) => id == G(1), slots: 1)!;
        Assert.Equal(2, result.Shops);
        Assert.Equal(1.0, result.Average, 6);
        // Wanted only if affordable: price 3 at bronze.
        var poor = NextShopOdds.Compute(Pool(), rows, G(70), State(), _ => new double[] { 1, 0, 0, 0 }, (id, t) => id == G(1) && Pool().BuyPrice(id, t) <= 2, slots: 1)!;
        Assert.Equal(0.0, poor.Average, 6);
    }
}
