#nullable enable

using System.Globalization;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>What a candidate on the "where to go" screen is, from the card data.</summary>
public enum EncounterOptionKind
{
    /// <summary>A merchant selling items: chance of at least one wanted card the gold can buy.</summary>
    Shop,

    /// <summary>Hands out items for free: chance that what it shows holds a wanted card.</summary>
    FreeItems,

    /// <summary>Hands out items that are not free: price unknown here, no number.</summary>
    PaidItems,

    Skills,
    Monster,

    /// <summary>An event whose picks give fixed gold or income (none takes income away).</summary>
    Economy,

    /// <summary>Events, pedestals and anything the data does not let us read.</summary>
    Other,
}

public sealed record EncounterOption(
    Guid Template,
    string? Instance,
    EncounterOptionKind Kind,
    double? Chance,
    int Cards,
    int Wanted,
    int? Limit,
    int? Experience,
    int? Gold,
    string? Reason
)
{
    /// <summary>Shops: the chance with the rerolls the gold allows (null: no reroll affordable).</summary>
    public double? RerollChance { get; init; }

    public int RerollsUsed { get; init; }

    /// <summary>Events: best fixed income and max health among the picks; card upgrade or enchant offered.</summary>
    public int? Income { get; init; }

    public int? MaxHealth { get; init; }

    public bool Upgrade { get; init; }

    /// <summary>Owned cards an unconditioned upgrade could take (below Diamond); null when not readable.</summary>
    public int? UpgradeCards { get; init; }

    public bool Enchant { get; init; }

    /// <summary>An event pick takes income away (borrowing): never suggested on its own.</summary>
    public bool IncomeLoss { get; init; }

    /// <summary>Shops: chance that the first screen shows an owned card at its tier (Bronze-Gold) the gold can buy (a merge).</summary>
    public double? MergeChance { get; init; }

    /// <summary>The one item card the data gives here (free gift of a named card), else null.</summary>
    public Guid? FixedCard { get; init; }

    /// <summary>Events: max health as a share of the current max health (Snack Time +260 of 5580 = 4.7%).</summary>
    public double? MaxHealthShare { get; init; }

    /// <summary>
    /// Shops and free items: chance of a card that fits a little (10%+ of similar builds and at least the hero-wide
    /// share), counted only when no card passes the buy threshold. Display only, never suggested on.
    /// </summary>
    public double? WeakChance { get; init; }

    /// <summary>Expected power gain (EncounterPower), or null when the board is not known.</summary>
    public PowerValue? Power { get; init; }

    /// <summary>Shops: the groups the offer is drawn from; free items: the cards and fixed tiers (for EncounterPower).</summary>
    public IReadOnlyList<MerchantGroup>? Groups { get; init; }

    public IReadOnlyList<MerchantCard>? GiftCards { get; init; }

    /// <summary>Power text left off screen: fewer than two candidates on the screen have a power number.</summary>
    public bool HidePower { get; init; }

    /// <summary>Events: a pick turns one of my cards into a random card (Mandala).</summary>
    public bool Transform { get; init; }

    /// <summary>Events: the item cards handed out or spawned, at their starting tier (for EncounterPower).</summary>
    public IReadOnlyList<MerchantCard> EventItems { get; init; } = Array.Empty<MerchantCard>();

    /// <summary>Events: item kinds handed out for free from the event's list (Rest), else 0.</summary>
    public int GivenItemKinds { get; init; }

    /// <summary>Events: item kinds a pick spawns (Gumball Machine), else 0.</summary>
    public int SpawnedItemKinds { get; init; }

    /// <summary>Events: each pick's own health, regen and experience (only one pick is taken).</summary>
    public IReadOnlyList<PickFact> Picks { get; init; } = Array.Empty<PickFact>();

    /// <summary>Events: health regeneration from the pick's abilities.</summary>
    public int? HealthRegen { get; init; }

    /// <summary>Events: fixed experience from the pick's abilities.</summary>
    public int? EventExperience { get; init; }

    /// <summary>Events: attributes the pick changes by an amount that could not be worked out (HealthMax, Gold ...).</summary>
    public IReadOnlyList<string> UnknownAmounts { get; init; } = Array.Empty<string>();

    /// <summary>Upgraded copies of owned cards on offer (Grandmaster), else null.</summary>
    public UpgradeOffer? Upgrades { get; init; }

    /// <summary>Owned cards the upgrade offer can take (skills Bronze-Gold for Grandmaster); null when unknown.</summary>
    public int? UpgradeEligible { get; init; }

    /// <summary>Events: gold and income that scale with a player attribute (facts only, not used by the rules).</summary>
    public int? ScaledGold { get; init; }

    public int? ScaledIncome { get; init; }
}

/// <summary>A row of the encounter rules ([만남 규칙] in shop-rules.txt).</summary>
public enum EncounterChoiceKind
{
    PickItem,
    PickEconomy,
    Close,
    MonsterOnly,
    NoBasis,
    Unknown,
}

// Basis: "Nearest" (similar builds), "Hero" (every ten-win build of the hero, 0-1 card kinds) or null
// (no basis for items). NextAverage: next-shop average with the same wanted cards (later today and
// tomorrow, 3 offers, gold + income). Runner: the second item candidate when the two are close.
/// <summary>One event pick: max health, regen and experience it gives; Today when it lasts until the end of the day.</summary>
public sealed record PickFact(int MaxHealth, int HealthRegen, int Experience, bool Today);

public sealed record EncounterChoice(
    IReadOnlyList<EncounterOption> Options,
    EncounterChoiceKind Kind,
    string Rule,
    int? Pick,
    int OwnedKinds,
    double? Threshold,
    string? Basis,
    double? NextAverage,
    int? Runner = null
)
{
    /// <summary>Ten-win share chooser result (values per candidate, null = not compared); decides only as S44.</summary>
    public EncounterShare.Result? Share { get; init; }

    /// <summary>encounter_item_minimum: a best item chance below it is not suggested.</summary>
    public double ItemMinimum { get; init; } = 0.20;

    /// <summary>The floor was compared with the first-screen chance (a gold-giving place was there), not with rerolls.</summary>
    public bool FloorFirstScreen { get; init; }

    /// <summary>Whole-hero basis in order only: the numbers did not pass calibration, their order did.</summary>
    public bool HideNumbers { get; init; }

    /// <summary>Diagnostics for the advice log: owned kinds, threshold, cards over it, the three just under it (id and percent).</summary>
    public int WantedCount { get; init; }

    public IReadOnlyList<(Guid Card, int Percent)> BelowThreshold { get; init; } =
        Array.Empty<(Guid, int)>();

    /// <summary>Order mode: every item chance is below encounter_item_minimum.</summary>
    public bool OrderLow { get; init; }

    /// <summary>S42 facts only: the free pick that cannot be worse than any shop, with a candidate of unknown value beside it (no pick, no border).</summary>
    public int? FreeOverShops { get; init; }

    /// <summary>S42: no card at all is affordable in the shops (no fit basis needed).</summary>
    public bool NothingAffordable { get; init; }

    internal double FloorValue(EncounterOption option) =>
        FloorFirstScreen ? option.Chance ?? 0 : option.RerollChance ?? option.Chance ?? 0;
}

/// <summary>
/// The "where to go" screen (rule ③ of the managing session). Item candidates get one yardstick,
/// the chance of at least one wanted card in hand: a merchant from its own offer size and reroll
/// rules with the gold it leaves, a free pick from its offer. The best one is suggested when it is at
/// least the next-shop average (same wanted cards) and clearly above the next item candidate;
/// otherwise an event paying fixed gold or income is suggested (the user's rule: save gold when the
/// shop is unlikely to pay off). Monsters show only their data rewards; nothing about a fight is
/// worked out. With 0-1 owned card kinds the wanted cards are the hero-wide ones (shown so).
/// </summary>
public static class EncounterChoiceAdvisor
{
    public sealed record Candidate(Guid Template, string? Instance);

    /// <summary>
    /// Whether a selectable card is a place to judge. A player fight is not: it has no card data, and the
    /// game gives it a placeholder template (DTOUtils.CreateCard uses the monster Viper), whose rewards
    /// would be shown although a player fight pays none.
    /// </summary>
    public static bool IsPlace(Guid template, string? cardType) =>
        template != Guid.Empty && cardType != "PvpEncounter";

