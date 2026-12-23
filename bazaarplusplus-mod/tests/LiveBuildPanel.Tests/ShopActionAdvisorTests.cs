using BazaarPlusPlus.Game.ChoiceGuide;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class ShopActionAdvisorTests
{
    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static readonly Guid A = G(1),
        Good = G(2),
        Weak = G(3),
        Rare = G(4),
        Coin = G(5),
        Other = G(6);

    private static IEnumerable<IReadOnlyCollection<Guid>> N(int count, params Guid[] cards) =>
        Enumerable.Range(0, count).Select(_ => (IReadOnlyCollection<Guid>)cards);

    private static readonly Guid B = G(7);
    private static readonly Guid[] Owned = { A, B };

    // The 40 builds closest to A+B: Good 20 (50%, hero 20%), Weak 10 (25%, hero 40%), Rare 1.
    private static readonly IReadOnlyCollection<Guid>[] Builds = N(20, A, B, Good)
        .Concat(N(10, A, B, Weak))
        .Concat(N(1, A, B, Rare))
        .Concat(N(9, A, B))
        .Concat(N(30, Weak))
        .Concat(N(30, Other))
        .ToArray();

    private static ShopAction Run(int? gold, int? free, params ShopOffer[] shop) =>
        ShopActionAdvisor.Recommend(Builds, Owned, shop, gold, free, null, null);

    private static string Text(ShopAction action) =>
        string.Join("\n", ShopActionAdvisor.Describe(action, id => id == Good ? "Good" : id == Coin ? "Coin" : "Card"));

    [Fact]
    public void BuysTheBestCardAboveThresholdWithGoldAndRoom()
    {
        var action = Run(10, 2, new ShopOffer(Weak, 3), new ShopOffer(Good, 6));
        Assert.Equal(ShopActionKind.Buy, action.Kind);
        Assert.Equal(Good, action.Card!.TemplateId);
        Assert.Equal(4, action.GoldLeft);
        Assert.Contains("used by 20 of the 40 ten-win builds closest to mine · whole hero 20%", Text(action));
    }

    [Fact]
    public void ShortGoldNamesTheCardAndNeverSells()
    {
        var action = Run(4, 2, new ShopOffer(Weak, 3), new ShopOffer(Good, 6));
        Assert.Equal(ShopActionKind.ShortGold, action.Kind);
        Assert.StartsWith("Good fits but is 2 gold short", Text(action));
    }

    [Fact]
    public void NoRoomSaysHowManySlots()
    {
        var action = Run(10, 0, new ShopOffer(Good, 6, 2));
        Assert.Equal(ShopActionKind.NoRoom, action.Kind);
        Assert.Equal(2, action.Short);
    }

    [Fact]
    public void BelowHeroShareCannotJudge() =>
        Assert.Equal(ShopActionKind.Weak, Run(10, 2, new ShopOffer(Weak, 3)).Kind);

    [Fact]
    public void BelowTenPercentCannotJudge()
    {
        var action = Run(10, 2, new ShopOffer(Rare, 3));
        Assert.Equal(ShopActionKind.Weak, action.Kind);
        // Two owned kinds: the table's 50% band, 20 of 40.
        Assert.StartsWith("Cannot judge · top pick Card is used by only 1 of the 40 closest ten-win builds (needs 20)", Text(action));
    }

    [Fact]
    public void EconomyCardBelowThresholdIsFlaggedNotRanked()
    {
        var action = Run(10, 2, new ShopOffer(Coin, 1, Economy: true), new ShopOffer(Good, 6));
        Assert.Equal(Good, action.Card!.TemplateId);
        Assert.Equal(new[] { Coin }, action.Economy);
        Assert.Contains("Coin: economy card", Text(action));
    }

    [Fact]
    public void EconomyCardAboveThresholdIsSuggestedAndMarked()
    {
        var action = Run(10, 2, new ShopOffer(Good, 6, Economy: true));
        Assert.Equal(ShopActionKind.Buy, action.Kind);
        Assert.True(action.CardIsEconomy);
        Assert.Empty(action.Economy);
        Assert.Contains("economy card · used by 20", Text(action));
    }

    [Fact]
    public void NoSimilarBuildMeansNoBuy()
    {
        // No more builds than the sample size: whole hero.
        var action = ShopActionAdvisor.Recommend(Builds.Take(40).ToArray(), Owned, new[] { new ShopOffer(Good, 6) }, 10, 2, null, null);
        Assert.Equal(ShopActionKind.NotSimilar, action.Kind);
        Assert.Contains("Cannot judge · no similar build", Text(action));
        Assert.Contains("whole-hero ten-win builds 50%", Text(action));
        // No badges without similar builds, so no badge legend either.
        Assert.DoesNotContain("% =", Text(action));
    }

    [Fact]
    public void TheMedianFallbackIsATableNumber()
    {
        // A and Rare: the closest builds share one owned card (median 1): similar with the table's
        // 0, whole hero with the earlier 2.
        var old = ShopRules.Current!.With("shop_minimum_median_shared", 2);
        var shop = new[] { new ShopOffer(Good, 6) };
        Assert.Equal(ShopActionKind.NotSimilar, ShopActionAdvisor.Recommend(Builds, new[] { A, Rare }, shop, 10, 2, null, null, rules: old).Kind);
        Assert.True(ShopActionAdvisor.Recommend(Builds, new[] { A, Rare }, shop, 10, 2, null, null).Similar);
    }

    [Fact]
    public void OneOwnedKindMeansMoreCardsAreNeeded()
    {
        // Duplicates and cards no build holds do not count: one kind.
        var action = ShopActionAdvisor.Recommend(Builds, new[] { A, A, Guid.NewGuid() }, new[] { new ShopOffer(Good, 6) }, 10, 2, null, null);
        Assert.Equal(ShopActionKind.FewCards, action.Kind);
        Assert.Equal("S22", action.Rule);
        Assert.Equal("Cannot judge · more cards are needed to find similar builds", Text(action));
        Assert.Empty(ShopActionAdvisor.Wanted(Builds, new[] { A }, new[] { Good }));
    }

    [Fact]
    public void TopPickMoreCommonForTheWholeHeroIsItsOwnReason()
    {
        // 5+ kinds: 20% band. Weak is in 10 of the 40 closest (25%) but 40% of the whole hero.
        var owned = new[] { A, B, G(11), G(12), G(13) };
        var builds = Builds.Select(b => b.Contains(A) ? (IReadOnlyCollection<Guid>)b.Concat(new[] { G(11), G(12), G(13) }).ToArray() : b).ToArray();
        var action = ShopActionAdvisor.Recommend(builds, owned, new[] { new ShopOffer(Weak, 3) }, 10, 2, null, null);
        Assert.Equal(ShopActionKind.HeroFavored, action.Kind);
        Assert.Equal("S21", action.Rule);
        Assert.StartsWith("Cannot judge · top pick Card is used more by the whole hero than by builds like mine", Text(action));
    }

    [Fact]
    public void HeroShareOnlyOrdersTheCards()
    {
        var fits = new TenWinFitResult(
            TenWinFitBasis.Nearest,
            40,
            new[] { new TenWinFit(A, 14, 40), new TenWinFit(Good, 12, 40) }
        );
        var hero = new Dictionary<Guid, double> { [A] = 0.05, [Good] = 0.40 };
        // (14 + 40 × 0.05) / 80 = 0.20 < (12 + 40 × 0.40) / 80 = 0.35
        Assert.Equal(Good, ShopActionAdvisor.Ordered(fits, hero, 40)[0].TemplateId);
        Assert.Equal(A, ShopActionAdvisor.Ordered(fits, hero, 0)[0].TemplateId);
        Assert.Equal(30, ShopActionAdvisor.Ordered(fits, hero, 40)[0].Percent);
    }

    [Fact]
    public void PlacementNeedsOneAreaLargeEnough()
    {
        // 1 free board + 1 free stash = 2 total, but a medium card fits in neither.
        var action = ShopActionAdvisor.Recommend(Builds, Owned, new[] { new ShopOffer(Good, 6, 2) }, 10, 2, null, null, place: 1);
        Assert.Equal(ShopActionKind.NoRoom, action.Kind);
        Assert.Equal(1, action.Short);
    }

    [Fact]
    public void WarnsToClearSlotsForTomorrowsItems()
    {
        var shop = new[] { new ShopOffer(Good, 6) };
        var action = ShopActionAdvisor.Recommend(Builds, Owned, shop, 10, 2, new TomorrowItems(2, false, 1), null);
        Assert.Equal(1, action.ClearForTomorrow);
        Assert.Contains("2 items tomorrow · 1 free → clear 1", Text(action));
        Assert.Contains("1 card(s) also give items each hour", Text(action));

        var unknown = ShopActionAdvisor.Recommend(Builds, Owned, shop, 10, 2, new TomorrowItems(0, true, 0), null);
        Assert.Contains("tomorrow's item count unknown", Text(unknown));
    }

    [Fact]
    public void TomorrowCountsSlotsAndNamesUnknownSizes()
    {
        // 2 items: one medium (2 slots), one of unknown size (1 slot) → 3 slots; 2 free, buy 1 → clear 2.
        var items = new TomorrowItems(2, false, 0, Slots: 3, SizeUnknown: 1);
        var action = ShopActionAdvisor.Recommend(Builds, Owned, new[] { new ShopOffer(Good, 6) }, 10, 2, items, null);
        Assert.Equal(2, action.ClearForTomorrow);
        Assert.Contains("clear 2 (1 of unknown size, counted as 1 slot)", Text(action));
    }

    [Fact]
    public void JulesGoldTargetOnlyWarns()
    {
        Assert.Equal(20, ShopActionAdvisor.GoldTarget("Jules", 4));
        Assert.Null(ShopActionAdvisor.GoldTarget("Vanessa", 4));
        var action = ShopActionAdvisor.Recommend(Builds, Owned, new[] { new ShopOffer(Good, 6) }, 10, 2, null, 20);
        Assert.Equal(ShopActionKind.Buy, action.Kind);
        Assert.Contains("16 below the guide's 20-gold target", Text(action));
    }

    [Fact]
    public void AtMostTwoLinesWithLegendAndNoWinRate()
    {
        var lines = ShopActionAdvisor.Describe(Run(10, 2, new ShopOffer(Good, 6)), _ => "X");
        Assert.True(lines.Count <= 2);
        Assert.All(lines, line => Assert.DoesNotContain("\n", line));
        Assert.Contains("% = share of the 40 ten-win builds closest to mine", lines[1]);
        Assert.DoesNotContain("win rate", string.Join(" ", lines));
    }

    [Fact]
    public void UnreadableGoldOrSlotsCannotJudge()
    {
        Assert.Equal(ShopActionKind.Unknown, Run(null, 2, new ShopOffer(Good, 6)).Kind);
        Assert.Equal(ShopActionKind.Unknown, Run(10, null, new ShopOffer(Good, 6)).Kind);
    }

    private static readonly Dictionary<int, IReadOnlyList<double>> Tiers = new()
    {
        [6] = new[] { 0, 0.95, 0.05, 0 },
        [7] = new[] { 0, 0.8, 0.2, 0 },
        [8] = new[] { 0, 0.6, 0.4, 0 },
    };

    private static IReadOnlyList<double>? TierOf(int day) => Tiers.TryGetValue(day, out var w) ? w : null;

    [Fact]
    public void TierShareAddsTheStartingTierAndAbove()
    {
        Assert.Equal(0.1, ShopActionAdvisor.TierShare(2, new[] { 0, 0.9, 0.05, 0.05 })!.Value, 6);
        Assert.Equal(1.0, ShopActionAdvisor.TierShare(0, new[] { 0.5, 0.5, 0, 0 })!.Value, 6);
    }

    [Fact]
    public void TierOutlookShowsTodayAndNextDaysForNearestSample()
    {
        var fits = TenWinFitAdvisor.Rank(Builds, Owned, new[] { Good });
        var text = ShopActionAdvisor.TierOutlook(fits, fits.Fits[0], "Good", 2, 6, TierOf);
        Assert.Equal("often used Good starts at Gold · today (day 6) Gold+ 5% · day 7 20% · day 8 40% · regular shop tier table", text);
    }

    [Fact]
    public void TierOutlookHiddenWithoutDataOrSimilarBuilds()
    {
        var fits = TenWinFitAdvisor.Rank(Builds, Owned, new[] { Good });
        Assert.Null(ShopActionAdvisor.TierOutlook(fits, fits.Fits[0], "Good", 2, 3, TierOf));
        Assert.Null(ShopActionAdvisor.TierOutlook(fits, fits.Fits[0], "Good", 1, 6, _ => new[] { 0, 1.0, 0, 0 }));
        var hero = TenWinFitAdvisor.Rank(Builds, new[] { A }, new[] { Good });
        Assert.Equal(TenWinFitBasis.Hero, hero.Basis);
        Assert.Null(ShopActionAdvisor.TierOutlook(hero, hero.Fits[0], "Good", 2, 6, TierOf));
    }

    private static double[] Float(params float[] values) => values.Select(v => (double)v).ToArray();

    [Fact]
    public void FloatRoundingDoesNotShowASureTier()
    {
        var day6 = Float(0f, 0.95f, 0.05f, 0f);
        var fits = TenWinFitAdvisor.Rank(Builds, Owned, new[] { Good });
        Assert.Null(ShopActionAdvisor.TierOutlook(fits, fits.Fits[0], "Good", 1, 6, _ => day6));
    }

    [Fact]
    public void DaysWhoseTableDoesNotAddUpAreLeftOut()
    {
        var day11 = Float(0f, 0.4f, 0.55f, 0.05f);
        var day12 = Float(0f, 0.2f, 0.55f, 0.05f); // adds up to 0.8
        IReadOnlyList<double>? Table(int day) => day == 11 ? day11 : day == 12 ? day12 : null;
        var fits = TenWinFitAdvisor.Rank(Builds, Owned, new[] { Good });

        Assert.Null(ShopActionAdvisor.TierShare(2, day12));
        Assert.Null(ShopActionAdvisor.TierOutlook(fits, fits.Fits[0], "Good", 2, 12, Table));
        var text = ShopActionAdvisor.TierOutlook(fits, fits.Fits[0], "Good", 2, 11, Table);
        Assert.Equal("often used Good starts at Gold · today (day 11) Gold+ 60% · regular shop tier table", text);
    }

    // Economy buy: Coin is not in the ten-win builds; Cash Register-like gain 3 gold a day, 3 items.
    private static ShopOffer Register(int price = 4) =>
        new(Coin, price, 2, Economy: true) { Sell = 2, Gain = new EconomyGain(EconomyEarn.WalletPerDay, 3) { Items = 3 } };

    private static ShopAction RunEconomy(int gold, int free, int due, params ShopOffer[] shop) =>
        RunOnDay(3, gold, free, due, shop);

    private static ShopAction RunOnDay(int day, int gold, int free, int due, params ShopOffer[] shop) =>
        ShopActionAdvisor.Recommend(Builds, Owned, shop, gold, free, new TomorrowItems(due, false, 0), null, day: day);

    [Fact]
    public void EconomyBuyOnlyUpToDaySix()
    {
        Assert.Equal(ShopActionKind.EconomyBuy, RunOnDay(6, 10, 6, 1, Register()).Kind);
        var late = RunOnDay(7, 10, 6, 1, Register());
        Assert.NotEqual(ShopActionKind.EconomyBuy, late.Kind);
        Assert.Contains(Coin, late.Economy); // still listed as a note
        Assert.NotEqual(ShopActionKind.EconomyBuy, ShopActionAdvisor.Recommend(Builds, Owned, new[] { Register() }, 10, 6, new TomorrowItems(1, false, 0), null).Kind);
    }

    [Fact]
    public void FittingCardShortOfGoldOrRoomKeepsTheGold()
    {
        // Good fits but costs 12 with 10 gold: no economy buy instead.
        Assert.Equal(ShopActionKind.ShortGold, RunEconomy(10, 9, 0, new ShopOffer(Good, 12), Register()).Kind);
        // Good (size 3) fits but only 2 slots in one place.
        var noRoom = ShopActionAdvisor.Recommend(Builds, Owned, new[] { new ShopOffer(Good, 6, 3), Register() }, 20, 9, new TomorrowItems(0, false, 0), null, place: 2, day: 3);
        Assert.Equal(ShopActionKind.NoRoom, noRoom.Kind);
    }

    [Fact]
    public void DayBasedCardComesBeforeHourCount()
    {
        var hourly = new ShopOffer(Weak, 8, 2, Economy: true) { Sell = 4, Gain = new EconomyGain(EconomyEarn.SellPerHour, 4) };
        var daily = Register(4) with { Gain = new EconomyGain(EconomyEarn.WalletPerDay, 1) { Items = 1 } }; // 2 days vs 1 hour start
        var action = RunEconomy(20, 9, 0, hourly, daily);
        Assert.Equal(Coin, action.Card!.TemplateId);
    }

    [Fact]
    public void EconomyBuyWhenNoTenWinBuyAndRoomForItsItems()
    {
        var action = RunEconomy(10, 6, 1, new ShopOffer(Weak, 3), Register());
        Assert.Equal(ShopActionKind.EconomyBuy, action.Kind);
        Assert.Equal("Suggest: buy Coin · breaks even in 1 day(s) · 4 gold, 6 left", Text(action).Split('\n')[0]);
        Assert.Empty(action.Economy);
    }

    [Fact]
    public void NoEconomyBuyWhenShortOfGoldOrRoom()
    {
        Assert.NotEqual(ShopActionKind.EconomyBuy, RunEconomy(3, 6, 1, Register()).Kind);
        // 2 for the card + 3 change + 1 due tomorrow = 6 > 5 free.
        Assert.NotEqual(ShopActionKind.EconomyBuy, RunEconomy(10, 5, 1, Register()).Kind);
        Assert.Equal(ShopActionKind.EconomyBuy, RunEconomy(10, 6, 1, Register()).Kind);
        // Unknown count of tomorrow's items: room cannot be checked.
        var unknown = ShopActionAdvisor.Recommend(Builds, Owned, new[] { Register() }, 10, 9, new TomorrowItems(0, true, 0), null);
        Assert.NotEqual(ShopActionKind.EconomyBuy, unknown.Kind);
    }

    [Fact]
    public void DaysOneToThreeTurnSaveGoldIntoS43AndDayFourKeepsIt()
    {
        ShopAction On(int day, params ShopOffer[] shop) =>
            ShopActionAdvisor.Recommend(Builds, Owned, shop, 10, 6, new TomorrowItems(0, false, 0), null, day: day, nextShops: 0.12);
        var early = On(3, new ShopOffer(Weak, 3));
        Assert.Equal("S43", early.Rule);
        Assert.Equal(ShopActionKind.Weak, early.Kind);
        var lines = Text(early).Split('\n');
        Assert.Equal("Cannot judge · on days 1-3 the ten-win decks cannot tell cards apart", lines[0].Split(" · used by")[0]);
        Assert.DoesNotContain("save gold", Text(early));
        Assert.DoesNotContain("early cards score low", Text(early)); // said once, by the S43 line
        Assert.False(ShopActionAdvisor.NeedsNextShops(early) && early.Kind == ShopActionKind.SaveGold);
        var late = On(4, new ShopOffer(Weak, 3));
        Assert.Equal("S25", late.Rule);
        Assert.Equal(ShopActionKind.SaveGold, late.Kind);
        // Gold shortage stays on day 3 (S14).
        var shortGold = On(3, new ShopOffer(Good, 12));
        Assert.Equal(ShopActionKind.ShortGold, shortGold.Kind);
        Assert.Equal("S14", shortGold.Rule);
        // Days 1-3 badge legend: the last-day sentence instead of the sample sentence.
        var buy = On(2, new ShopOffer(Good, 6));
        Assert.Equal(ShopActionKind.Buy, buy.Kind);
        Assert.EndsWith("% = ten-win decks' last day; early cards score low", Text(buy));
        Assert.Contains("% = share of the", Text(On(4, new ShopOffer(Good, 6))));
    }

    [Fact]
    public void S43KeepsTheUpgradeFact()
    {
        var x = G(98);
        var action = ShopActionAdvisor.Recommend(Builds, Owned.Append(x).ToArray(), new[] { new ShopOffer(Weak, 3), new ShopOffer(x, 2) { Tier = "Bronze" } }, 10, 6, new TomorrowItems(0, false, 0), null, day: 2, nextShops: 0.12,
            ownedTiers: new Dictionary<Guid, IReadOnlyCollection<string>> { [x] = new[] { "Bronze" } });
        Assert.Equal("S43", action.Rule);
        Assert.Contains("X: buying it upgrades it (Bronze → Silver)", ShopActionAdvisor.Describe(action, id => id == x ? "X" : "Card")[^1]);
    }

    [Fact]
    public void TenWinBuyComesFirstAndFormulaOnlyCardsAreNotSuggested()
    {
        Assert.Equal(ShopActionKind.Buy, RunEconomy(20, 9, 0, new ShopOffer(Good, 6), Register()).Kind);
        var formulaOnly = new ShopOffer(Coin, 4, 1, Economy: true) { Sell = 2 };
        Assert.NotEqual(ShopActionKind.EconomyBuy, RunEconomy(20, 9, 0, formulaOnly).Kind);
    }

    [Fact]
    public void SaveGoldOnlyWhenNothingFitsAndNextShopsBeatTheMargin()
    {
        ShopAction With(double? next, params ShopOffer[] shop) =>
            ShopActionAdvisor.Recommend(Builds, Owned, shop, 10, 6, new TomorrowItems(0, false, 0), null, day: 4, nextShops: next);
        // Within 3 shops: 1 − (1 − 0.12)^3 ≈ 32% ≥ 27%. The chance itself is not shown.
        var save = With(0.12, new ShopOffer(Weak, 3));
        Assert.Equal(ShopActionKind.SaveGold, save.Kind);
        Assert.Equal("S25", save.Rule);
        Assert.Equal("Suggest: save gold · no fitting card here now; the next shops may show one", Text(save).Split('\n')[0]);
        Assert.DoesNotContain("%", Text(save).Split('\n')[0]);
        Assert.Equal(ShopActionKind.Weak, With(0.09, new ShopOffer(Weak, 3)).Kind); // 1 − 0.91^3 ≈ 25% < 27%
        Assert.Equal(ShopActionKind.Weak, With(null, new ShopOffer(Weak, 3)).Kind); // no evidence
        Assert.Equal(ShopActionKind.Buy, With(0.9, new ShopOffer(Good, 6)).Kind); // a fitting card here
        Assert.Equal(ShopActionKind.ShortGold, With(0.9, new ShopOffer(Good, 12)).Kind);
        Assert.Equal(ShopActionKind.EconomyBuy, With(0.9, new ShopOffer(Weak, 3), Register()).Kind); // economy comes first
    }

    [Fact]
    public void NextShopsAreNeededOnlyWhenNothingHereCanBeBought()
    {
        var shop = new[] { new ShopOffer(Weak, 3) };
        var owned5 = new[] { A, B, G(11), G(12), G(13) };
        var builds5 = Builds.Select(b => b.Contains(A) ? (IReadOnlyCollection<Guid>)b.Concat(new[] { G(11), G(12), G(13) }).ToArray() : b).ToArray();
        ShopAction R(IReadOnlyCollection<Guid>[] builds, Guid[] owned, ShopOffer[] offers, double? next = null) =>
            ShopActionAdvisor.Recommend(builds, owned, offers, 10, 6, new TomorrowItems(0, false, 0), null, day: 4, nextShops: next);
        // The three cases that need the next shops.
        Assert.True(ShopActionAdvisor.NeedsNextShops(R(Builds, Owned, new[] { new ShopOffer(Rare, 3) }))); // Weak
        Assert.True(ShopActionAdvisor.NeedsNextShops(R(Builds, Owned, new[] { new ShopOffer(G(99), 3) }))); // NoMatch
        var hero = R(builds5, owned5, shop);
        Assert.Equal(ShopActionKind.HeroFavored, hero.Kind);
        Assert.True(ShopActionAdvisor.NeedsNextShops(hero));
        // ... and not when something here can be bought, or with too few cards.
        Assert.False(ShopActionAdvisor.NeedsNextShops(R(Builds, Owned, new[] { new ShopOffer(Good, 6) })));
        Assert.False(ShopActionAdvisor.NeedsNextShops(R(Builds, new[] { A }, shop)));
        // HeroFavored with good next shops saves gold (S26) and names the chance; no badge legend change.
        var save = R(builds5, owned5, shop, 0.2);
        Assert.Equal(ShopActionKind.SaveGold, save.Kind);
        Assert.Equal("S26", save.Rule);
        Assert.Equal("Suggest: save gold · top pick: Card (used more by the whole hero); the next shops may show a fitting card", Text(save).Split('\n')[0]);
        Assert.StartsWith("Cannot judge · top pick Card is used more by the whole hero", Text(R(builds5, owned5, shop, 0.05)));
    }

    // Five other owned kinds (20% band) plus M, an owned Silver card that sits in the 20 Good builds.
    private static readonly Guid M = G(20);
    private static readonly Guid[] OwnedM = { A, B, G(11), G(12), G(13), M };
    private static readonly IReadOnlyCollection<Guid>[] BuildsM = Builds
        .Select((b, i) => b.Contains(A) ? (IReadOnlyCollection<Guid>)b.Concat(new[] { G(11), G(12), G(13) }).Concat(i < 20 ? new[] { M } : Array.Empty<Guid>()).ToArray() : b)
        .ToArray();

    private static ShopAction RunM(int gold, string ownedTier, params ShopOffer[] shop) =>
        ShopActionAdvisor.Recommend(BuildsM, OwnedM, shop, gold, 0, new TomorrowItems(0, false, 0), null, day: 3,
            ownedTiers: new Dictionary<Guid, IReadOnlyCollection<string>> { [M] = new[] { ownedTier } });

    private static string TextM(ShopAction action) =>
        string.Join("\n", ShopActionAdvisor.Describe(action, id => id == M ? "M" : id == Good ? "Good" : "Card"));

    [Fact]
    public void SameTierOwnedCardIsAMergeThatUsesNoSlot()
    {
        // No free slot, Weak is a hero-wide favourite: the merge (50% of the closest, hero 20%) is suggested.
        var action = RunM(10, "Silver", new ShopOffer(Weak, 3), new ShopOffer(M, 4) { Tier = "Silver" });
        Assert.Equal(ShopActionKind.Merge, action.Kind);
        Assert.Equal("S27", action.Rule);
        Assert.Equal(M, action.Card!.TemplateId);
        Assert.Equal(50, action.Card.Percent);
        Assert.Equal(6, action.GoldLeft);
        Assert.Equal(0, action.Taken); // no slot used
        Assert.Null(action.ClearForTomorrow);
        Assert.Equal(5, ShopActionAdvisor.OwnedKinds(BuildsM, OwnedM.Where(id => id != M))); // kinds without the card
        Assert.Equal(50, action.MergePercents[M]);
        Assert.StartsWith("Suggest: merge M · Silver → Gold · no slot used · 4 gold, 6 left", TextM(action));
    }

    [Fact]
    public void MergeShortOfGoldKeepsTheGold()
    {
        var action = RunM(3, "Silver", new ShopOffer(M, 4) { Tier = "Silver" });
        Assert.Equal(ShopActionKind.MergeShortGold, action.Kind);
        Assert.Equal("S28", action.Rule);
        Assert.StartsWith("M merge fits but is 1 gold short (3 left)", TextM(action));
    }

    [Fact]
    public void NewCardSuggestionStaysAndTheMergeIsANote()
    {
        var action = RunM(10, "Silver", new ShopOffer(Good, 6), new ShopOffer(M, 4) { Tier = "Silver" });
        // No free slot: the new card is "no room"; the merge needs none, but the order is unproven, so it is a note.
        Assert.Equal(ShopActionKind.NoRoom, action.Kind);
        Assert.Equal(Good, action.Card!.TemplateId);
        Assert.Contains("M merge also possible · no slot used · 4 gold", TextM(action).Split('\n')[1]);
    }

    [Fact]
    public void AMergeTheLinesDoNotNameIsAddedAsAFact()
    {
        // X is owned at Bronze and in no ten-win build: no merge suggestion or note, but buying it still upgrades it.
        var x = G(98);
        var action = ShopActionAdvisor.Recommend(BuildsM, OwnedM.Append(x).ToArray(), new[] { new ShopOffer(x, 2) { Tier = "Bronze" } }, 10, 4, new TomorrowItems(0, false, 0), null, day: 3,
            ownedTiers: new Dictionary<Guid, IReadOnlyCollection<string>> { [x] = new[] { "Bronze" } });
        Assert.Null(action.MergeCard);
        Assert.Single(action.MergeOffers);
        var lines = ShopActionAdvisor.Describe(action, id => id == x ? "X" : "Card");
        Assert.Contains("X: buying it upgrades it (Bronze → Silver)", lines[^1]);
        // Not affordable: no fact.
        var poor = ShopActionAdvisor.Recommend(BuildsM, OwnedM.Append(x).ToArray(), new[] { new ShopOffer(x, 2) { Tier = "Bronze" } }, 1, 4, new TomorrowItems(0, false, 0), null, day: 3,
            ownedTiers: new Dictionary<Guid, IReadOnlyCollection<string>> { [x] = new[] { "Bronze" } });
        Assert.Empty(poor.MergeOffers);
    }

    [Fact]
    public void AMergeAlreadySuggestedIsNotRepeated()
    {
        var action = RunM(10, "Silver", new ShopOffer(M, 4) { Tier = "Silver" });
        Assert.Equal(ShopActionKind.Merge, action.Kind);
        Assert.DoesNotContain("upgrades it", TextM(action));
    }

    private static ShopAction RunMFree(int gold, params ShopOffer[] shop) =>
        ShopActionAdvisor.Recommend(BuildsM, OwnedM, shop, gold, 4, new TomorrowItems(0, false, 0), null, day: 3,
            ownedTiers: new Dictionary<Guid, IReadOnlyCollection<string>> { [M] = new[] { "Silver" } });

    private static string? Second(ShopAction action) => TextM(action).Split('\n').Skip(1).FirstOrDefault();

    [Theory]
    [InlineData(10, "M merge also possible · no slot used · 4 gold")] // 6 + 4 ≤ 10: both
    [InlineData(8, "one of the two: merge M · no slot used · 4 gold")] // 2 left after Good: one of them
    [InlineData(6, "one of the two: merge M · no slot used · 4 gold")] // nothing left after Good
    public void MergeNoteNextToABuyChecksTheGold(int gold, string note)
    {
        var action = RunMFree(gold, new ShopOffer(Good, 6), new ShopOffer(M, 4) { Tier = "Silver" });
        Assert.Equal(ShopActionKind.Buy, action.Kind);
        Assert.Contains(note, Second(action));
    }

    [Fact]
    public void NoMergeNoteWithoutAPriceOrWhenTheGoldIsShort()
    {
        // Price unread.
        var unread = RunMFree(10, new ShopOffer(Good, 6), new ShopOffer(M, null) { Tier = "Silver" });
        Assert.DoesNotContain("merge", Second(unread) ?? "");
        // Buy: merge dearer than all the gold.
        var dear = RunMFree(10, new ShopOffer(Good, 6), new ShopOffer(M, 11) { Tier = "Silver" });
        Assert.Equal(ShopActionKind.Buy, dear.Kind);
        Assert.DoesNotContain("merge", Second(dear) ?? "");
        // NoRoom: merge dearer than the gold.
        var noRoom = RunM(3, "Silver", new ShopOffer(Good, 2), new ShopOffer(M, 4) { Tier = "Silver" });
        Assert.Equal(ShopActionKind.NoRoom, noRoom.Kind);
        Assert.DoesNotContain("merge", Second(noRoom) ?? "");
    }

    [Fact]
    public void ShortGoldMergeNoteSaysHowShortTheNewCardGets()
    {
        var action = RunMFree(5, new ShopOffer(Good, 6), new ShopOffer(M, 4) { Tier = "Silver" });
        Assert.Equal(ShopActionKind.ShortGold, action.Kind);
        Assert.Contains("M merge also possible · no slot used · 4 gold · then Good is 5 gold short", Second(action));
        // Short of the merge too: no note.
        var none = RunMFree(3, new ShopOffer(Good, 6), new ShopOffer(M, 4) { Tier = "Silver" });
        Assert.DoesNotContain("merge", Second(none) ?? "");
    }

    [Theory]
    [InlineData("Gold", "Silver")] // a different tier: unconfirmed
    [InlineData("Diamond", "Diamond")] // top tiers: unconfirmed
    [InlineData("Legendary", "Legendary")]
    public void OnlySameTierBronzeToGoldMerges(string owned, string shop)
    {
        var action = RunM(10, owned, new ShopOffer(M, 4) { Tier = shop });
        Assert.NotEqual(ShopActionKind.Merge, action.Kind);
        Assert.Null(action.MergeCard);
        Assert.Empty(action.MergePercents);
    }

    [Fact]
    public void WithoutTiersNothingChanges()
    {
        var shop = new[] { new ShopOffer(Weak, 3), new ShopOffer(M, 4) { Tier = "Silver" } };
        var plain = ShopActionAdvisor.Recommend(BuildsM, OwnedM, shop, 10, 0, new TomorrowItems(0, false, 0), null, day: 3);
        Assert.Null(plain.MergeCard);
        Assert.NotEqual(ShopActionKind.Merge, plain.Kind);
    }

    [Fact]
    public void WantedUsesTheBuyThreshold()
    {
        var wanted = ShopActionAdvisor.Wanted(Builds, Owned, new[] { Good, Weak, Rare, A });
        Assert.Equal(new[] { Good }, wanted.ToArray());
    }
}
