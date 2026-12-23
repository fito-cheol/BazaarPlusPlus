using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.Localization;
using Newtonsoft.Json.Linq;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class EncounterChoiceAdvisorTests
{
    public EncounterChoiceAdvisorTests() =>
        L.Install(() => "en", () => BppChineseLocaleMode.Mainland);

    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static JObject Item(string hero) =>
        JObject.Parse(
            $$"""
            { "$type": "TCardItem", "SpawningEligibility": "Always", "Size": "Medium", "Heroes": ["{{hero}}"], "StartingTier": "Bronze",
              "Tiers": { "Bronze": { "Attributes": { "BuyPrice": 3 } }, "Silver": {}, "Gold": {}, "Diamond": {} } }
            """
        );

    private const string Merchant = """
        { "$type": "TCardEncounterEvent", "Type": "EventEncounter", "SelectionContext": { "SpawnContext": { "$type": "TSpawnContextQuery",
          "Limit": { "$type": "TFixedValue", "Value": 3.0 },
          "Groups": [ { "Filters": [ { "$type": "TSpawnFilterQuery", "Constraints": { "$type": "ConstraintCardType", "Types": ["Item"], "IsNot": false } } ], "RandomWeight": 1 } ] },
          "Rules": { "SelectionIsFree": false, "RerollRules": { "TotalAllowedRerolls": 1, "StartingCost": 2, "CostIncrease": 0 } } } }
        """;

    private static JObject Step(string attribute, string operation, int value) =>
        JObject.Parse(
            $$"""
            { "$type": "TCardEncounterStep", "Type": "EncounterStep", "Abilities": { "0": { "Action": { "$type": "TActionPlayerModifyAttribute",
              "AttributeType": "{{attribute}}", "Operation": "{{operation}}", "Value": { "$type": "TFixedValue", "Value": {{value}} } } } } }
            """
        );

    private static JObject Event(params int[] steps) =>
        JObject.Parse(
            $$"""
            { "$type": "TCardEncounterEvent", "Type": "EventEncounter", "ExperienceAwardUponSelection": 1, "SelectionContext": { "SpawnContext": { "$type": "TSpawnContextQuery",
              "Groups": [ { "Filters": [ { "$type": "TSpawnFilterIdList", "Ids": [{{string.Join(
                ",",
                steps.Select(s => "\"" + G(s) + "\"")
            )}}] } ], "RandomWeight": 0 } ] },
              "Rules": { "SelectionIsFree": false } } }
            """
        );

    // Merchants G(50), G(51) of the hero's items (only G(1) is the hero's); a free pick of one of
    // G(1), G(2); a skill pick; a monster; an event paying 5 gold; an event that borrows.
    private static MerchantPool Pool(bool fillers = false)
    {
        var cards = PoolCards();
        if (fillers)
        {
            // Ten more hero items nobody's build holds, and a one-card merchant with two cheap rerolls:
            // the first screen is low, the rerolls lift it over the floor.
            for (var i = 0; i < 10; i++)
                cards[G(300 + i)] = Item("Vanessa");
            cards[G(52)] = JObject.Parse(
                Merchant
                    .Replace("\"Value\": 3.0", "\"Value\": 1.0")
                    .Replace(
                        "\"TotalAllowedRerolls\": 1, \"StartingCost\": 2",
                        "\"TotalAllowedRerolls\": 3, \"StartingCost\": 1"
                    )
            );
        }
        return new MerchantPool(cards);
    }

    private static Dictionary<Guid, JObject> PoolCards() =>
        new Dictionary<Guid, JObject>
        {
            [G(1)] = Item("Vanessa"),
            [G(2)] = Item("Common"),
            [G(5)] = JObject.Parse("""{ "$type": "TCardSkill" }"""),
            [G(50)] = JObject.Parse(Merchant),
            [G(51)] = JObject.Parse(Merchant),
            [G(60)] = JObject.Parse(
                """
                { "$type": "TCardEncounterEvent", "Type": "EventEncounter", "SelectionContext": { "SpawnContext": { "$type": "TSpawnContextQuery",
                  "Limit": { "$type": "TFixedValue", "Value": 1.0 },
                  "Groups": [ { "Filters": [ { "$type": "TSpawnFilterIdList", "Ids": ["00000000-0000-0000-0000-000000000001", "00000000-0000-0000-0000-000000000002"] } ], "RandomWeight": 0 } ] },
                  "Rules": { "SelectionIsFree": true } } }
                """
            ),
            [G(62)] = JObject.Parse(
                """
                { "$type": "TCardEncounterEvent", "Type": "EventEncounter", "SelectionContext": { "SpawnContext": { "$type": "TSpawnContextQuery",
                  "Limit": { "$type": "TFixedValue", "Value": 1.0 },
                  "Behaviors": [ { "$type": "TSpawnBehaviorAllowDuplicates", "AllowDuplicates": true }, { "$type": "TSpawnBehaviorAllowPlayerDuplicates", "AllowPlayerDuplicates": true } ],
                  "Groups": [ { "Filters": [ { "$type": "TSpawnFilterIdList", "Ids": ["00000000-0000-0000-0000-000000000002"] } ], "RandomWeight": 0 } ] },
                  "Rules": { "SelectionIsFree": true } } }
                """
            ),
            [G(61)] = JObject.Parse(
                """
                { "$type": "TCardEncounterEvent", "Type": "EventEncounter", "SelectionContext": { "SpawnContext": { "$type": "TSpawnContextQuery",
                  "Groups": [ { "Filters": [ { "$type": "TSpawnFilterIdList", "Ids": ["00000000-0000-0000-0000-000000000005"] } ], "RandomWeight": 0 } ] } } }
                """
            ),
            [G(70)] = JObject.Parse(
                """{ "$type": "TCardEncounterCombat", "Type": "CombatEncounter", "RewardCombatGold": 3, "RewardCombatXp": 2 }"""
            ),
            [G(71)] = JObject.Parse(
                """{ "$type": "TCardEncounterCombat", "Type": "CombatEncounter", "RewardCombatGold": 4, "RewardCombatXp": 2 }"""
            ),
            [G(80)] = Event(81),
            [G(81)] = Step("Gold", "Add", 5),
            [G(90)] = Event(91, 92),
            [G(91)] = Step("Gold", "Add", 9),
            [G(92)] = Step("Income", "Subtract", 1),
            [G(95)] = Event(96),
            [G(96)] = Step("HealthMax", "Add", 200),
        };

    // Every build holds the two owned cards and G(1): G(1) is wanted (2 kinds owned: 50% threshold).
    private static readonly IReadOnlyList<IReadOnlyCollection<Guid>> Builds = Enumerable
        .Range(0, 50)
        .Select(i =>
            (IReadOnlyCollection<Guid>)new HashSet<Guid> { G(10), G(11), G(1), G(200 + i) }
        )
        .ToArray();

    // The next shops: merchant G(50) today and tomorrow.
    private static readonly DayHourRow[] Rows =
    {
        new(G(900), 1, new[] { G(50) }),
        new(G(900), 2, new[] { G(50) }),
    };

    private static readonly Guid[] TwoKinds = { G(10), G(11) };

    private static EncounterChoice Advise(
        int? gold,
        Guid[] owned,
        int income,
        params int[] candidates
    ) =>
        EncounterChoiceAdvisor.Advise(
            Pool(),
            new EncounterChoiceAdvisor.Input(
                Builds,
                owned,
                "Vanessa",
                1,
                Array.Empty<Guid>(),
                gold,
                new double[] { 1, 0, 0, 0 },
                candidates
                    .Select(c => new EncounterChoiceAdvisor.Candidate(G(c), "i" + c))
                    .ToArray()
            )
            {
                Income = income,
                Rows = Rows,
                TomorrowTiers = new double[] { 1, 0, 0, 0 },
                OwnedTiers = Array.Empty<int>(),
            }
        );

    [Fact]
    public void ShopWithItsOfferSizeAndRerollIsPickedWhenAtLeastTheNextShops()
    {
        var choice = Advise(10, TwoKinds, 0, 50, 60);
        Assert.Equal(EncounterChoiceKind.PickItem, choice.Kind);
        Assert.Equal("S34", choice.Rule);
        Assert.Equal(0, choice.Pick);
        Assert.Equal("Nearest", choice.Basis);
        Assert.Equal(1.0, choice.Options[0].Chance!.Value, 6);
        Assert.Equal(1, choice.Options[0].RerollsUsed);
        Assert.Equal(0.5, choice.Options[1].Chance!.Value, 6);
        Assert.Equal(1.0, choice.NextAverage!.Value, 6);
        Assert.StartsWith(
            "Suggest ",
            EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[0]
        );
        Assert.DoesNotContain(
            "next shops average",
            EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[0]
        ); // not shown
    }

    [Fact]
    public void ShopWithoutGoldIsNeverPickedTheFreeItemIs()
    {
        var choice = Advise(0, TwoKinds, 0, 50, 60);
        Assert.Equal(0.0, choice.Options[0].Chance);
        Assert.Equal(EncounterChoiceKind.PickItem, choice.Kind);
        Assert.Equal(1, choice.Pick);
    }

    [Fact]
    public void NoGoldForTheShopPicksTheEventThatPaysGold()
    {
        var choice = Advise(0, TwoKinds, 0, 50, 80);
        Assert.Equal(EncounterChoiceKind.PickEconomy, choice.Kind);
        Assert.Equal("S36", choice.Rule);
        Assert.Equal(1, choice.Pick);
        Assert.Equal(5, choice.Options[1].Gold);
        Assert.Contains("gold +5", EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[0]);
    }

    [Fact]
    public void AnEventThatBorrowsIsNeverPicked()
    {
        var choice = Advise(0, TwoKinds, 0, 50, 90);
        Assert.True(choice.Options[1].IncomeLoss);
        Assert.Null(choice.Pick);
        Assert.Equal(EncounterChoiceKind.NoBasis, choice.Kind);
    }

    [Fact]
    public void TwoCloseShopsAreNotRanked()
    {
        var choice = Advise(10, TwoKinds, 0, 50, 51);
        Assert.Equal(EncounterChoiceKind.Close, choice.Kind);
        Assert.Null(choice.Pick);
    }

    [Fact]
    public void MonstersOnlyShowRewardsWithoutAPick()
    {
        var choice = Advise(10, TwoKinds, 0, 70, 71);
        Assert.Equal(EncounterChoiceKind.MonsterOnly, choice.Kind);
        Assert.Null(choice.Pick);
        Assert.Equal(3, choice.Options[0].Gold);
        Assert.Null(choice.Options[0].Chance);
    }

    [Fact]
    public void NoOwnedCardsShowsNoWholeHeroNumberWhenOrderIsOff()
    {
        var choice = EncounterChoiceAdvisor.Advise(
            Pool(),
            NoCards(50, 61),
            ShopRules.Current!.With("hero_wide_order", 0)
        );
        Assert.Null(choice.Basis);
        Assert.Null(choice.Pick);
        Assert.Null(choice.Options[0].Chance);
    }

    [Fact]
    public void NoOwnedCardsPicksByWholeHeroOrderWithoutNumbers()
    {
        var choice = EncounterChoiceAdvisor.Advise(Pool(), NoCards(50, 61), ShopRules.Current!);
        Assert.Equal("HeroOrder", choice.Basis);
        Assert.True(choice.HideNumbers);
        var lines = EncounterChoiceAdvisor.Describe(choice, id => id.ToString());
        Assert.DoesNotContain("%", string.Join("\n", lines));
        Assert.Contains("whole-hero basis", lines[0]);
        if (choice.Pick is { } p)
        {
            Assert.Equal("S38", choice.Rule);
            Assert.True(
                lines[0].Contains("most likely to show a fitting card")
                    || lines[0].Contains("a fitting card may show")
            );
            var shops = choice
                .Options.Where(o => o.Kind == EncounterOptionKind.Shop && o.Chance > 0)
                .OrderByDescending(o => o.Chance)
                .ToArray();
            Assert.Same(shops[0], choice.Options[p]);
            Assert.True(shops.Length == 1 || shops[0].Chance - shops[1].Chance >= 0.05);
        }
        else
            Assert.Equal("S39", choice.Rule);
    }

    private static EncounterOption Opt(EncounterOptionKind kind, double? chance, int n) =>
        new(G(n), "i" + n, kind, chance, 10, 1, 3, null, null, null);

    private static EncounterChoice OrderChoice(params EncounterOption[] options)
    {
        var (pick, low) = EncounterChoiceAdvisor.Order(options, ShopRules.Current);
        return new EncounterChoice(
            options,
            pick == null ? EncounterChoiceKind.NoBasis : EncounterChoiceKind.PickItem,
            pick == null ? "S39" : "S38",
            pick,
            0,
            null,
            "HeroOrder",
            null
        )
        {
            HideNumbers = true,
            OrderLow = low,
        };
    }

    [Fact]
    public void OrderModeDoesNotPickBelowTheFloorAndSaysAllAreLow()
    {
        var choice = OrderChoice(
            Opt(EncounterOptionKind.Shop, 0.05, 1),
            Opt(EncounterOptionKind.Shop, 0.15, 2)
        );
        Assert.Null(choice.Pick);
        Assert.True(choice.OrderLow);
        Assert.Contains(
            "every fitting-card chance is low",
            EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[0]
        );
    }

    [Fact]
    public void OrderModeTooCloseIsNotCalledLow()
    {
        var choice = OrderChoice(
            Opt(EncounterOptionKind.Shop, 0.50, 1),
            Opt(EncounterOptionKind.Shop, 0.48, 2)
        );
        Assert.Null(choice.Pick);
        Assert.False(choice.OrderLow);
        Assert.Contains(
            "too close",
            EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[0]
        );
    }

    [Fact]
    public void PlayerFightIsNotAPlaceEvenWithTheGamesPlaceholderMonster()
    {
        // The game puts the monster Viper's id on the player-fight card (3 gold, 3 xp in the data).
        var viper = new Guid("b79845a7-f806-4e7a-9011-d98ebd22a323");
        Assert.False(
            EncounterChoiceAdvisor.IsPlace(
                viper,
                nameof(BazaarPlusPlus.Core.Cards.CardType.PvpEncounter)
            )
        );
        Assert.True(
            EncounterChoiceAdvisor.IsPlace(
                viper,
                nameof(BazaarPlusPlus.Core.Cards.CardType.CombatEncounter)
            )
        );
        Assert.False(
            EncounterChoiceAdvisor.IsPlace(
                Guid.Empty,
                nameof(BazaarPlusPlus.Core.Cards.CardType.EventEncounter)
            )
        );
    }

    [Fact]
    public void OrderModeWithOneComparedCandidateDoesNotSayMostLikely()
    {
        var choice = OrderChoice(
            Opt(EncounterOptionKind.Shop, 0.40, 1),
            Opt(EncounterOptionKind.Monster, null, 2)
        );
        Assert.NotNull(choice.Pick);
        var line = Assert.Single(EncounterChoiceAdvisor.Describe(choice, id => id.ToString()));
        Assert.Contains("a fitting card may show", line);
        Assert.DoesNotContain("most likely", line);
        Assert.Contains("not compared: " + G(2), line);
    }

    [Fact]
    public void OrderModePicksTheClearlyHigherShopAndAFreeOnlyWellAbove()
    {
        var shop = OrderChoice(
            Opt(EncounterOptionKind.Shop, 0.50, 1),
            Opt(EncounterOptionKind.Shop, 0.30, 2),
            Opt(EncounterOptionKind.FreeItems, 0.60, 3)
        );
        Assert.Null(shop.Pick); // free 0.60 is neither 0.25 above the shop nor 0.05 below it
        var free = OrderChoice(
            Opt(EncounterOptionKind.Shop, 0.30, 1),
            Opt(EncounterOptionKind.FreeItems, 0.60, 3)
        );
        Assert.Equal(1, free.Pick);
        var best = OrderChoice(
            Opt(EncounterOptionKind.Shop, 0.50, 1),
            Opt(EncounterOptionKind.Shop, 0.30, 2)
        );
        Assert.Equal(0, best.Pick);
        Assert.Contains(
            "most likely to show a fitting card",
            EncounterChoiceAdvisor.Describe(best, id => id.ToString())[0]
        );
    }

    private static EncounterChoiceAdvisor.Input NoCards(int a, int b) =>
        new(
            Builds,
            Array.Empty<Guid>(),
            "Vanessa",
            1,
            Array.Empty<Guid>(),
            10,
            new double[] { 1, 0, 0, 0 },
            new[]
            {
                new EncounterChoiceAdvisor.Candidate(G(a), "a"),
                new EncounterChoiceAdvisor.Candidate(G(b), "b"),
            }
        )
        {
            Income = 0,
            Rows = Rows,
            TomorrowTiers = new double[] { 1, 0, 0, 0 },
            OwnedTiers = Array.Empty<int>(),
        };

    [Fact]
    public void NoOwnedCardsUsesTheWholeHeroAndSaysSoWhenShown()
    {
        var choice = EncounterChoiceAdvisor.Advise(
            Pool(),
            new EncounterChoiceAdvisor.Input(
                Builds,
                Array.Empty<Guid>(),
                "Vanessa",
                1,
                Array.Empty<Guid>(),
                10,
                new double[] { 1, 0, 0, 0 },
                new[]
                {
                    new EncounterChoiceAdvisor.Candidate(G(50), "a"),
                    new EncounterChoiceAdvisor.Candidate(G(61), "b"),
                }
            )
            {
                Income = 0,
                Rows = Rows,
                TomorrowTiers = new double[] { 1, 0, 0, 0 },
                OwnedTiers = Array.Empty<int>(),
            },
            ShopRules.Current!.With("hero_wide_shown", 1)
        );
        Assert.Equal("Hero", choice.Basis);
        Assert.Equal(EncounterChoiceKind.PickItem, choice.Kind);
        var lines = EncounterChoiceAdvisor.Describe(choice, id => id.ToString());
        Assert.Contains("whole-hero basis", lines[0]);
        Assert.Contains("not compared", lines[1]);
    }

    [Fact]
    public void AFreeNamedCardIsFittingOrNot()
    {
        // G(2) is not in the builds: not a fitting card, chance 0, the line names the card.
        var choice = Advise(10, TwoKinds, 0, 50, 62);
        Assert.Equal(G(2), choice.Options[1].FixedCard);
        Assert.Equal(0.0, choice.Options[1].Chance);
        Assert.Contains(
            G(2) + ": not a fitting card",
            EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[1]
        );
    }

    [Fact]
    public void AllChancesBelowTheMinimumAreNotSuggested()
    {
        // Only the free pick of G(1)/G(2) (50%), raised minimum 0.6: no item pick, no economy → S37 with the fact.
        var choice = EncounterChoiceAdvisor.Advise(
            Pool(),
            new EncounterChoiceAdvisor.Input(
                Builds,
                TwoKinds,
                "Vanessa",
                1,
                Array.Empty<Guid>(),
                0,
                new double[] { 1, 0, 0, 0 },
                new[]
                {
                    new EncounterChoiceAdvisor.Candidate(G(60), "a"),
                    new EncounterChoiceAdvisor.Candidate(G(70), "b"),
                }
            )
            {
                Income = 0,
                Rows = Rows,
                TomorrowTiers = new double[] { 1, 0, 0, 0 },
                OwnedTiers = Array.Empty<int>(),
            },
            ShopRules.Current!.With("encounter_item_minimum", 0.6)
        );
        Assert.Equal(EncounterChoiceKind.NoBasis, choice.Kind);
        Assert.Null(choice.Pick);
        Assert.Contains(
            "every fitting-card chance is low (best: " + G(60) + " 50%)",
            EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[0]
        );
    }

    private static EncounterChoice AdviseFillers(params int[] candidates) =>
        EncounterChoiceAdvisor.Advise(
            Pool(fillers: true),
            new EncounterChoiceAdvisor.Input(
                Builds,
                TwoKinds,
                "Vanessa",
                1,
                Array.Empty<Guid>(),
                10,
                new double[] { 1, 0, 0, 0 },
                candidates
                    .Select(c => new EncounterChoiceAdvisor.Candidate(G(c), "i" + c))
                    .ToArray()
            )
            {
                Income = 0,
                Rows = new[]
                {
                    new DayHourRow(G(900), 1, new[] { G(52) }),
                    new DayHourRow(G(900), 2, new[] { G(52) }),
                },
                TomorrowTiers = new double[] { 1, 0, 0, 0 },
                OwnedTiers = Array.Empty<int>(),
            }
        );

    [Fact]
    public void WithAGoldPlaceTheFloorUsesTheFirstScreenAndSaysThatValue()
    {
        // Case 7 of the replay (Jay Jay 14% / 26% with rerolls against Finn's Big Bite gold +10).
        var alone = AdviseFillers(52, 70);
        var shop = alone.Options[0];
        Assert.True(
            shop.Chance < 0.20 && shop.RerollChance >= 0.20,
            $"{shop.Chance} {shop.RerollChance}"
        );
        Assert.False(alone.FloorFirstScreen);
        Assert.NotEqual(EncounterChoiceKind.PickEconomy, alone.Kind);

        var withGold = AdviseFillers(52, 80);
        Assert.True(withGold.FloorFirstScreen);
        Assert.Equal(EncounterChoiceKind.PickEconomy, withGold.Kind);
        Assert.Equal(1, withGold.Pick);
        var first = (int)Math.Round(shop.Chance!.Value * 100);
        Assert.Contains(
            $"(best: {G(52)} {first}%)",
            EncounterChoiceAdvisor.Describe(withGold, id => id.ToString())[0]
        );
    }

    [Fact]
    public void MerchantsResolveAsBeforeWhileGiftsAndEventsAreRead()
    {
        var pool = Pool();
        var state = new MerchantState(
            new[] { "Vanessa" },
            1,
            Array.Empty<Guid>(),
            Array.Empty<Guid>()
        );
        Assert.Equal(MerchantPoolKind.NotShop, pool.Resolve(G(60), state).Kind);
        Assert.Equal(
            new[] { G(1), G(2) },
            pool.Gift(G(60), state).Cards.Select(c => c.TemplateId).OrderBy(g => g)
        );
        Assert.True(pool.Encounter(G(60))!.Free);
        Assert.Equal(1, pool.Encounter(G(50))!.Rerolls);
        Assert.Equal(new[] { 9, 0 }, pool.Choices(G(90)).Select(c => c.Gold));
        Assert.Equal(5, ShopRules.Current!.EncounterRules.Count);
    }

    // Snack Time (max health + Level × 20) and Grandmaster (two of my Bronze-Gold skills, upgraded) from the data shapes.
    private const string SnackTime = """
        { "$type": "TCardEncounterEvent", "Type": "EventEncounter", "Abilities": { "0": { "Trigger": { "$type": "TTriggerOnCardSelected" },
          "Action": { "$type": "TActionPlayerModifyAttribute", "AttributeType": "HealthMax", "Operation": "Add",
            "Value": { "$type": "TReferenceValuePlayerAttributeUnscaled", "AttributeType": "Level", "Target": { "$type": "TTargetPlayerAbsolute", "TargetMode": "Player" },
              "DefaultValue": 0.0, "Modifier": { "ModifyMode": "Multiply", "Value": { "$type": "TFixedValue", "Value": 20.0 }, "ShouldRound": true } } } } } }
        """;
    private const string Grandmaster = """
        { "$type": "TCardEncounterEvent", "Type": "EventEncounter", "ExperienceAwardUponSelection": 1, "Abilities": {},
          "SelectionContext": { "SpawnContext": { "$type": "TSpawnContextQuery", "Groups": [
            { "$type": "TSpawnGroup", "Filters": [ { "$type": "TSpawnFilterQuery", "Constraints": { "$type": "ConstraintAnd", "Constraints": [
                { "$type": "ConstraintCardType", "Types": ["Skill"] }, { "$type": "ConstraintTier", "Tiers": ["Bronze", "Silver", "Gold"] } ] } },
              { "$type": "TSpawnFilterUpgrade", "UpgradeChance": 1.0, "CardType": "Skill" } ], "Limit": { "$type": "TFixedValue", "Value": 1.0 } },
            { "$type": "TSpawnGroup", "Filters": [ { "$type": "TSpawnFilterQuery", "Constraints": { "$type": "ConstraintAnd", "Constraints": [
                { "$type": "ConstraintCardType", "Types": ["Skill"] }, { "$type": "ConstraintTier", "Tiers": ["Bronze", "Silver", "Gold"] } ] } },
              { "$type": "TSpawnFilterUpgrade", "UpgradeChance": 1.0, "CardType": "Skill" } ], "Limit": { "$type": "TFixedValue", "Value": 1.0 } } ] } } }
        """;

    [Fact]
    public void EventFactsReadScaledHealthAndSkillUpgradeOffers()
    {
        var cards = PoolCards();
        cards[G(95)] = JObject.Parse(SnackTime);
        cards[G(96)] = JObject.Parse(Grandmaster);
        var pool = new MerchantPool(cards);
        EncounterChoice Run(IReadOnlyDictionary<string, int>? attrs, int[]? skillTiers) =>
            EncounterChoiceAdvisor.Advise(
                pool,
                NoCards(95, 96) with
                {
                    PlayerAttributes = attrs,
                    SkillTiers = skillTiers,
                }
            );
        var known = Run(
            new Dictionary<string, int> { ["Level"] = 13, ["HealthMax"] = 5580 },
            new[] { 0, 1, 2, 3 }
        );
        var snack = known.Options.Single(o => o.Template == G(95));
        Assert.Equal(260, snack.MaxHealth);
        var line = EncounterChoiceAdvisor.Describe(
            known,
            id => id == G(95) ? "Snack Time" : "Grandmaster"
        )[^1];
        Assert.Contains("Snack Time: max health +260 (+4.7%)", line);
        // Three skills are Bronze-Gold; two are shown, one can be bought.
        Assert.Contains("Grandmaster: upgrade one of 2 of my skills, cost unknown", line);
        Assert.Equal(3, known.Options.Single(o => o.Template == G(96)).UpgradeEligible);
        // Level unknown: no guess.
        var unknown = Run(null, null);
        var text = EncounterChoiceAdvisor.Describe(
            unknown,
            id => id == G(95) ? "Snack Time" : "Grandmaster"
        )[^1];
        Assert.Contains("Snack Time: max health: value unknown", text);
        Assert.Null(unknown.Options.Single(o => o.Template == G(95)).MaxHealth);
        // No suggestion from these facts (numbers only until checked).
        Assert.Null(known.Pick);
    }

    // S42 pool: the same cards with experience 1 on the merchants and free picks, standard sell prices,
    // and a merchant that can also show skills.
    private static MerchantPool SellPool()
    {
        var cards = PoolCards();
        foreach (var id in new[] { G(50), G(51), G(60), G(62) })
            cards[id] = JObject.Parse(
                cards[id]
                    .ToString()
                    .Replace(
                        "\"Type\": \"EventEncounter\",",
                        "\"Type\": \"EventEncounter\", \"ExperienceAwardUponSelection\": 1,"
                    )
            );
        cards[G(53)] = JObject.Parse(
            cards[G(50)].ToString().Replace("\"Item\"", "\"Item\", \"Skill\"")
        );
        var prices = JObject.Parse(
            """{ "ItemSellPrices": { "Medium": { "Bronze": 1, "Silver": 2, "Gold": 4, "Diamond": 8 } } }"""
        );
        return new MerchantPool(cards, prices);
    }

    private static EncounterChoice AdviseSell(
        int gold,
        Guid[] owned,
        IReadOnlyList<IReadOnlyCollection<Guid>> builds,
        ShopRules? rules,
        params int[] candidates
    ) =>
        EncounterChoiceAdvisor.Advise(
            SellPool(),
            new EncounterChoiceAdvisor.Input(
                builds,
                owned,
                "Vanessa",
                1,
                Array.Empty<Guid>(),
                gold,
                new double[] { 1, 0, 0, 0 },
                candidates
                    .Select(c => new EncounterChoiceAdvisor.Candidate(G(c), "i" + c))
                    .ToArray()
            )
            {
                Income = 0,
                Rows = Rows,
                TomorrowTiers = new double[] { 1, 0, 0, 0 },
                OwnedTiers = Array.Empty<int>(),
            },
            rules
        );

    private static ShopRules HighFloor => ShopRules.Current!.With("encounter_item_minimum", 0.6);

    [Fact]
    public void FreeIsSuggestedWhenNoShopCardIsAffordableAndOnlyItemsAreThere()
    {
        // Gold 0: no card in the shop at all; the free pick (50%) is below the raised floor, so S37 before S42.
        var before = EncounterChoiceAdvisor.Advise(
            Pool(),
            new EncounterChoiceAdvisor.Input(
                Builds,
                TwoKinds,
                "Vanessa",
                1,
                Array.Empty<Guid>(),
                0,
                new double[] { 1, 0, 0, 0 },
                new[]
                {
                    new EncounterChoiceAdvisor.Candidate(G(50), "a"),
                    new EncounterChoiceAdvisor.Candidate(G(60), "b"),
                }
            )
            {
                Income = 0,
                Rows = Rows,
            },
            HighFloor
        );
        Assert.Null(before.Pick); // no sell price in that pool: no S42
        var choice = AdviseSell(0, TwoKinds, Builds, HighFloor, 50, 60);
        Assert.Equal("S42", choice.Rule);
        Assert.Equal(EncounterChoiceKind.PickItem, choice.Kind);
        Assert.Equal(1, choice.Pick);
        Assert.True(choice.NothingAffordable);
        Assert.Equal(
            "Suggest " + G(60) + " · no card the gold can buy, a free item sells for gold",
            EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[0]
        );
    }

    [Fact]
    public void WithACandidateOfUnknownValueOnlyTheFactIsWritten()
    {
        var choice = AdviseSell(0, TwoKinds, Builds, HighFloor, 50, 60, 61);
        Assert.Equal("S42", choice.Rule);
        Assert.Null(choice.Pick);
        Assert.Equal(1, choice.FreeOverShops);
        Assert.Equal(
            "Rather than the shops: "
                + G(60)
                + " · no card the gold can buy, a free item sells for gold · "
                + G(61)
                + ": not comparable",
            EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[0]
        );
    }

    [Fact]
    public void AnOwnedCardTheGoldCanBuyInTheShopStopsS42()
    {
        // Every offered card is owned: no wanted card (chance 0), but G(1) and G(2) can be bought again to upgrade.
        var owned = new[] { G(10), G(11), G(1), G(2) };
        var choice = AdviseSell(10, owned, Builds, HighFloor, 50, 62);
        Assert.Equal(0.0, choice.Options[0].Chance);
        Assert.NotEqual("S42", choice.Rule);
        Assert.Null(choice.Pick);
    }

    [Fact]
    public void NothingAffordableUsesS42WithoutABasisAndInOrderMode()
    {
        var none = AdviseSell(
            0,
            Array.Empty<Guid>(),
            Array.Empty<IReadOnlyCollection<Guid>>(),
            ShopRules.Current!,
            50,
            60
        );
        Assert.Null(none.Basis);
        Assert.Equal("S42", none.Rule);
        Assert.Equal(1, none.Pick);
        Assert.True(none.NothingAffordable);

        var order = AdviseSell(0, Array.Empty<Guid>(), Builds, HighFloor, 50, 60);
        Assert.Equal("HeroOrder", order.Basis);
        Assert.True(order.HideNumbers);
        Assert.Equal("S42", order.Rule);
        Assert.Equal(1, order.Pick);
        Assert.DoesNotContain(
            "%",
            string.Join(" ", EncounterChoiceAdvisor.Describe(order, id => id.ToString()))
        );
    }

    [Fact]
    public void AShopThatSellsSkillsStopsS42()
    {
        var choice = AdviseSell(0, TwoKinds, Builds, HighFloor, 53, 60);
        Assert.True(SellPool().OffersSkills(G(53)));
        Assert.False(SellPool().OffersSkills(G(50)));
        Assert.NotEqual("S42", choice.Rule);
    }

    [Fact]
    public void AFreePickWithNoFittingCardSaysItSellsForGold()
    {
        var choice = AdviseSell(0, TwoKinds, Builds, HighFloor, 50, 62);
        Assert.Equal("S42", choice.Rule);
        Assert.Equal(0.0, choice.Options[1].Chance);
        Assert.EndsWith(
            "not a fitting card, sells for gold",
            EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[0]
        );
    }

    private static EncounterChoice AdviseMerge(
        int gold,
        Dictionary<Guid, IReadOnlyCollection<int>> ownedTiers,
        IReadOnlyList<IReadOnlyCollection<Guid>> builds,
        Guid[] owned,
        ShopRules rules,
        params int[] candidates
    ) =>
        EncounterChoiceAdvisor.Advise(
            Pool(),
            new EncounterChoiceAdvisor.Input(
                builds,
                owned,
                "Vanessa",
                1,
                Array.Empty<Guid>(),
                gold,
                new double[] { 1, 0, 0, 0 },
                candidates
                    .Select(c => new EncounterChoiceAdvisor.Candidate(G(c), "i" + c))
                    .ToArray()
            )
            {
                Income = 0,
                Rows = Rows,
                TomorrowTiers = new double[] { 1, 0, 0, 0 },
                OwnedTiers = Array.Empty<int>(),
                OwnedCardTiers = ownedTiers,
            },
            rules
        );

    [Fact]
    public void S37AddsTheChanceOfACardToUpgrade()
    {
        // Merchant G(50) shows the hero's only item G(1) at Bronze (price 3); G(1) owned at Bronze: merge chance 1.
        var owned = new[] { G(10), G(11), G(1) };
        var tiers = new Dictionary<Guid, IReadOnlyCollection<int>> { [G(1)] = new[] { 0 } };
        var choice = AdviseMerge(
            10,
            tiers,
            Builds,
            owned,
            ShopRules.Current!.With("encounter_item_minimum", 1.01),
            50,
            70
        );
        Assert.Equal("S37", choice.Rule);
        Assert.Equal(1.0, choice.Options[0].MergeChance!.Value, 6);
        // 88% is above 30%: the fact without a number.
        Assert.EndsWith(
            " · a card to upgrade may show at " + G(50),
            EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[0]
        );
        // Gold below the price: no merge chance, no fact.
        var poor = AdviseMerge(
            2,
            tiers,
            Builds,
            owned,
            ShopRules.Current!.With("encounter_item_minimum", 1.01),
            50,
            70
        );
        Assert.Equal(0.0, poor.Options[0].MergeChance);
        Assert.DoesNotContain(
            "upgrade",
            EncounterChoiceAdvisor.Describe(poor, id => id.ToString())[0]
        );
    }

    [Fact]
    public void TheUpgradeChanceIsANumberBelowThirtyPercentAndHiddenInOrderMode()
    {
        var choice = new EncounterChoice(
            new[]
            {
                Opt(EncounterOptionKind.Shop, 0.01, 1) with
                {
                    MergeChance = 0.12,
                },
                Opt(EncounterOptionKind.FreeItems, 0.01, 2),
            },
            EncounterChoiceKind.NoBasis,
            "S37",
            null,
            3,
            null,
            "Nearest",
            null
        );
        Assert.EndsWith(
            " · chance of a card to upgrade " + G(1) + " 12%",
            EncounterChoiceAdvisor.Describe(choice, id => id.ToString())[0]
        );
        var order = choice with
        {
            Kind = EncounterChoiceKind.NoBasis,
            Rule = "S39",
            Basis = "HeroOrder",
            HideNumbers = true,
            OrderLow = true,
        };
        var line = EncounterChoiceAdvisor.Describe(order, id => id.ToString())[0];
        Assert.EndsWith(" · a card to upgrade may show at " + G(1), line);
        // Below 5%: nothing.
        var low = choice with
        {
            Options = new[] { Opt(EncounterOptionKind.Shop, 0.01, 1) with { MergeChance = 0.04 } },
        };
        Assert.DoesNotContain(
            "upgrade",
            EncounterChoiceAdvisor.Describe(low, id => id.ToString())[0]
        );
    }

    private static EncounterChoice AdviseShare(params int[] candidates) =>
        AdviseShareAt(1, candidates);

    private static EncounterChoice AdviseShareAt(int level, params int[] candidates) =>
        EncounterChoiceAdvisor.Advise(
            Pool(),
            new EncounterChoiceAdvisor.Input(
                Builds,
                TwoKinds,
                "Vanessa",
                1,
                Array.Empty<Guid>(),
                10,
                new double[] { 1, 0, 0, 0 },
                candidates
                    .Select(c => new EncounterChoiceAdvisor.Candidate(G(c), "i" + c))
                    .ToArray()
            )
            {
                Income = 0,
                Rows = Rows,
                TomorrowTiers = new double[] { 1, 0, 0, 0 },
                OwnedTiers = Array.Empty<int>(),
            },
            ShopRules.Current!.With("encounter_share_pick", level)
        );

    [Fact]
    public void SharePickNamesNotComparedCandidatesAndKeepsEveryCandidatesFacts()
    {
        // Shop G(50) can show G(1), held by every build; the gold event and the monster have no cards.
        var choice = AdviseShare(50, 80, 70);
        Assert.Equal("S44", choice.Rule);
        Assert.Equal(0, choice.Pick);
        Assert.Null(choice.Share!.Values[1]);
        Assert.Null(choice.Share.Values[2]);
        var en = EncounterChoiceAdvisor.Describe(choice, id => "C" + id.ToString()[^2..]);
        Assert.Equal(
            "Suggest C50 · a card often used in similar ten-win decks is most likely to show · not compared: C80, C70",
            en[0]
        );
        Assert.StartsWith("C50: ", en[1]);
        Assert.Contains("C80: ", en[1]);
        Assert.Contains("gold +5", en[1]);
        Assert.Contains("C70: ", en[1]);
        L.Install(() => "ko", () => BppChineseLocaleMode.Mainland);
        try
        {
            var ko = EncounterChoiceAdvisor.Describe(choice, id => "C" + id.ToString()[^2..]);
            Assert.Equal(
                "C50 추천 · 비슷한 10승 덱에서 자주 쓰는 카드가 나올 가능성이 가장 큼 · 비교 못 함: C80, C70",
                ko[0]
            );
            Assert.Contains("골드 +5", ko[1]);
        }
        finally
        {
            L.Install(() => "en", () => BppChineseLocaleMode.Mainland);
        }
    }

    [Fact]
    public void SharePickWithEveryValueZeroLeavesTheUsualSuggestion()
    {
        var on = AdviseShare(70, 71);
        Assert.Null(on.Share!.Pick);
        Assert.NotEqual("S44", on.Rule);
        var off = Advise(10, TwoKinds, 0, 70, 71);
        Assert.Equal(off.Rule, on.Rule);
        Assert.Equal(off.Pick, on.Pick);
        Assert.Equal(
            EncounterChoiceAdvisor.Describe(off, id => id.ToString()),
            EncounterChoiceAdvisor.Describe(on, id => id.ToString())
        );
    }

    [Fact]
    public void SharePickReadsTheEmbeddedTableWhenNoneIsPassed()
    {
        var embedded = ShopRules.Current!.Thresholds["encounter_share_pick"] >= 1;
        Assert.Equal(embedded, EncounterChoiceAdvisor.SharePickOn(null));
        Assert.True(
            EncounterChoiceAdvisor.SharePickOn(ShopRules.Current.With("encounter_share_pick", 1))
        );
        // A call without a table gives what the embedded table gives (encounter_share_pick 0 today: no S44).
        var input = new EncounterChoiceAdvisor.Input(
            Builds,
            TwoKinds,
            "Vanessa",
            1,
            Array.Empty<Guid>(),
            10,
            new double[] { 1, 0, 0, 0 },
            new[] { 50, 80 }
                .Select(c => new EncounterChoiceAdvisor.Candidate(G(c), "i" + c))
                .ToArray()
        )
        {
            Income = 0,
            Rows = Rows,
            TomorrowTiers = new double[] { 1, 0, 0, 0 },
            OwnedTiers = Array.Empty<int>(),
        };
        var none = EncounterChoiceAdvisor.Advise(Pool(), input);
        var current = EncounterChoiceAdvisor.Advise(Pool(), input, ShopRules.Current);
        Assert.Equal(current.Rule, none.Rule);
        Assert.Equal(current.Pick, none.Pick);
        Assert.Equal(embedded, none.Rule == "S44");
    }

    [Fact]
    public void SharePickOneSkipsScreensWithAHealthCandidateAndTwoTakesEveryScreen()
    {
        // Shop G(50) with a max-health event G(95).
        var one = AdviseShareAt(1, 50, 95);
        Assert.NotNull(
            one.Options[1].MaxHealth ?? (one.Options[1].Picks.Any(p => p.MaxHealth != 0) ? 1 : null)
        );
        Assert.NotEqual("S44", one.Rule);
        var off = AdviseShareAt(0, 50, 95);
        Assert.Equal(off.Rule, one.Rule);
        Assert.Equal(
            EncounterChoiceAdvisor.Describe(off, id => id.ToString()),
            EncounterChoiceAdvisor.Describe(one, id => id.ToString())
        );
        var two = AdviseShareAt(2, 50, 95);
        Assert.Equal("S44", two.Rule);
        Assert.Equal(0, two.Pick);
        // Without the health candidate, 1 is on.
        Assert.Equal("S44", AdviseShareAt(1, 50, 80).Rule);
    }

    [Fact]
    public void PowerTextIsLeftOutWhenFewerThanTwoCandidatesHaveANumber()
    {
        foreach (var level in new[] { 0, 2 })
        {
            var choice = AdviseShareAt(level, 50, 95);
            Assert.All(choice.Options, o => Assert.True(o.HidePower));
            var text = string.Join(
                "\n",
                EncounterChoiceAdvisor.Describe(choice, id => id.ToString())
            );
            Assert.DoesNotContain("power", text);
            // S44 lists every candidate's facts: the health fact stays.
            if (level == 2)
                Assert.Contains("+200", text);
        }
    }

    [Fact]
    public void PowerTextIsOffByDefault()
    {
        Assert.Equal(0, ShopRules.Current!.Thresholds["power_text"]);
        var choice = Advise(10, TwoKinds, 0, 50, 95, 80);
        Assert.All(choice.Options, o => Assert.True(o.HidePower));
    }

    [Fact]
    public void NotComparedEventsKeepTheirDataFacts()
    {
        // Shop G(50) is suggested; the health event G(95) is not compared but keeps its fact.
        var choice = Advise(10, TwoKinds, 0, 50, 95, 80);
        Assert.Equal(0, choice.Pick);
        var lines = EncounterChoiceAdvisor.Describe(choice, id => "C" + id.ToString()[^2..]);
        var second = lines[^1];
        Assert.Contains("not compared: C95(", second);
        Assert.Contains("+200", second);
        // A gold event is an economy candidate: listed with its facts as before.
        Assert.Contains("C80: gold +5", second);
    }
}