    public sealed record Input(
        IReadOnlyList<IReadOnlyCollection<Guid>> Builds,
        IReadOnlyCollection<Guid> Owned,
        string Hero,
        int Day,
        IReadOnlyCollection<Guid> Skills,
        int? Gold,
        IReadOnlyList<double>? DayTiers,
        IReadOnlyList<Candidate> Candidates
    )
    {
        public int? Income { get; init; }

        /// <summary>Tiers of the owned items (0 Bronze .. 3 Diamond, 4 Legendary), for upgrade counts.</summary>
        public IReadOnlyList<int>? OwnedTiers { get; init; }

        public IReadOnlyList<DayHourRow>? Rows { get; init; }

        public Guid? Current { get; init; }

        /// <summary>Owned card id → its tiers (0 Bronze .. 3 Diamond), for the merge chance.</summary>
        public IReadOnlyDictionary<Guid, IReadOnlyCollection<int>>? OwnedCardTiers { get; init; }

        /// <summary>Day tiers of tomorrow, for the next-shop average.</summary>
        public IReadOnlyList<double>? TomorrowTiers { get; init; }

        /// <summary>Player attributes by data name (Level, HealthMax, Income, Gold ...), for amounts that scale with them.</summary>
        public IReadOnlyDictionary<string, int>? PlayerAttributes { get; init; }

        /// <summary>Tiers of the owned skills (0 Bronze .. 3 Diamond, 4 Legendary), for skill upgrade offers.</summary>
        public IReadOnlyList<int>? SkillTiers { get; init; }

        /// <summary>Board items (template, tier) for the power estimate; null: no power numbers.</summary>
        public IReadOnlyList<(Guid Template, int Tier)>? BoardItems { get; init; }

        /// <summary>Board items with their current numbers (records, game); used before BoardItems when given.</summary>
        public IReadOnlyList<PowerCard>? BoardCards { get; init; }

        /// <summary>Card effect table (card-effects.json); null: card-number estimate only.</summary>
        public CardEffectTable? Effects { get; init; }

        /// <summary>Owned skills (template, tier) for the power estimate of skill upgrades.</summary>
        public IReadOnlyList<(Guid Template, int Tier)>? SkillCards { get; init; }
    }

    private static string TierName(int tier) =>
        tier switch
        {
            0 => "Bronze",
            1 => "Silver",
            2 => "Gold",
            3 => "Diamond",
            _ => "Legendary",
        };

    private static double Threshold(ShopRules? table, string name, double fallback) =>
        table != null && table.Thresholds.TryGetValue(name, out var v) ? v : fallback;

    /// <summary>encounter_share_pick of the given table, or of the embedded one when none is given.</summary>
    public static bool SharePickOn(ShopRules? rules) =>
        Threshold(rules ?? ShopRules.Current, "encounter_share_pick", 0) >= 1;

    /// <summary>
    /// encounter_share_pick 1: only screens with no max-health or skill-upgrade candidate (the share knows nothing of
    /// their value); 2: every screen; 0: off.
    /// </summary>
    public static bool SharePickOn(ShopRules? rules, EncounterChoice choice)
    {
        var level = Threshold(rules ?? ShopRules.Current, "encounter_share_pick", 0);
        if (level >= 2)
            return true;
        if (level < 1)
            return false;
        return !choice.Options.Any(o =>
            o.MaxHealth != null
            || o.Picks.Any(p => p.MaxHealth != 0)
            || o.Upgrades?.CardType == "Skill"
        );
    }

    public static EncounterChoice Advise(MerchantPool pool, Input input, ShopRules? rules = null)
    {
        // The game and the replay pass no table: read the embedded one, as AdviseCore does.
        rules ??= ShopRules.Current;
        var choice = AdviseCore(pool, input, rules);
        choice = FreeOverShopsRule(pool, input, choice) ?? choice;
        choice = WithPower(pool, input, choice);
        // Ten-win share chooser: always worked out for the advice log; it decides only with encounter_share_pick 1.
        // Power text only when at least two candidates show a number (the table does not decide; a repeated
        // "not worked out" on every candidate says nothing). The advice log keeps power_*.
        // power_text 0 (default): no power text at all (its order matched 54% in the test, no better than a coin).
        if (
            Threshold(rules, "power_text", 0) < 1
            || choice.Options.Count(o => PowerText(o.Power) is { } t && t.Contains('+')) < 2
        )
            choice = choice with
            {
                Options = choice.Options.Select(o => o with { HidePower = true }).ToArray(),
            };
        var share = EncounterShare.Score(pool, input, choice);
        choice = choice with { Share = share };
        if (SharePickOn(rules, choice) && share.Pick is { } pick)
            choice = choice with
            {
                Pick = pick,
                Rule = "S44",
                Kind = EncounterChoiceKind.PickItem,
                Runner = null,
            };
        return choice;
    }

    /// <summary>
    /// S42, only where nothing else was suggested: no shop has a card the gold can buy that fits (chance
    /// 0 with rerolls) or none at all, no shop can show an owned card the gold can buy (an upgrade), no
    /// shop sells skills, and a free pick gives at least the shops' experience and a card that sells
    /// for gold. Then the free pick cannot be worse than any shop. With only shops and free picks it is
    /// suggested; with another candidate (event, skill, monster) only the fact is written.
    /// </summary>
    // Power numbers on every candidate (display only; the rules above do not read them).
    private static EncounterChoice WithPower(MerchantPool pool, Input input, EncounterChoice choice)
    {
        if (
            (input.BoardCards == null && input.BoardItems == null)
            || input.PlayerAttributes is not { } attrs
            || !attrs.TryGetValue("HealthMax", out var hp)
        )
            return choice;
        var power = new PowerInput(
            input.Hero,
            input.Day,
            attrs.GetValueOrDefault("Level"),
            hp,
            input.BoardCards ?? EncounterPower.Board(pool, input.BoardItems!),
            (input.SkillCards ?? Array.Empty<(Guid, int)>())
                .Select(s => new PowerSkill(s.Item1, s.Item2))
                .ToArray()
        );
        // Card-number estimate (no table): a board item whose numbers show nothing readable leaves the base unknown,
        // so that screen is "not worked out" (counting it as 0 inflated the percent). The table path needs no base.
        var fx = input.Effects;
        var unreadBoard = EncounterPower.UnreadBoard(power);
        if (fx == null && unreadBoard > 0)
            return choice with
            {
                Options = choice
                    .Options.Select(o =>
                        o with
                        {
                            Power = new PowerValue(
                                null,
                                false,
                                unreadBoard,
                                power.Board.Count,
                                "board"
                            )
                            {
                                UnreadBoard = unreadBoard,
                            },
                        }
                    )
                    .ToArray(),
            };
        PowerValue? Of(EncounterOption o) =>
            o.Kind switch
            {
                EncounterOptionKind.Shop
                    when o.Groups != null && input.DayTiers is { } tiers && input.Gold is { } g =>
                    EncounterPower.Shop(pool, power, o.Groups, tiers, g, o.Limit ?? 3, fx),
                EncounterOptionKind.FreeItems when o.GiftCards != null => EncounterPower.Free(
                    pool,
                    power,
                    o.GiftCards,
                    o.Limit ?? 1,
                    fx
                ),
                EncounterOptionKind.Other or EncounterOptionKind.Economy => EncounterPower.Event(
                    pool,
                    power,
                    o,
                    fx
                ),
                EncounterOptionKind.Monster => EncounterPower.Monster(pool, power, o.Template, fx),
                _ => new PowerValue(null, false, 0, 0, o.Kind.ToString().ToLowerInvariant()),
            };
        return choice with
        {
            Options = choice
                .Options.Select(o =>
                    o with
                    {
                        Power = Of(o) is { } v
                            ? v with
                            {
                                UnreadBoard = fx == null ? unreadBoard : 0,
                                Unit = fx == null ? "board" : "table",
                            }
                            : null,
                    }
                )
                .ToArray(),
        };
    }

    private static EncounterChoice? FreeOverShopsRule(
        MerchantPool pool,
        Input input,
        EncounterChoice choice
    )
    {
        if (
            choice.Pick != null
            || choice.Kind is EncounterChoiceKind.PickEconomy or EncounterChoiceKind.MonsterOnly
            || input.Gold is not { } gold
        )
            return null;
        var state = new MerchantState(
            NextShopOdds.HeroNames(input.Hero),
            input.Day,
            input.Skills,
            input.Owned
        );
        var shops = choice
            .Options.Select((o, i) => (o, i))
            .Where(x => x.o.Kind == EncounterOptionKind.Shop)
            .ToArray();
        var frees = choice
            .Options.Select((o, i) => (o, i))
            .Where(x => x.o.Kind == EncounterOptionKind.FreeItems)
            .ToArray();
        if (shops.Length == 0 || frees.Length == 0)
            return null;
        var tiers = Enumerable
            .Range(0, 4)
            .Where(t =>
                input.DayTiers == null || (t < input.DayTiers.Count && input.DayTiers[t] > 0)
            )
            .ToArray();
        var shopCards = shops
            .Select(x =>
                pool.Resolve(x.o.Template, state)
                    .Groups.SelectMany(g => g.Cards)
                    .Select(c => c.TemplateId)
                    .Distinct()
                    .ToArray()
            )
            .ToArray();
        bool Affordable(Guid card) => tiers.Any(t => pool.BuyPrice(card, t) is { } p && p <= gold);
        var nothing = shopCards.All(cards => !cards.Any(Affordable));
        var zero = shops.All(x => x.o.Chance == 0 && (x.o.RerollChance ?? 0) == 0);
        if (!nothing && !zero)
            return null;
        if (
            shopCards.Any(cards => cards.Any(c => input.Owned.Contains(c) && Affordable(c)))
            || shops.Any(x => pool.OffersSkills(x.o.Template))
        )
            return null;
        if (shops.Any(x => x.o.Experience == null))
            return null;
        var shopXp = shops.Max(x => x.o.Experience!.Value);
        int? MinSell(EncounterOption o)
        {
            var gift = pool.Gift(o.Template, state);
            var cards = (
                gift.Kind == MerchantPoolKind.Shop
                    ? gift.Cards
                    : pool.Resolve(o.Template, state).Groups.SelectMany(g => g.Cards)
            )
                .Select(c => c.TemplateId)
                .Distinct()
                .ToArray();
            var sells = cards
                .Select(c =>
                    Enumerable
                        .Range(0, 4)
                        .Select(t => pool.SellPrice(c, t))
                        .Where(v => v != null)
                        .Select(v => v!.Value)
                        .DefaultIfEmpty(0)
                        .Min()
                )
                .ToArray();
            return sells.Length == 0 ? null : sells.Min();
        }
        var best = frees
            .Select(x => (x.o, x.i, Sell: MinSell(x.o)))
            .Where(x => x.o.Experience is { } xp && xp >= shopXp && x.Sell > 0)
            .OrderByDescending(x => x.o.Chance ?? 0)
            .ThenByDescending(x => x.Sell)
            .ThenBy(x => x.i)
            .FirstOrDefault();
        if (best.o == null)
            return null;
        var onlyItems = choice.Options.All(o =>
            o.Kind is EncounterOptionKind.Shop or EncounterOptionKind.FreeItems
        );
        return onlyItems
            ? choice with
            {
                Kind = EncounterChoiceKind.PickItem,
                Rule = "S42",
                Pick = best.i,
                Runner = null,
                NothingAffordable = nothing,
            }
            : choice with
            {
                Rule = "S42",
                FreeOverShops = best.i,
                NothingAffordable = nothing,
            };
    }

    private static EncounterChoice AdviseCore(MerchantPool pool, Input input, ShopRules? rules)
    {
        var table = rules ?? ShopRules.Current;
        var state = new MerchantState(
            NextShopOdds.HeroNames(input.Hero),
            input.Day,
            input.Skills,
            input.Owned
        );
        var resolved = input
            .Candidates.Select(c =>
                (
                    c,
                    Shop: pool.Resolve(c.Template, state),
                    Gift: pool.Gift(c.Template, state),
                    Facts: pool.Encounter(c.Template)
                )
            )
            .ToArray();
        var offered = resolved
            .SelectMany(r =>
                r.Shop.Kind == MerchantPoolKind.Shop ? r.Shop.Groups.SelectMany(g => g.Cards)
                : r.Gift.Kind == MerchantPoolKind.Shop ? r.Gift.Cards
                : Array.Empty<MerchantCard>()
            )
            .Select(card => card.TemplateId)
            .Distinct()
            .ToArray();
        var kinds = ShopActionAdvisor.OwnedKinds(input.Builds, input.Owned);
        var threshold = table?.BuyThreshold(kinds);
        // Wanted cards: the shop's buy rule with similar builds; with 0-1 kinds, the hero-wide share.
        string? basis;
        HashSet<Guid> wanted;
        var weak = new HashSet<Guid>();
        var below = Array.Empty<(Guid, int)>();
        if (threshold == null && kinds <= 1)
        {
            basis = "Hero";
            var minimum = Threshold(table, "hero_wide_minimum", 5);
            wanted =
                input.Builds.Count == 0
                    ? new HashSet<Guid>()
                    : TenWinFitAdvisor
                        .Rank(
                            input.Builds,
                            Array.Empty<Guid>(),
                            offered.Where(id => !input.Owned.Contains(id))
                        )
                        .Fits.Where(f => f.Percent >= minimum)
                        .Select(f => f.TemplateId)
                        .ToHashSet();
            // hero_wide_shown 0: the whole-hero chances under-predict on the recorded shops (bins out of
            // their 95% range), so no number is shown on that basis until it is fixed.
            if (input.Builds.Count == 0)
                basis = null;
            // hero_wide_order 1: on the distinct showings the actual share rises with the predicted one
            // (13%, 35%, 52%, 89% over four bins), so the order is used and the numbers stay hidden.
            else if (Threshold(table, "hero_wide_shown", 0) <= 0)
                basis = Threshold(table, "hero_wide_order", 0) > 0 ? "HeroOrder" : null;
        }
        else
        {
            var fits = ShopActionAdvisor.Fits(
                input.Builds,
                input.Owned,
                offered.Where(id => !input.Owned.Contains(id)).ToArray(),
                table
            );
            basis = threshold != null && fits.Basis == TenWinFitBasis.Nearest ? "Nearest" : null;
            wanted =
                basis == null
                    ? new HashSet<Guid>()
                    : ShopActionAdvisor.Wanted(input.Builds, input.Owned, offered, table);
            if (basis != null)
            {
                var heroShare = TenWinFitAdvisor
                    .Rank(input.Builds, Array.Empty<Guid>(), fits.Fits.Select(f => f.TemplateId))
                    .Fits.ToDictionary(f => f.TemplateId, f => f.Percent);
                var floor = Threshold(table, "weak_fit_minimum", 10);
                weak = fits
                    .Fits.Where(f =>
                        !wanted.Contains(f.TemplateId)
                        && f.Percent >= floor
                        && f.Percent >= heroShare.GetValueOrDefault(f.TemplateId)
                    )
                    .Select(f => f.TemplateId)
                    .ToHashSet();
                below = fits
                    .Fits.Where(f => !wanted.Contains(f.TemplateId))
                    .OrderByDescending(f => f.Percent)
                    .Take(3)
                    .Select(f => (f.TemplateId, f.Percent))
                    .ToArray();
            }
        }
        var gold = input.Gold;
        var options = new List<EncounterOption>();
        foreach (var (candidate, shop, gift, facts) in resolved)
        {
            var isFree = facts?.Free == true;
            if (shop.Kind == MerchantPoolKind.Shop && !isFree)
            {
                var cards = shop
                    .Groups.SelectMany(g => g.Cards)
                    .Select(c => c.TemplateId)
                    .Distinct()
                    .ToArray();
                var slots = Math.Max(1, facts?.Limit ?? 3);
                double? chance = null,
                    rerollChance = null;
                var used = 0;
                if (basis != null && input.DayTiers is { } tiers && gold is { } wallet)
                {
                    chance = MerchantOdds.AtLeastOne(
                        shop.Groups,
                        tiers,
                        (id, tier) =>
                            wanted.Contains(id)
                            && pool.BuyPrice(id, tier) is { } price
                            && price <= wallet,
                        slots
                    );
                    // Rerolls the gold allows while still leaving the cheapest wanted card's price.
                    var cheapest = cards
                        .Where(wanted.Contains)
                        .SelectMany(id =>
                            Enumerable
                                .Range(0, 4)
                                .Where(t => tiers[t] > 0)
                                .Select(t => pool.BuyPrice(id, t))
                        )
                        .Where(p => p != null)
                        .Select(p => p!.Value)
                        .DefaultIfEmpty(int.MaxValue)
                        .Min();
                    var spent = 0;
                    for (var k = 1; facts != null && k <= facts.Rerolls; k++)
                    {
                        var cost = facts.RerollCost + facts.RerollIncrease * (k - 1);
                        if (cheapest == int.MaxValue || wallet - spent - cost < cheapest)
                            break;
                        spent += cost;
                        used = k;
                    }
                    if (used > 0)
                        rerollChance = MerchantOdds.AtLeastOne(
                            shop.Groups,
                            tiers,
                            (id, tier) =>
                                wanted.Contains(id)
                                && pool.BuyPrice(id, tier) is { } price
                                && price <= wallet - spent,
                            slots * (1 + used)
                        );
                }
                double? weakChance = null;
                if (
                    chance == 0
                    && wanted.Count == 0
                    && weak.Count > 0
                    && input.DayTiers is { } wt
                    && gold is { } wg
                )
                    weakChance = MerchantOdds.AtLeastOne(
                        shop.Groups,
                        wt,
                        (id, tier) =>
                            weak.Contains(id)
                            && pool.BuyPrice(id, tier) is { } price
                            && price <= wg,
                        slots
                    );
                options.Add(
                    new EncounterOption(
                        candidate.Template,
                        candidate.Instance,
                        EncounterOptionKind.Shop,
                        chance,
                        cards.Length,
                        cards.Count(wanted.Contains),
                        slots,
                        facts?.Experience,
                        null,
                        chance == null
                            ? (basis == null ? "no_basis" : "tiers_or_gold_unknown")
                            : null
                    )
                    {
                        RerollChance = rerollChance,
                        RerollsUsed = used,
                        WeakChance = weakChance,
                        Groups = shop.Groups,
                        // Same tier as owned, by the day's tier table (checked on distinct showings: 0-30% bins inside 95%).
                        MergeChance =
                            input.OwnedCardTiers is { } ownedTiers
                            && input.DayTiers is { } dayTiers
                            && gold is { } purse
                                ? MerchantOdds.AtLeastOne(
                                    shop.Groups,
                                    dayTiers,
                                    (id, tier) =>
                                        tier < 3
                                        && ownedTiers.TryGetValue(id, out var have)
                                        && have.Contains(tier)
                                        && pool.BuyPrice(id, tier) is { } p
                                        && p <= purse,
                                    slots
                                )
                                : null,
                    }
                );
            }
            else if (gift.Kind == MerchantPoolKind.Shop || shop.Kind == MerchantPoolKind.Shop)
            {
                var cards = (
                    gift.Kind == MerchantPoolKind.Shop
                        ? gift.Cards
                        : shop.Groups.SelectMany(g => g.Cards)
                )
                    .Select(c => c.TemplateId)
                    .Distinct()
                    .ToArray();
                var hits = cards.Count(wanted.Contains);
                var limit = Math.Max(1, facts?.Limit ?? 1);
                if (isFree)
                {
                    double? chance =
                        basis == null
                            ? null
                            : 1
                                - Math.Pow(
                                    1 - (cards.Length == 0 ? 0 : (double)hits / cards.Length),
                                    limit
                                );
                    var giftCards =
                        gift.Kind == MerchantPoolKind.Shop
                            ? gift.Cards
                            : shop.Groups.SelectMany(g => g.Cards).ToArray();
                    double Share(Func<MerchantCard, double> f) =>
                        giftCards.Count == 0 ? 0 : giftCards.Sum(f) / giftCards.Count;
                    var weakHits = cards.Count(weak.Contains);
                    // Gifts come at the tiers the data fixes (Treasure Chest: Gold, Silver or Diamond); a card counts by
                    // the share of its tiers that match an owned copy below Diamond. Groups are weighted equally (unchecked).
                    var mergeSlot = input.OwnedCardTiers is { } giftOwned
                        ? Share(c =>
                            c.Tiers.Count == 0
                                ? 0
                                : (double)
                                    c.Tiers.Count(t =>
                                        t < 3
                                        && giftOwned.TryGetValue(c.TemplateId, out var have)
                                        && have.Contains(t)
                                    ) / c.Tiers.Count
                        )
                        : (double?)null;
                    options.Add(
                        new EncounterOption(
                            candidate.Template,
                            candidate.Instance,
                            EncounterOptionKind.FreeItems,
                            chance,
                            cards.Length,
                            hits,
                            limit,
                            facts?.Experience,
                            null,
                            basis == null ? "no_basis" : null
                        )
                        {
                            WeakChance =
                                chance == 0 && wanted.Count == 0 && weakHits > 0
                                    ? 1 - Math.Pow(1 - (double)weakHits / cards.Length, limit)
                                    : null,
                            MergeChance = mergeSlot is { } ms ? 1 - Math.Pow(1 - ms, limit) : null,
                            GiftCards = giftCards,
                            // The data names the one card given (Moon Lily, Cinders): fitting or not, chance 1 or 0.
                            FixedCard = cards.Length == 1 ? cards[0] : null,
                        }
                    );
                }
                else
                    options.Add(
                        new EncounterOption(
                            candidate.Template,
                            candidate.Instance,
                            EncounterOptionKind.PaidItems,
                            null,
                            cards.Length,
                            hits,
                            limit,
                            facts?.Experience,
                            null,
                            "price_unknown"
                        )
                    );
            }
            else if (gift.Skills.Count > 0)
                options.Add(
                    new EncounterOption(
                        candidate.Template,
                        candidate.Instance,
                        EncounterOptionKind.Skills,
                        null,
                        gift.Skills.Count,
                        0,
                        facts?.Limit,
                        facts?.Experience,
                        null,
                        "no_basis"
                    )
                );
            else if (facts?.Type is "CombatEncounter" or "PvpEncounter")
                options.Add(
                    new EncounterOption(
                        candidate.Template,
                        candidate.Instance,
                        EncounterOptionKind.Monster,
                        null,
                        0,
                        0,
                        null,
                        facts.CombatExperience ?? facts.Experience,
                        facts.CombatGold,
                        "no_basis"
                    )
                );
            else
            {
                // Rules keep every pick as before; the shown facts use only picks whose prerequisites hold now
                // (an unreadable prerequisite drops the pick from the facts, never from the economy rule).
                var allPicks = pool.Choices(candidate.Template);
                var picks = pool.Choices(candidate.Template, input.SkillTiers, input.Day);
                var loss = allPicks.Any(p => p.IncomeLoss > 0);
                // Each pick is one choice: the best gold and the best income come from the picks that take no income.
                var safe = allPicks.Where(p => p.IncomeLoss == 0).ToArray();
                var bestGold = safe.Select(p => p.Gold).DefaultIfEmpty(0).Max();
                var bestIncome = safe.Select(p => p.Income).DefaultIfEmpty(0).Max();
                var attrs = input.PlayerAttributes;
                int Scaled(EncounterEffect p, string target) =>
                    p.Scaled.Where(x => x.Target == target).Sum(x => x.Resolve(attrs) ?? 0);
                var unknownAmounts = picks
                    .SelectMany(p =>
                        p.Scaled.Where(x => x.Resolve(attrs) == null).Select(x => x.Target)
                    )
                    .Distinct()
                    .ToArray();
                // Scaled gold and income are shown as facts only; the economy rules keep using the fixed amounts.
                var scaledGold = safe.Select(p => Scaled(p, "Gold")).DefaultIfEmpty(0).Max();
                var scaledIncome = safe.Select(p => Scaled(p, "Income")).DefaultIfEmpty(0).Max();
                var health = picks
                    .Select(p => p.MaxHealth + Scaled(p, "HealthMax"))
                    .DefaultIfEmpty(0)
                    .Max();
                var regen = picks
                    .Select(p => p.HealthRegen + Scaled(p, "HealthRegen"))
                    .DefaultIfEmpty(0)
                    .Max();
                var eventXp = picks
                    .Select(p => p.Experience + Scaled(p, "Experience"))
                    .DefaultIfEmpty(0)
                    .Max();
                var upgrade = allPicks.Any(p => p.Upgrade);
                var offer = pool.Upgrades(candidate.Template);
                int? eligible =
                    offer == null ? null
                    : offer.CardType == "Skill"
                        ? input.SkillTiers?.Count(t =>
                            offer.FromTiers.Count == 0 || offer.FromTiers.Contains(TierName(t))
                        )
                    : input.OwnedTiers?.Count(t =>
                        offer.FromTiers.Count == 0 || offer.FromTiers.Contains(TierName(t))
                    );
                var economy = bestGold > 0 || bestIncome > 0;
                options.Add(
                    new EncounterOption(
                        candidate.Template,
                        candidate.Instance,
                        economy ? EncounterOptionKind.Economy : EncounterOptionKind.Other,
                        null,
                        0,
                        0,
                        null,
                        facts?.Experience,
                        bestGold > 0 ? bestGold : null,
                        economy
                            ? null
                            : shop.Reason
                                ?? gift.Reason
                                ?? (facts == null ? "not_in_data" : "no_basis")
                    )
                    {
                        Income = bestIncome > 0 ? bestIncome : null,
                        MaxHealth = health > 0 ? health : null,
                        Upgrade = upgrade,
                        UpgradeCards =
                            upgrade
                            && allPicks.Where(p => p.Upgrade).All(p => p.UpgradeAny)
                            && input.OwnedTiers is { } owned
                                ? owned.Count(t => t < 3)
                                : null,
                        Enchant = allPicks.Any(p => p.Enchant),
                        IncomeLoss = loss,
                        MaxHealthShare =
                            health > 0
                            && attrs != null
                            && attrs.TryGetValue("HealthMax", out var hpMax)
                            && hpMax > 0
                                ? (double)health / hpMax
                                : null,
                        EventExperience = eventXp > 0 ? eventXp : null,
                        HealthRegen = regen > 0 ? regen : null,
                        GivenItemKinds = pool.GivenItems(candidate.Template).Count,
                        Transform = picks.Any(p => p.Transform),
                        // Items the event hands out (Rest's list, Gumball Machine's spawns) at their starting tier.
                        EventItems = pool.GivenItems(candidate.Template)
                            .Concat(picks.SelectMany(p => p.SpawnedCards).Where(pool.IsItem))
                            .Distinct()
                            .Select(id => new MerchantCard(id, new[] { pool.StartTierOf(id) }))
                            .ToArray(),
                        SpawnedItemKinds = picks
                            .SelectMany(p => p.SpawnedCards)
                            .Where(pool.IsItem)
                            .Distinct()
                            .Count(),
                        Picks = picks
                            .Select(p => new PickFact(
                                p.MaxHealth + Scaled(p, "HealthMax"),
                                p.HealthRegen + Scaled(p, "HealthRegen"),
                                p.Experience + Scaled(p, "Experience"),
                                p.Today
                            ))
                            .ToArray(),
                        UnknownAmounts = unknownAmounts,
                        Upgrades = offer,
                        UpgradeEligible = eligible,
                        ScaledGold = scaledGold > 0 ? scaledGold : null,
                        ScaledIncome = scaledIncome > 0 ? scaledIncome : null,
                    }
                );
            }
        }

        // The next-shop average with the same wanted cards (3 offers, gold + income), as NextShopOdds.
        double? next = null;
        if (
            basis != null
            && input.Rows is { } rows
            && gold is { } money
            && NextShopOdds.PickSet(rows, input.Day, input.Current) is { } set
        )
        {
            var have = money + (input.Income ?? 0);
            next = NextShopOdds
                .Compute(
                    pool,
                    rows,
                    set,
                    state,
                    day =>
                        day == input.Day ? input.DayTiers
                        : day == input.Day + 1 ? input.TomorrowTiers
                        : null,
                    (card, tier) =>
                        wanted.Contains(card)
                        && pool.BuyPrice(card, tier) is { } price
                        && price <= have
                )
                ?.Average;
        }

        var items = options
            .Select((o, i) => (o, i))
            .Where(x =>
                x.o.Kind is EncounterOptionKind.Shop or EncounterOptionKind.FreeItems
                && x.o.Chance != null
            )
            .OrderByDescending(x => x.o.Chance)
            .ToArray();
        var close = Threshold(table, "encounter_close", 0.05);
        if (basis == "HeroOrder")
        {
            var (orderPick, orderLow) = Order(options, table);
            return orderPick is { } op
                ? new EncounterChoice(
                    options,
                    EncounterChoiceKind.PickItem,
                    "S38",
                    op,
                    kinds,
                    threshold,
                    basis,
                    null
                )
                {
                    HideNumbers = true,
                }
                : new EncounterChoice(
                    options,
                    EncounterChoiceKind.NoBasis,
                    "S39",
                    null,
                    kinds,
                    threshold,
                    basis,
                    null
                )
                {
                    HideNumbers = true,
                    OrderLow = orderLow,
                };
        }
        // A best item below this (with rerolls when there are, else the first screen) is not suggested.
        var itemMinimum = Threshold(table, "encounter_item_minimum", 0.20);
        var best = items.FirstOrDefault();
        var runner = items.Length > 1 ? items[1] : default;
        var economyBest = options
            .Select((o, i) => (o, i))
            .Where(x => x.o.Kind == EncounterOptionKind.Economy && !x.o.IncomeLoss)
            .OrderByDescending(x => (x.o.Gold ?? 0) + 3 * (x.o.Income ?? 0))
            .ThenBy(x => x.i)
            .ToArray();
        // With a place that gives gold, rerolls (which spend gold) are left out: the first screen is compared.
        var firstScreen = economyBest.Length > 0;
        var low =
            items.Length > 0
            && (firstScreen ? best.o.Chance : best.o.RerollChance ?? best.o.Chance) < itemMinimum;
        var known = new EncounterChoiceFacts(
            Monsters: options.Count > 0 && options.All(o => o.Kind == EncounterOptionKind.Monster),
            Better: items.Length > 0
                && !low
                && best.o.Chance > 0
                && next is { } n1
                && best.o.Chance >= n1,
            Close: items.Length > 1 && best.o.Chance - runner.o.Chance < close,
            Worse: items.Length > 0
                && (low || best.o.Chance <= 0 || next is { } n2 && best.o.Chance < n2),
            Economy: economyBest.Length > 0
        );
        var rule = table?.PickEncounter(known);
        if (rule == null)
            return new EncounterChoice(
                options,
                EncounterChoiceKind.Unknown,
                "table-error",
                null,
                kinds,
                threshold,
                basis,
                next
            )
            {
                ItemMinimum = itemMinimum,
                FloorFirstScreen = firstScreen,
                WantedCount = wanted.Count,
                BelowThreshold = below,
            };
        int? pick = rule.Kind switch
        {
            EncounterChoiceKind.PickItem => best.i,
            EncounterChoiceKind.PickEconomy => economyBest[0].i,
            _ => null,
        };
        return new EncounterChoice(
            options,
            rule.Kind,
            rule.Id,
            pick,
            kinds,
            threshold,
            basis,
            next,
            rule.Kind == EncounterChoiceKind.Close ? runner.i : null
        )
        {
            ItemMinimum = itemMinimum,
            FloorFirstScreen = firstScreen,
            WantedCount = wanted.Count,
            BelowThreshold = below,
        };
    }

    private static string T(string en, string ko) =>
        L.Resolve(new LocalizedTextSet(en, en, null, en, en, ko, en));

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string F(string format, params object[] args) =>
        string.Format(CultureInfo.InvariantCulture, format, args);

    private static string Percent(double chance) => N((int)Math.Round(chance * 100)) + "%";

    private static string Trim(string text, int max = 40) =>
        text.Length <= max ? text : text.Substring(0, max - 1) + "…";

    // The value written is the one compared with the floor (first screen when a gold-giving place is there).
    private static string LowText(EncounterOption best, double value, Func<Guid, string> nameOf) =>
        F(
            T(
                "every fitting-card chance is low (best: {0} {1})",
                "맞는 카드가 나올 확률이 모두 낮음(가장 높은 곳 {0} {1})"
            ),
            nameOf(best.Template),
            Percent(value)
        );

    /// <summary>
    /// Whole-hero order mode (S38/S39). Shops against shops by order (gap at least encounter_close). Free
    /// picks were not in the calibration: a free one only when 0.25 above the best shop, a shop when 0.05
    /// above the best free. Floor: a pick below encounter_item_minimum is not made (the 0-20% bin came out
    /// at 13% on the distinct showings); Low says every item chance was below it.
    /// </summary>
    public static (int? Pick, bool Low) Order(
        IReadOnlyList<EncounterOption> options,
        ShopRules? table
    )
    {
        var items = options
            .Select((o, i) => (o, i))
            .Where(x =>
                x.o.Kind is EncounterOptionKind.Shop or EncounterOptionKind.FreeItems
                && x.o.Chance != null
            )
            .OrderByDescending(x => x.o.Chance)
            .ToArray();
        var close = Threshold(table, "encounter_close", 0.05);
        var floor = Threshold(table, "encounter_item_minimum", 0.20);
        var shops = items
            .Where(x => x.o.Kind == EncounterOptionKind.Shop && x.o.Chance > 0)
            .ToArray();
        var frees = items
            .Where(x => x.o.Kind == EncounterOptionKind.FreeItems && x.o.Chance > 0)
            .ToArray();
        int? pick = null;
        if (
            frees.Length > 0
            && (
                shops.Length == 0
                || frees[0].o.Chance
                    >= shops[0].o.Chance + Threshold(table, "hero_order_free_margin", 0.25)
            )
        )
            pick = frees[0].i;
        else if (
            shops.Length > 0
            && (shops.Length == 1 || shops[0].o.Chance - shops[1].o.Chance >= close)
            && (
                frees.Length == 0
                || shops[0].o.Chance
                    >= frees[0].o.Chance + Threshold(table, "hero_order_shop_margin", 0.05)
            )
        )
            pick = shops[0].i;
        var low = items.Length > 0 && items.All(x => (x.o.Chance ?? 0) < floor);
        if (pick is { } p && options[p].Chance < floor)
            pick = null;
        return (pick, low);
    }

    private static IReadOnlyList<string> FreeOverShopsLines(
        EncounterChoice choice,
        Func<Guid, string> nameOf
    )
    {
        var at = choice.Pick ?? choice.FreeOverShops ?? 0;
        var free = choice.Options[at];
        var noCard = choice.NothingAffordable
            ? T("no card the gold can buy", "지금 골드로 살 수 있는 카드가 없음")
            : T("no fitting card the gold can buy", "지금 골드로 살 맞는 카드가 없음");
        var sells =
            free.Chance == 0
                ? T("not a fitting card, sells for gold", "맞는 카드는 아님, 팔면 골드")
                : T("a free item sells for gold", "무료 아이템은 팔아도 골드");
        string first;
        if (choice.Pick != null)
            first =
                F(T("Suggest {0}", "{0} 추천"), nameOf(free.Template))
                + " · "
                + noCard
                + ", "
                + sells;
        else
        {
            var unknown = choice
                .Options.Where(o =>
                    o.Kind is not (EncounterOptionKind.Shop or EncounterOptionKind.FreeItems)
                )
                .Select(o => nameOf(o.Template))
                .ToArray();
            first =
                F(T("Rather than the shops: {0}", "상점보다는 {0}"), nameOf(free.Template))
                + " · "
                + noCard
                + ", "
                + sells
                + " · "
                + F(T("{0}: not comparable", "{0}: 비교 불가"), string.Join(", ", unknown));
        }
        var parts = choice
            .Options.Select((o, i) => (o, i))
            .Where(x => x.i != at)
            .Select(x => nameOf(x.o.Template) + ": " + Short(x.o, nameOf, choice.HideNumbers))
            .ToArray();
        return parts.Length == 0 ? new[] { first } : new[] { first, string.Join(" · ", parts) };
    }

    /// <summary>
    /// Merge fact for a screen with no pick (S37, S39): the shop most likely to show an owned card at its
    /// tier the gold can buy, from 5%. Numbers only below 30% (the checked bins) and not in order mode;
    /// left out when the line would pass two 1080p lines.
    /// </summary>
    private static string MergeFact(
        EncounterChoice choice,
        string line,
        Func<Guid, string> nameOf,
        bool hide
    )
    {
        var best = choice
            .Options.Where(o => o.Kind == EncounterOptionKind.Shop && o.MergeChance >= 0.05)
            .OrderByDescending(o => o.MergeChance)
            .FirstOrDefault();
        if (best == null)
            return string.Empty;
        var fact =
            " · "
            + (
                hide || best.MergeChance >= 0.30
                    ? F(
                        T("a card to upgrade may show at {0}", "등급 올릴 카드가 나올 수 있음 {0}"),
                        nameOf(best.Template)
                    )
                    : F(
                        T(
                            "chance of a card to upgrade {0} {1}",
                            "등급 올릴 카드가 나올 확률 {0} {1}"
                        ),
                        nameOf(best.Template),
                        Percent(best.MergeChance!.Value)
                    )
            );
        return LineWrap.Wrap(line + fact, t => t.Length * 12f, 1920).Split('\n').Length <= 2
            ? fact
            : string.Empty;
    }

    private static IReadOnlyList<string> OrderLines(
        EncounterChoice choice,
        Func<Guid, string> nameOf
    )
    {
        var basis = " · " + T("whole-hero basis", "영웅 전체 기준");
        bool Item(EncounterOption o) =>
            o.Kind is EncounterOptionKind.Shop or EncounterOptionKind.FreeItems && o.Chance != null;
        var comparedCount = choice.Options.Count(Item);
        string first;
        if (choice.Pick is { } p && comparedCount <= 1)
        {
            // Nothing else was compared: "most likely" would be a comparison that was not made.
            var others = choice
                .Options.Where((o, i) => i != p)
                .Select(o => nameOf(o.Template))
                .ToArray();
            first =
                F(T("Suggest {0}", "{0} 추천"), nameOf(choice.Options[p].Template))
                + " · "
                + T("a fitting card may show", "맞는 카드가 나올 가능성 있음")
                + basis
                + (
                    others.Length > 0
                        ? " · " + T("not compared", "비교 못 함") + ": " + string.Join(", ", others)
                        : string.Empty
                );
            return new[] { first };
        }
        first =
            choice.Pick is { } q
                ? F(T("Suggest {0}", "{0} 추천"), nameOf(choice.Options[q].Template))
                    + " · "
                    + T("most likely to show a fitting card", "맞는 카드가 나올 가능성이 가장 큼")
                    + basis
            : choice.OrderLow
                ? T("Cannot judge", "판단 불가")
                    + " · "
                    + T("every fitting-card chance is low", "맞는 카드가 나올 가능성이 모두 낮음")
                    + basis
            : T("Cannot judge", "판단 불가")
                + " · "
                + T(
                    "the candidates are too close to order",
                    "후보끼리 차이가 작아 순서를 정할 수 없음"
                )
                + basis;
        if (choice.Pick == null)
            first += MergeFact(choice, first, nameOf, true);
        var parts = choice
            .Options.Select((o, i) => (o, i))
            .Where(x => x.i != choice.Pick)
            .Select(x => nameOf(x.o.Template) + ": " + Short(x.o, nameOf, true))
            .ToArray();
        return parts.Length == 0 ? new[] { first } : new[] { first, string.Join(" · ", parts) };
    }

    // A 0 from the buy threshold (no card passes it) is not shown as 0%: the weak-fit chance or "no new fitting card".
    private static string FitText(EncounterOption option, double chance)
    {
        if (chance > 0 || option.Wanted > 0)
            return chance > 0
                ? F(T("new fitting card {0}", "새 맞는 카드 {0}"), Percent(chance))
                : T("no fitting card the gold can buy", "살 수 있는 맞는 카드 없음");
        return option.WeakChance is { } w && w > 0
            ? F(T("loosely fitting card {0}", "조금 맞는 카드 {0}"), Percent(w))
            : T("no new fitting card", "새로 맞는 카드 없음");
    }

    // Upgrade of an owned card beside the new-card chance; 30% and over keeps its number hidden (merge rule).
    private static string? MergeText(EncounterOption option) =>
        option.MergeChance is not { } m || m < 0.05 ? null
        : m >= 0.30 ? T("upgrade likely", "등급 올리기 가능성 높음")
        : F(T("upgrade {0}", "등급 올리기 {0}"), Percent(m));

    /// <summary>What is known about one candidate, short (the badge above it and the second line).</summary>
    public static string Short(
        EncounterOption option,
        Func<Guid, string>? nameOf = null,
        bool hideNumbers = false
    )
    {
        if (hideNumbers && option.Kind is EncounterOptionKind.Shop)
            return T("shop", "상점") + (ShownPower(option) is { } ps ? ", " + ps : string.Empty);
        if (hideNumbers && option.Kind is EncounterOptionKind.FreeItems && option.FixedCard == null)
            return T("free", "무료") + (ShownPower(option) is { } pf ? ", " + pf : string.Empty);
        var facts = new List<string>();
        switch (option.Kind)
        {
            case EncounterOptionKind.Shop:
                facts.Add(option.Chance is { } c ? FitText(option, c) : T("shop", "상점"));
                if (option.RerollChance is { } r && option.Chance > 0)
                    facts.Add(F(T("with reroll {0}", "새로고침 포함 {0}"), Percent(r)));
                if (MergeText(option) is { } m)
                    facts.Add(m);
                break;
            case EncounterOptionKind.FreeItems:
                if (option.FixedCard is { } fixedCard && nameOf != null && option.Chance is { } fc)
                    facts.Add(
                        T("free", "무료")
                            + ", "
                            + nameOf(fixedCard)
                            + ": "
                            + (
                                fc > 0
                                    ? T("fitting card", "맞는 카드")
                                    : T("not a fitting card", "맞는 카드 아님")
                            )
                    );
                else
                    facts.Add(
                        T("free", "무료")
                            + (option.Chance is { } f ? ", " + FitText(option, f) : string.Empty)
                    );
                if (MergeText(option) is { } fm)
                    facts.Add(fm);
                break;
            case EncounterOptionKind.PaidItems:
                facts.Add(T("items · price unknown", "아이템 · 가격 모름"));
                break;
            case EncounterOptionKind.Skills:
                facts.Add(T("skill", "스킬"));
                break;
            case EncounterOptionKind.Monster:
                facts.Add(T("monster", "몬스터"));
                if (option.Gold is { } g)
                    facts.Add(F(T("{0} gold", "골드 {0}"), N(g)));
                if (option.Experience is { } x)
                    facts.Add(F(T("{0} xp", "경험치 {0}"), N(x)));
                break;
            default:
                if (option.Gold is { } eg)
                    facts.Add(F(T("gold +{0}", "골드 +{0}"), N(eg)));
                if (option.Income is { } ei)
                    facts.Add(F(T("income +{0}", "수입 +{0}"), N(ei)));
                // One pick is taken: values from different picks are joined as "A / B (one of)".
                var hpMax =
                    option.MaxHealth is { } h0 && option.MaxHealthShare is { } sh0 && h0 > 0
                        ? h0 / sh0
                        : (double?)null;
                string? PickText(PickFact p)
                {
                    var bits = new List<string>();
                    if (p.MaxHealth > 0)
                        bits.Add(
                            F(T("max health +{0}", "최대 체력 +{0}"), N(p.MaxHealth))
                                + (
                                    hpMax is { } hm
                                        ? $" (+{p.MaxHealth / hm * 100:0.0}%)"
                                        : string.Empty
                                )
                        );
                    if (p.HealthRegen > 0)
                        bits.Add(F(T("health regen +{0}", "체력 재생 +{0}"), N(p.HealthRegen)));
                    if (p.Experience > 0)
                        bits.Add(F(T("{0} xp", "경험치 {0}"), N(p.Experience)));
                    if (bits.Count == 0)
                        return null;
                    return (p.Today ? T("today only ", "오늘만 ") : string.Empty)
                        + string.Join(", ", bits);
                }
                var pickTexts = option
                    .Picks.Select(PickText)
                    .Where(x => x != null)
                    .Distinct()
                    .ToArray();
                if (
                    pickTexts.Length == 1
                    && option.Picks.Count(p => PickText(p) != null) == option.Picks.Count
                )
                    facts.Add(pickTexts[0]!);
                else if (pickTexts.Length >= 1)
                    facts.Add(
                        string.Join(" / ", pickTexts)
                            + (option.Picks.Count > 1 ? T(" (one of)", " 중 하나") : string.Empty)
                    );
                if (option.GivenItemKinds > 0)
                    facts.Add(
                        F(
                            T(
                                "free items from {0} kinds, value unknown",
                                "무료 아이템({0}종 중), 값 모름"
                            ),
                            N(option.GivenItemKinds)
                        )
                    );
                if (option.SpawnedItemKinds > 0)
                    facts.Add(
                        F(
                            T(
                                "items from {0} kinds, value unknown",
                                "아이템 받기({0}종 중), 값 모름"
                            ),
                            N(option.SpawnedItemKinds)
                        )
                    );
                foreach (var what in option.UnknownAmounts)
                    facts.Add(
                        what switch
                        {
                            "HealthMax" => T("max health: value unknown", "최대 체력: 값 모름"),
                            "Gold" => T("gold: value unknown", "골드: 값 모름"),
                            "Income" => T("income: value unknown", "수입: 값 모름"),
                            "HealthRegen" => T("health regen: value unknown", "체력 재생: 값 모름"),
                            _ => T("xp: value unknown", "경험치: 값 모름"),
                        }
                    );
                // Upgraded copies of my own cards; the price is not in the data read here.
                if (option.Upgrades is { } up)
                {
                    var shown = option.UpgradeEligible is { } el
                        ? Math.Min(el, up.MaxShown)
                        : up.MaxShown;
                    facts.Add(
                        up.CardType == "Skill"
                            ? option.UpgradeEligible == 0
                                ? T("no skill to upgrade", "올릴 스킬 없음")
                                : F(
                                    T(
                                        "upgrade one of {0} of my skills, cost unknown",
                                        "내 스킬 {0}개 중 하나 등급 올리기, 비용 값 모름"
                                    ),
                                    N(shown)
                                )
                            : F(
                                T(
                                    "upgrade one of {0} of my items, cost unknown",
                                    "내 아이템 {0}개 중 하나 등급 올리기, 비용 값 모름"
                                ),
                                N(shown)
                            )
                    );
                }
                if (option.Upgrade)
                    facts.Add(
                        T("upgrade", "등급 올리기")
                            + (
                                option.UpgradeCards is { } u
                                    ? F(T(" ({0} of my cards)", " (내 카드 {0}장 해당)"), N(u))
                                    : string.Empty
                            )
                    );
                if (option.Enchant)
                    facts.Add(T("enchant", "강화"));
                if (option.IncomeLoss)
                    facts.Add(T("lowers income", "수입 줄어듦"));
                // The data descriptions are English: only the kind, in the screen language, until the game's own text is read.
                if (option.Transform)
                    facts.Add(
                        T(
                            "turns one of my cards into a random card, value unknown",
                            "내 카드 하나를 무작위 카드로 바꾸기, 값 모름"
                        )
                    );
                if (facts.Count == 0)
                    facts.Add(
                        T("event (no effect found in the data)", "이벤트(자료에서 효과를 못 찾음)")
                    );
                break;
        }
        if (ShownPower(option) is { } pt)
            facts.Add(pt);
        return string.Join(", ", facts);
    }

    /// <summary>
    /// "if won, mean power +2.1 (1 random card of 7)", with "or more" when some cards are not worked out. Shown only
    /// with the card effect table (Unit "table"); without it the monster keeps its reward line only.
    /// </summary>
    private static string? MonsterText(PowerValue v)
    {
        if (v.Unit != "table")
            return null;
        if (v.Percent is not { } p)
            return T("power: not worked out", "전투력 계산 못 함"); // why: PowerValue.Why (advice log)
        var number = p.ToString("0.0", CultureInfo.InvariantCulture);
        return v.Unsolved > 0
            ? F(
                T(
                    "if won, mean power +{0} or more (1 random card of {1}, {2} not worked out)",
                    "이겼을 때 평균 전투력 +{0} 이상(카드 {1}장 중 1장 무작위, {2}장 계산 못 함)"
                ),
                number,
                N(v.Considered),
                N(v.Unsolved)
            )
            : F(
                T(
                    "if won, mean power +{0} (1 random card of {1})",
                    "이겼을 때 평균 전투력 +{0}(카드 {1}장 중 1장 무작위)"
                ),
                number,
                N(v.Considered)
            );
    }

    /// <summary>"power +4.7%", "today only power +10%", "power +2%+ (2 of 5 not worked out)", "power: not worked out".</summary>
    // "(today only max health +326 (+10.0%))" from the data facts, or nothing when the data gives none.
    private static string Facts(EncounterOption o, Func<Guid, string> nameOf)
    {
        var facts = Short(o, nameOf);
        var none = new[]
        {
            T("event (no effect found in the data)", "이벤트(자료에서 효과를 못 찾음)"),
            T("event", "이벤트"),
            string.Empty,
        };
        return none.Contains(facts) ? string.Empty : "(" + facts + ")";
    }

    private static string? ShownPower(EncounterOption option) =>
        option.HidePower ? null : PowerText(option.Power);

    public static string? PowerText(PowerValue? v)
    {
        if (v == null)
            return null;
        if (v.IfWon)
            return MonsterText(v);
        if (v.Percent is not { } p)
            return T("power: not worked out", "전투력 계산 못 함"); // why: PowerValue.Why (advice log)
        // No "%" on screen (it reads like a win rate); the unit is in the advice log (power_unit).
        var today = (v.Today ? T("today only ", "오늘만 ") : string.Empty);
        var number = p.ToString("0.0", CultureInfo.InvariantCulture);
        return v.Unsolved > 0
            ? today
                + F(
                    T(
                        "power +{0} or more ({1} of {2} not worked out)",
                        "전투력 +{0} 이상({2}개 중 {1}개 계산 못 함)"
                    ),
                    number,
                    N(v.Unsolved),
                    N(v.Considered)
                )
            : today + F(T("power +{0}", "전투력 +{0}"), number);
    }

    /// <summary>
    /// At most two lines: the suggestion (or why not) with its numbers, then every candidate's facts;
    /// after a suggestion the candidates it was not compared with are named as such.
    /// </summary>
    public static IReadOnlyList<string> Describe(
        EncounterChoice choice,
        Func<Guid, string> nameOf,
        Func<Guid, string?>? describe = null
    )
    {
        if (choice.Rule == "S42")
            return FreeOverShopsLines(choice, nameOf);
        if (choice.Rule == "S44" && choice.Pick is { } sp && choice.Share is { } sh)
        {
            var notCompared = choice
                .Options.Where((o, i) => sh.Values[i] == null)
                .Select(o => nameOf(o.Template))
                .ToArray();
            return new[]
            {
                F(T("Suggest {0}", "{0} 추천"), nameOf(choice.Options[sp].Template))
                    + " · "
                    + T(
                        "a card often used in similar ten-win decks is most likely to show",
                        "비슷한 10승 덱에서 자주 쓰는 카드가 나올 가능성이 가장 큼"
                    )
                    + (
                        notCompared.Length > 0
                            ? " · "
                                + T("not compared", "비교 못 함")
                                + ": "
                                + string.Join(", ", notCompared)
                            : string.Empty
                    ),
                // Every candidate's facts stay below (health +260 (+4.7%) and the like), so the player can compare.
                string.Join(
                    " · ",
                    choice.Options.Select(o => nameOf(o.Template) + ": " + Short(o, nameOf))
                ),
            };
        }
        if (choice.HideNumbers)
            return OrderLines(choice, nameOf);
        var hero =
            choice.Basis == "Hero" ? " · " + T("whole-hero basis", "영웅 전체 기준") : string.Empty;
        // The next-shops average is not shown (the same odds ran low: 50 shops, predicted 15%, seen 32%, 95% 20-46%).
        var nextText = string.Empty;
        string first;
        switch (choice.Kind)
        {
            case EncounterChoiceKind.PickItem when choice.Pick is { } i:
                first =
                    F(T("Suggest {0}", "{0} 추천"), nameOf(choice.Options[i].Template))
                    + " · "
                    + Short(choice.Options[i], nameOf)
                    + nextText
                    + hero;
                break;
            case EncounterChoiceKind.PickEconomy when choice.Pick is { } e:
                var top = choice
                    .Options.Where(o =>
                        o.Kind is EncounterOptionKind.Shop or EncounterOptionKind.FreeItems
                        && o.Chance != null
                    )
                    .OrderByDescending(o => o.Chance)
                    .FirstOrDefault();
                first =
                    F(T("Suggest {0}", "{0} 추천"), nameOf(choice.Options[e].Template))
                    + " · "
                    + Short(choice.Options[e])
                    + (
                        top == null ? string.Empty
                        : top.Chance <= 0
                            ? " · "
                                + T("no fitting card the gold can buy", "살 수 있는 맞는 카드 없음")
                        : choice.FloorValue(top) < choice.ItemMinimum
                            ? " · " + LowText(top, choice.FloorValue(top), nameOf)
                        : " · "
                            + F(
                                T(
                                    "best item chance {0} below the next shops",
                                    "아이템 최고 {0}가 다음 상점보다 낮음"
                                ),
                                Percent(top.Chance!.Value)
                            )
                            + nextText
                    )
                    + hero;
                break;
            case EncounterChoiceKind.Close when choice.Pick == null:
                var items = choice
                    .Options.Where(o =>
                        o.Kind is EncounterOptionKind.Shop or EncounterOptionKind.FreeItems
                        && o.Chance != null
                    )
                    .OrderByDescending(o => o.Chance)
                    .Take(2)
                    .ToArray();
                first =
                    T("Cannot judge", "판단 불가")
                    + " · "
                    + F(
                        T("{0} {1} and {2} {3} are close", "{0} {1}와 {2} {3}가 비슷함"),
                        nameOf(items[0].Template),
                        Percent(items[0].Chance!.Value),
                        nameOf(items[1].Template),
                        Percent(items[1].Chance!.Value)
                    )
                    + hero;
                break;
            case EncounterChoiceKind.MonsterOnly:
                first = T(
                    "Cannot judge · monsters only (rewards shown)",
                    "판단 불가 · 몬스터만 있음(보상만 표시)"
                );
                break;
            case EncounterChoiceKind.NoBasis:
                var bestItem = choice
                    .Options.Where(o =>
                        o.Kind is EncounterOptionKind.Shop or EncounterOptionKind.FreeItems
                        && o.Chance > 0
                    )
                    .OrderByDescending(choice.FloorValue)
                    .FirstOrDefault();
                first =
                    bestItem != null && choice.FloorValue(bestItem) < choice.ItemMinimum
                        ? T("Cannot judge", "판단 불가")
                            + " · "
                            + LowText(bestItem, choice.FloorValue(bestItem), nameOf)
                            + hero
                        : T(
                            "Cannot judge · no basis to compare these candidates",
                            "판단 불가 · 이 후보들을 비교할 근거 없음"
                        )
                            + nextText
                            + hero;
                first += MergeFact(choice, first, nameOf, false);
                break;
            default:
                first = T("Cannot judge (rule table unreadable)", "판단 불가 (규칙 표를 못 읽음)");
                break;
        }
        var parts = new List<string>();
        var compared = new List<string>();
        for (var i = 0; i < choice.Options.Count; i++)
        {
            var o = choice.Options[i];
            if (i == choice.Pick)
                continue;
            var numbered =
                o.Kind
                is EncounterOptionKind.Shop
                    or EncounterOptionKind.FreeItems
                    or EncounterOptionKind.Economy;
            if (choice.Pick != null && !numbered)
                compared.Add(nameOf(o.Template) + Facts(o, nameOf));
            else
                parts.Add(nameOf(o.Template) + ": " + Short(o, nameOf));
        }
        if (compared.Count > 0)
            parts.Add(T("not compared", "비교 못 함") + ": " + string.Join(", ", compared));
        var second = string.Join(" · ", parts);
        return second.Length == 0 ? new[] { first } : new[] { first, second };
    }
}
