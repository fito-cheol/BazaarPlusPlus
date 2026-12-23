#nullable enable

using System.Globalization;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>A shop card. Economy = gives items or gold at day start, or keeps gaining value.</summary>
public sealed record ShopOffer(Guid TemplateId, int? Price, int Size = 1, bool Economy = false)
{
    /// <summary>The card's tier name as shown (Bronze, Silver, ...); null: unread.</summary>
    public string? Tier { get; init; }

    /// <summary>Sell price as shown on the card (null: unreadable).</summary>
    public int? Sell { get; init; }

    /// <summary>Average chance that a next shop shows a wanted, affordable card (SaveGold only).</summary>
    public double? NextShops { get; init; }

    /// <summary>A fixed daily gain read from card data (null: formula only or not economy).</summary>
    public EconomyGain? Gain { get; init; }
}

/// <summary>
/// Items the owned cards hand out at the next day start. Slots counts each item at its size;
/// SizeUnknown items are counted as one slot each. Skills are not counted.
/// </summary>
public sealed record TomorrowItems(int Count, bool CountUnknown, int HourlyCards, int? Slots = null, int SizeUnknown = 0)
{
    public int SlotsNeeded => Slots ?? Count;
}

public enum ShopActionKind
{
    Buy,

    /// <summary>The best card fits, but gold is short.</summary>
    ShortGold,

    /// <summary>The best card fits, but board and stash have no room.</summary>
    NoRoom,

    /// <summary>Even the best card is below the threshold: no suggestion.</summary>
    Weak,

    /// <summary>No shop card appears in the similar ten-win builds.</summary>
    NoMatch,

    /// <summary>The closest builds share too few owned cards: no similar build to judge by.</summary>
    NotSimilar,

    /// <summary>No new card passes; a shop card merges with an owned card of the same tier (no slot used).</summary>
    Merge,

    /// <summary>A merge passes but gold is short.</summary>
    MergeShortGold,

    /// <summary>Too few owned card kinds (rule table bands) to find similar builds.</summary>
    FewCards,

    /// <summary>The top card is used more by the whole hero than by the closest builds.</summary>
    HeroFavored,

    /// <summary>Gold, prices or free slots could not be read.</summary>
    Unknown,

    /// <summary>No ten-win buy; an economy card with a fixed gain is affordable and has room.</summary>
    EconomyBuy,

    /// <summary>Nothing fits here and the next shops are clearly better: keep the gold.</summary>
    SaveGold,
}

/// <summary>A shop card that merges with an owned card of the same tier.</summary>
/// <summary>A shown card that merges with an owned one (same card, same tier, Bronze-Gold) at a price the gold covers.</summary>
public sealed record MergeOffer(Guid TemplateId, string Tier, string NextTier);

public sealed record MergeOption(ShopOffer Offer, string Tier, string NextTier, TenWinFit Fit, int HeroPercent, double? Threshold, bool Passes);

public sealed record ShopAction(
    ShopActionKind Kind,
    TenWinFit? Card,
    int HeroPercent,
    int? Price,
    int? GoldLeft,
    int? Short,
    int SampleCount,
    IReadOnlyList<Guid> Economy,
    int? Free,
    TomorrowItems? Tomorrow,
    int? GoldTarget
)
{
    /// <summary>The sample is the closest builds to the owned cards (false: whole hero).</summary>
    public bool Similar { get; init; }

    /// <summary>The suggested card is an economy card.</summary>
    public bool CardIsEconomy { get; init; }

    /// <summary>Slots to clear before tomorrow's items arrive (null: no warning).</summary>
    public int? ClearForTomorrow =>
        Tomorrow is { Count: > 0, CountUnknown: false } items
        && Free is { } free
        && items.SlotsNeeded - (free - Taken) is var need and > 0
            ? need
            : null;

    /// <summary>Size of the bought card (1 when not buying).</summary>
    public int BoughtSize { get; init; } = 1;

    /// <summary>The economy card's daily gain and sell price (EconomyBuy only).</summary>
    public EconomyGain? Gain { get; init; }

    public int? Sell { get; init; }

    /// <summary>Average chance that a next shop shows a wanted, affordable card (SaveGold only).</summary>
    public double? NextShops { get; init; }

    /// <summary>Slots the suggestion uses: the card, plus its daily items for an economy buy.</summary>
    /// <summary>Coming shops the save-gold chance covers (SaveGold only).</summary>
    public int SaveShopsCount { get; init; }

    /// <summary>Chance of a fitting card within <see cref="SaveShopsCount"/> shops (SaveGold only).</summary>
    /// <summary>
    /// S40/S41: "save gold" turned back into its cannot-judge line, because gold is not what stops a buy.
    /// The line then adds that gold need not be saved, and one chance as a fact.
    /// </summary>
    public bool GoldNotNeeded { get; init; }

    /// <summary>S40: this shop rerolled once, chance of a fitting card still affordable after the cost.</summary>
    public double? RerollChance { get; init; }

    public int? RerollCost { get; init; }

    public double? SaveChanceValue => NextShops is { } avg && SaveShopsCount > 0 ? ShopActionAdvisor.WithinShops(avg, SaveShopsCount) : null;

    /// <summary>The rule table row that chose this action (shop-rules.txt id), or "table-error".</summary>
    public string? Rule { get; init; }

    /// <summary>Buy threshold (share of the closest builds, %) for the owned card kinds; null: none.</summary>
    public double? Threshold { get; init; }

    /// <summary>Owned card kinds that appear in the hero's ten-win builds.</summary>
    public int OwnedKinds { get; init; }

    /// <summary>The best merge that passes the buy rule (same card, same tier owned; Bronze-Gold), or null.</summary>
    public MergeOption? MergeCard { get; init; }

    /// <summary>Merge share (%) for every shop card that can merge, for the badges: the card itself left out of the owned cards.</summary>
    public IReadOnlyDictionary<Guid, int> MergePercents { get; init; } = new Dictionary<Guid, int>();

    /// <summary>Every shown card that merges with an owned one and the gold can buy (the fact line, whatever the suggestion).</summary>
    public IReadOnlyList<MergeOffer> MergeOffers { get; init; } = Array.Empty<MergeOffer>();

    /// <summary>Run day of the shop (null when unread): days 1-3 change the badge legend and S43.</summary>
    public int? Day { get; init; }

    public int Taken =>
        Kind switch
        {
            ShopActionKind.Buy => BoughtSize,
            ShopActionKind.EconomyBuy => BoughtSize + (Gain?.Items ?? 0),
            _ => 0,
        };
}

/// <summary>
/// Shop suggestion from the badge fit (share of similar ten-win builds that use a card). No combat,
/// no win rate, no reroll odds, no selling: it suggests a buy only above a fixed threshold and
/// otherwise says it cannot judge.
/// </summary>
public static class ShopActionAdvisor
{
    // Thresholds come from the rule table (shop-rules.txt, with their basis); NaN when it cannot be read.
    private static double Threshold(string name) => ShopRules.Current?.Threshold(name) ?? double.NaN;

    /// <summary>
    /// Shop cards against the closest ten-win builds. Below the table's median of shared cards
    /// (shop_minimum_median_shared) the sample falls back to the whole hero.
    /// </summary>
    public static TenWinFitResult Fits(IReadOnlyList<IReadOnlyCollection<Guid>> heroBuilds, IReadOnlyCollection<Guid> owned, IEnumerable<Guid> ids, ShopRules? rules = null) =>
        TenWinFitAdvisor.Rank(heroBuilds, owned, ids, minimumMedianShared: (rules ?? ShopRules.Current)?.Threshold("shop_minimum_median_shared") ?? TenWinFitAdvisor.MinimumMedianShared);

    /// <summary>
    /// Ranking score: (builds of the closest sample holding the card + w × hero-wide share) /
    /// (sample + w), w = hero_mix_weight. Only orders the cards; the shown number stays the
    /// similar-build share. w = 0 is the plain similar-build share.
    /// </summary>
    public static IReadOnlyList<TenWinFit> Ordered(TenWinFitResult fits, IReadOnlyDictionary<Guid, double> heroShare, double weight) =>
        fits.Fits
            .OrderByDescending(f => (f.MatchCount + weight * heroShare[f.TemplateId]) / Math.Max(1, f.SampleCount + weight))
            .ThenByDescending(f => f.MatchCount)
            .ThenBy(f => f.TemplateId)
            .ToArray();

    /// <summary>Tiers a same-tier merge is suggested for: two of these become one of the next tier
    /// (decision records: Bronze→Silver 18, Silver→Gold 17, Gold→Diamond 10, also with no free slot).
    /// Diamond and Legendary are unconfirmed.</summary>
    public static readonly string[] MergeTiers = { "Bronze", "Silver", "Gold" };

    /// <summary>
    /// Shop cards that merge with an owned card of the same tier, each ranked against the closest
    /// builds found with the other owned cards (the card itself left out, so its own presence does
    /// not inflate the share), with the same buy rule as a new card.
    /// </summary>
    public static IReadOnlyList<MergeOption> Merges(
        IReadOnlyList<IReadOnlyCollection<Guid>> heroBuilds,
        IReadOnlyCollection<Guid> owned,
        IReadOnlyList<ShopOffer> shop,
        IReadOnlyDictionary<Guid, IReadOnlyCollection<string>>? ownedTiers,
        ShopRules? rules = null
    )
    {
        var table = rules ?? ShopRules.Current;
        if (ownedTiers == null || table == null)
            return Array.Empty<MergeOption>();
        var list = new List<MergeOption>();
        foreach (var offer in shop.GroupBy(o => o.TemplateId).Select(g => g.First()))
        {
            if (offer.Tier is not { } tier || Array.IndexOf(MergeTiers, tier) < 0)
                continue;
            if (!ownedTiers.TryGetValue(offer.TemplateId, out var have) || !have.Contains(tier))
                continue;
            var rest = owned.Where(id => id != offer.TemplateId).ToArray();
            var fits = Fits(heroBuilds, rest, new[] { offer.TemplateId }, table);
            var fit = fits.Fits.FirstOrDefault(f => f.TemplateId == offer.TemplateId);
            if (fit == null)
                continue;
            var hero = TenWinFitAdvisor.Rank(heroBuilds, Array.Empty<Guid>(), new[] { offer.TemplateId }).Fits[0].Percent;
            var threshold = table.BuyThreshold(OwnedKinds(heroBuilds, rest));
            var passes = fits.Basis == TenWinFitBasis.Nearest && threshold is { } t && fit.Percent >= t && fit.Percent >= hero;
            list.Add(new MergeOption(offer, tier, MergeTiers.Length > Array.IndexOf(MergeTiers, tier) + 1 ? MergeTiers[Array.IndexOf(MergeTiers, tier) + 1] : "Diamond", fit, hero, threshold, passes));
        }
        return list.OrderByDescending(m => m.Passes).ThenByDescending(m => m.Fit.Percent - (m.Threshold ?? 0)).ThenByDescending(m => m.Fit.Percent).ThenBy(m => m.Offer.TemplateId).ToArray();
    }

    /// <summary>Owned card kinds that appear in the hero's ten-win builds (duplicates counted once).</summary>
    public static int OwnedKinds(IReadOnlyList<IReadOnlyCollection<Guid>> heroBuilds, IEnumerable<Guid> owned) =>
        owned.Where(id => id != Guid.Empty).Distinct().Count(id => heroBuilds.Any(b => b.Contains(id)));

    /// <summary>
    /// The buy threshold (share of the closest builds, %) for these owned cards, from the rule
    /// table's bands; null: no suggestion. Recommend, Wanted and the badges all use this.
    /// </summary>
    public static double? BuyThreshold(IReadOnlyList<IReadOnlyCollection<Guid>> heroBuilds, IEnumerable<Guid> owned, ShopRules? rules = null) =>
        (rules ?? ShopRules.Current)?.BuyThreshold(OwnedKinds(heroBuilds, owned));

    /// <summary>Last day an economy card is suggested; later it only shows as a note.</summary>
    public static int LastEconomyDay => (int)Threshold("last_economy_day");

    /// <summary>How many coming shops "save gold" looks ahead (rule table save_shops).</summary>
    public static int SaveShops => (int)Threshold("save_shops");

    /// <summary>Chance of a fitting card within save_shops coming shops needed for "save gold" (0-1).</summary>
    public static double SaveChance => Threshold("save_chance");

    /// <summary>Chance that at least one of <paramref name="shops"/> shops shows a fitting card: 1 − (1 − average)^shops.</summary>
    public static double WithinShops(double average, int shops) => 1 - Math.Pow(1 - Math.Max(0, Math.Min(1, average)), shops);

    /// <summary>
    /// The shop has nothing to buy (below threshold, no match, or a hero-wide favourite) among similar
    /// builds, so "save gold" needs the next-shop average. The game and the replay tool both use this.
    /// </summary>
    /// <summary>
    /// "Save gold" stays unless gold is plainly not what stops a buy: the next-shops average with no gold
    /// limit is less than encounter_close above the one with the gold held now (no income counted), AND
    /// the gold now covers the dearest wanted card the next shops can show. The first alone is close to
    /// "the cheapest fitting card is affordable". Unknown price or gold: "save gold" as before. Otherwise the line becomes facts
    /// (GoldEnough): S40 with this shop's reroll chance and cost, S41 without a reroll.
    /// </summary>
    public static ShopAction GoldCheck(ShopAction action, NextShopOdds.Result? next, int? gold, ShopRules? rules = null)
    {
        if (action.Kind != ShopActionKind.SaveGold || next?.AnyGold is not { } anyGold || next.GoldNow is not { } now
            || next.MaxWantedPrice is not { } dearest || gold is not { } held)
            return action;
        var close = (rules ?? ShopRules.Current)?.Threshold("encounter_close") ?? 0.05;
        if (anyGold - now >= close || held < dearest)
            return action;
        // No evidence for "don't buy" either (virtual runs r1: following it lost 0.37 wins a run, 95% -0.77 to +0.03):
        // back to the cannot-judge line the save-gold rule came from, plus the facts.
        return action with
        {
            Kind = action.Rule switch
            {
                "S24" => ShopActionKind.NoMatch,
                "S25" => ShopActionKind.Weak,
                _ => ShopActionKind.HeroFavored,
            },
            GoldNotNeeded = true,
            // No fitting card left affordable after paying the reroll: S41.
            Rule = next.Reroll is > 0 ? "S40" : "S41",
            RerollChance = next.Reroll,
            RerollCost = next.RerollCost,
        };
    }

    public static bool NeedsNextShops(ShopAction action) =>
        action.Similar && action.Kind is ShopActionKind.Weak or ShopActionKind.NoMatch or ShopActionKind.HeroFavored;

    /// <summary>
    /// Cards that would pass the buy threshold (closest builds, at least the minimum, at least the
    /// hero-wide share): what "a wanted card" means for the next shops.
    /// </summary>
    public static HashSet<Guid> Wanted(
        IReadOnlyList<IReadOnlyCollection<Guid>> heroBuilds,
        IReadOnlyCollection<Guid> owned,
        IEnumerable<Guid> ids,
        ShopRules? rules = null
    )
    {
        if ((rules ?? ShopRules.Current) is not { } table)
            return new HashSet<Guid>();
        var candidates = ids.Where(id => !owned.Contains(id)).Distinct().ToArray();
        var fits = Fits(heroBuilds, owned, candidates, table);
        if (fits.Basis != TenWinFitBasis.Nearest)
            return new HashSet<Guid>();
        var hero = TenWinFitAdvisor.Rank(heroBuilds, Array.Empty<Guid>(), candidates).Fits.ToDictionary(f => f.TemplateId, f => f.Percent);
        if (BuyThreshold(heroBuilds, owned, table) is not { } minimum)
            return new HashSet<Guid>();
        return fits.Fits.Where(f => f.Percent >= minimum && f.Percent >= hero[f.TemplateId]).Select(f => f.TemplateId).ToHashSet();
    }

    // free: board + stash free slots (tomorrow's small items); place: the larger of the board's and
    // the stash's free slots, since one card sits in one of them.
    public static ShopAction Recommend(
        IReadOnlyList<IReadOnlyCollection<Guid>> heroBuilds,
        IReadOnlyCollection<Guid> owned,
        IReadOnlyList<ShopOffer> shop,
        int? gold,
        int? free,
        TomorrowItems? tomorrow,
        int? goldTarget,
        int? place = null,
        int? day = null,
        double? nextShops = null,
        ShopRules? rules = null,
        IReadOnlyDictionary<Guid, IReadOnlyCollection<string>>? ownedTiers = null
    )
    {
        var table = rules ?? ShopRules.Current;
        place ??= free;
        var merges = Merges(heroBuilds, owned, shop, ownedTiers, table);
        var merge = merges.FirstOrDefault(m => m.Passes);
        var mergePercents = merges.ToDictionary(m => m.Offer.TemplateId, m => m.Fit.Percent);
        var mergeOffers = ownedTiers == null || gold == null
            ? Array.Empty<MergeOffer>()
            : shop.Where(o => o.Tier is { } t && Array.IndexOf(MergeTiers, t) >= 0 && ownedTiers.TryGetValue(o.TemplateId, out var have) && have.Contains(t) && o.Price is { } p && p <= gold)
                .GroupBy(o => o.TemplateId)
                .Select(g => g.First())
                .Select(o => new MergeOffer(o.TemplateId, o.Tier!, Array.IndexOf(MergeTiers, o.Tier) + 1 < MergeTiers.Length ? MergeTiers[Array.IndexOf(MergeTiers, o.Tier) + 1] : "Diamond"))
                .ToArray();
        var candidates = shop.Where(o => !owned.Contains(o.TemplateId))
            .GroupBy(o => o.TemplateId)
            .ToDictionary(g => g.Key, g => g.First());
        var fits = Fits(heroBuilds, owned, candidates.Keys, table);
        var similar = fits.Basis == TenWinFitBasis.Nearest;
        var heroFits = TenWinFitAdvisor.Rank(heroBuilds, Array.Empty<Guid>(), candidates.Keys).Fits.ToDictionary(f => f.TemplateId);
        int HeroPercent(Guid id) => heroFits[id].Percent;
        var ownedKinds = OwnedKinds(heroBuilds, owned);
        var threshold = table?.BuyThreshold(ownedKinds);
        bool Share(TenWinFit fit) => threshold is { } t && fit.Percent >= t;
        bool Passes(TenWinFit fit) =>
            similar && Share(fit) && fit.Percent >= HeroPercent(fit.TemplateId);
        var ordered = table == null
            ? fits.Fits
            : Ordered(fits, heroFits.ToDictionary(p => p.Key, p => p.Value.SampleCount == 0 ? 0 : (double)p.Value.MatchCount / p.Value.SampleCount), table.Threshold("hero_mix_weight"));
        // Economy cards below the threshold: ten-win stats cannot price them.
        var economy = fits.Fits.Where(fit => candidates[fit.TemplateId].Economy && !Passes(fit)).Select(fit => fit.TemplateId).ToArray();
        ShopAction Make(ShopActionKind kind, TenWinFit? card = null, int hero = 0, int? price = null, int? left = null, int? shortBy = null, int size = 1) =>
            new(kind, card, hero, price, left, shortBy, fits.SampleCount, economy, free, tomorrow, goldTarget)
            {
                BoughtSize = size,
                Similar = similar,
                Threshold = threshold,
                OwnedKinds = ownedKinds,
                CardIsEconomy = card != null && candidates.TryGetValue(card.TemplateId, out var o) && o.Economy,
                MergeCard = merge,
                MergePercents = mergePercents,
                MergeOffers = mergeOffers,
                Day = day,
            };

        if (table == null)
            return Make(ShopActionKind.Unknown) with { Rule = "table-error" };

        // Facts for the rule table: every calculation is here, the table only picks the row.
        var best = fits.SampleCount == 0 ? null : ordered.FirstOrDefault();
        var match = best != null && best.MatchCount > 0;
        var heroPercent = best != null && match ? HeroPercent(best.TemplateId) : 0;
        var offer = match ? candidates[best!.TemplateId] : null;
        var priced = offer?.Price != null && place != null;
        var money = gold ?? 0;
        var afford = priced && offer!.Price!.Value <= money;
        var room = priced && place!.Value >= offer!.Size;
        // Economy buy: only with a fixed gain from card data, enough gold, a place for the card, and
        // room left for its daily items next to the items already due tomorrow. Only up to the last
        // economy day ("grow money early, spend it mid-run").
        var due = tomorrow is { CountUnknown: false } known ? known.SlotsNeeded : (int?)null;
        var pick = gold == null || day is not { } today || today < 1 || today > table.Threshold("last_economy_day")
            ? null
            : candidates
                .Values.Where(o =>
                    o.Gain is { } g
                    && o.Price is { } p
                    && o.Sell is { } sl
                    && p <= money
                    && place is { } at
                    && at >= o.Size
                    && free is { } f
                    && due is { } d
                    && f - o.Size - g.Items - d >= 0
                    && EconomyValue.Breakeven(p, sl, g) is not null
                )
                // Day-based cards first: hour-start counts (Masterpiece) cannot be compared with days,
                // since how many hours start a day is unconfirmed. Then the shortest break-even.
                .OrderBy(o => o.Gain!.Earn == EconomyEarn.SellPerHour)
                .ThenBy(o => EconomyValue.Breakeven(o.Price!.Value, o.Sell!.Value, o.Gain))
                .ThenBy(o => o.TemplateId)
                .FirstOrDefault();
        var pickFit = pick == null ? null : fits.Fits.FirstOrDefault(x => x.TemplateId == pick.TemplateId);
        var facts = new ShopFacts(
            Gold: gold != null,
            Sample: fits.SampleCount > 0,
            Cards: threshold != null,
            Match: match,
            Similar: similar,
            Share: match && Share(best!),
            Hero: match && best!.Percent >= heroPercent,
            Priced: priced,
            Afford: afford,
            Room: room,
            Econ: pick == null ? "none" : pickFit == null ? "nofit" : "buy",
            Next: nextShops is { } nx && WithinShops(nx, (int)table.Threshold("save_shops")) >= table.Threshold("save_chance"),
            Merge: gold == null || merge?.Offer.Price is not { } mergePrice ? "none" : mergePrice <= money ? "buy" : "short"
        );
        var rule = table.Pick(facts);
        if (rule == null)
            return Make(ShopActionKind.Unknown) with { Rule = "table-error" };
        var action = rule.Kind switch
        {
            ShopActionKind.Buy => Make(ShopActionKind.Buy, best, heroPercent, offer!.Price, money - offer.Price!.Value, size: offer.Size),
            ShopActionKind.ShortGold => Make(ShopActionKind.ShortGold, best, heroPercent, offer!.Price, money, offer.Price!.Value - money),
            ShopActionKind.NoRoom => Make(ShopActionKind.NoRoom, best, heroPercent, offer!.Price, money, offer.Size - place!.Value),
            ShopActionKind.EconomyBuy => Make(ShopActionKind.EconomyBuy, pickFit, HeroPercent(pickFit!.TemplateId), pick!.Price, money - pick.Price!.Value, size: pick.Size) with
            {
                Economy = economy.Where(id => id != pick.TemplateId).ToArray(),
                Gain = pick.Gain,
                Sell = pick.Sell,
            },
            ShopActionKind.FewCards => Make(ShopActionKind.FewCards),
            ShopActionKind.Merge => Make(ShopActionKind.Merge, merge!.Fit, merge.HeroPercent, merge.Offer.Price, money - merge.Offer.Price!.Value, size: 0) with
            {
                SampleCount = merge.Fit.SampleCount,
                Threshold = merge.Threshold,
            },
            ShopActionKind.MergeShortGold => Make(ShopActionKind.MergeShortGold, merge!.Fit, merge.HeroPercent, merge.Offer.Price, money, merge.Offer.Price!.Value - money, size: 0) with
            {
                SampleCount = merge.Fit.SampleCount,
                Threshold = merge.Threshold,
            },
            ShopActionKind.SaveGold => Make(match ? ShopActionKind.Weak : ShopActionKind.NoMatch, match ? best : null, heroPercent) with
            {
                Kind = ShopActionKind.SaveGold,
                NextShops = nextShops,
                SaveShopsCount = (int)table.Threshold("save_shops"),
            },
            ShopActionKind.Unknown when !facts.Gold || !facts.Sample => Make(ShopActionKind.Unknown),
            ShopActionKind.NoMatch => Make(ShopActionKind.NoMatch),
            var other => Make(other, best, heroPercent),
        };
        // S43: on days 1-3 a save-gold rule that rests only on the fit share is cannot-judge (ten-win decks are
        // last-day boards, so early cards score low; days 1-3 purchases: 30 of 47 low-share cards kept 3+ days).
        // Gold shortage (S14) is a different row and stays.
        if (rule.Kind == ShopActionKind.SaveGold && day is >= 1 and <= 3)
            return action with
            {
                Kind = rule.Id switch
                {
                    "S26" => ShopActionKind.HeroFavored,
                    "S25" => ShopActionKind.Weak,
                    _ => ShopActionKind.NoMatch,
                },
                Rule = "S43",
                NextShops = null,
            };
        return action with { Rule = rule.Id };
    }

    // The merge note next to a new-card suggestion: only with a read price the gold covers.
    // Buy: compared with the gold left after the new card too (both, or one of the two; no order).
    // ShortGold: buying the merge takes from the gold saved for the new card, so say how short it gets.
    private static string? MergeNote(ShopAction action, Func<Guid, string> nameOf, string newName)
    {
        if (action.MergeCard is not { Offer.Price: { } price } merge || action.GoldLeft is not { } left)
            return null;
        var card = nameOf(merge.Offer.TemplateId);
        var also = F(T("{0} merge also possible · no slot used · {1} gold", "{0} 합치기도 가능 · 칸 안 씀 · {1}골드"), card, N(price));
        switch (action.Kind)
        {
            case ShopActionKind.Buy:
                var money = left + action.Price!.Value;
                return price <= left ? also
                    : price <= money ? F(T("one of the two: merge {0} · no slot used · {1} gold", "둘 중 하나: {0} 합치기 · 칸 안 씀 · {1}골드"), card, N(price))
                    : null;
            case ShopActionKind.NoRoom:
                return price <= left ? also : null;
            case ShopActionKind.ShortGold:
                return price <= left
                    ? also + F(T(" · then {0} is {1} gold short", " · 사면 {0}까지 {1}골드 부족"), newName, N(action.Short!.Value + price))
                    : null;
            default:
                return null;
        }
    }

    private static string TierName(string tier) => tier switch
    {
        "Bronze" => T("Bronze", "브론즈"),
        "Silver" => T("Silver", "실버"),
        "Gold" => T("Gold", "골드"),
        "Diamond" => T("Diamond", "다이아"),
        _ => tier,
    };

    private static string MergeText(MergeOption merge, string name) =>
        F(T("merge {0} · {1} → {2} · no slot used", "{0} 합치기 · {1} → {2} · 칸 안 씀"), name, TierName(merge.Tier), TierName(merge.NextTier));

    private static string T(string en, string ko) => L.Resolve(new LocalizedTextSet(en, en, null, en, en, ko, en));

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string F(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);

    /// <summary>At most two lines: the action, then stock, gold and the badge legend.</summary>
    public static IReadOnlyList<string> Describe(ShopAction action, Func<Guid, string> nameOf, string? slot = null)
    {
        var first = new List<string>();
        var name = action.Card is { } c ? nameOf(c.TemplateId) : string.Empty;
        var shares = action.Card is { } card
            ? action.Similar
                ? F(T("used by {0} of the {1} ten-win builds closest to mine · whole hero {2}%", "내 카드와 가장 비슷한 10승 빌드 {1}개 중 {0}개가 씀 · 영웅 전체 {2}%"), N(card.MatchCount), N(action.SampleCount), N(action.HeroPercent))
                : F(T("whole-hero ten-win builds {0}%", "영웅 전체 10승 빌드 {0}%"), N(action.HeroPercent))
            : null;
        if (action.Rule == "S43")
            first.Add(T("Cannot judge · on days 1-3 the ten-win decks cannot tell cards apart", "판단 불가 · 초반(1~3일)에는 10승 덱 기준으로 카드를 가르기 어려움"));
        else
        switch (action.Kind)
        {
            case ShopActionKind.Buy:
                first.Add(T("Suggest", "추천") + ": " + F(T("buy {0}", "{0} 사기"), name) + (slot == null ? string.Empty : " → " + F(T("slot {0}", "{0}번 칸"), slot)));
                first.Add(F(T("{0} gold, {1} left", "{0}골드, {1}골드 남음"), N(action.Price!.Value), N(action.GoldLeft!.Value)));
                break;
            case ShopActionKind.EconomyBuy:
                first.Add(T("Suggest", "추천") + ": " + EconomyValue.Describe(name, action.Price!.Value, action.Sell!.Value, action.Gain) + (slot == null ? string.Empty : " → " + F(T("slot {0}", "{0}번 칸"), slot)));
                first.Add(F(T("{0} gold, {1} left", "{0}골드, {1}골드 남음"), N(action.Price!.Value), N(action.GoldLeft!.Value)));
                break;
            // The next-shops chance is not shown: 50 shops, predicted 15%, a fitting card within 3 shops on 32% (95% 20-46%).
            case ShopActionKind.SaveGold:
                first.Add(
                    T("Suggest", "추천") + ": "
                        + (action.Rule == "S26" && action.Card != null
                            ? F(T("save gold · top pick: {0} (used more by the whole hero); the next shops may show a fitting card", "돈 모으기 · 1순위: {0}(영웅 전체에서 더 많이 쓰는 카드), 다음 상점에서 볼 수 있음"), name)
                            : T("save gold · no fitting card here now; the next shops may show one", "돈 모으기 · 지금은 맞는 카드 없음, 다음 상점에서 볼 수 있음"))
                );
                break;
            case ShopActionKind.Merge:
                first.Add(T("Suggest", "추천") + ": " + MergeText(action.MergeCard!, name));
                first.Add(F(T("{0} gold, {1} left", "{0}골드, {1}골드 남음"), N(action.Price!.Value), N(action.GoldLeft!.Value)));
                break;
            case ShopActionKind.MergeShortGold:
                first.Add(F(T("{0} merge fits but is {1} gold short ({2} left)", "{0} 합치기가 맞지만 {1}골드 부족 ({2}골드 있음)"), name, N(action.Short!.Value), N(action.GoldLeft!.Value)));
                break;
            case ShopActionKind.ShortGold:
                first.Add(F(T("{0} fits but is {1} gold short ({2} left)", "{0}가 맞지만 {1}골드 부족 ({2}골드 있음)"), name, N(action.Short!.Value), N(action.GoldLeft!.Value)));
                break;
            case ShopActionKind.NoRoom:
                first.Add(F(T("{0} fits but needs {1} more slot(s)", "{0}가 맞지만 {1}칸 부족"), name, N(action.Short!.Value)));
                break;
            case ShopActionKind.Weak:
                first.Add(
                    F(T("Cannot judge · top pick {0} is used by only {1} of the {2} closest ten-win builds", "판단 불가 · 1순위 {0}도 비슷한 10승 빌드 {2}개 중 {1}개만 씀"), name, N(action.Card!.MatchCount), N(action.SampleCount))
                        + (action.Threshold is { } need
                            ? F(T(" (needs {0})", " (기준 {0}개)"), N((int)Math.Ceiling(need * action.SampleCount / 100 - 1e-9)))
                            : string.Empty)
                );
                break;
            case ShopActionKind.HeroFavored:
                first.Add(F(T("Cannot judge · top pick: {0} (used more by the whole hero than by builds like mine)", "판단 불가 · 1순위: {0}(내 빌드보다 영웅 전체에서 더 많이 쓰는 카드)"), name));
                break;
            case ShopActionKind.FewCards:
                first.Add(T("Cannot judge · more cards are needed to find similar builds", "판단 불가 · 카드가 더 모여야 비슷한 빌드를 찾을 수 있음"));
                break;
            case ShopActionKind.NotSimilar:
                first.Add(T("Cannot judge · no similar build", "판단 불가 · 비슷한 빌드 없음") + " · " + name);
                break;
            case ShopActionKind.NoMatch:
                first.Add(T("Cannot judge · no shop card appears in similar ten-win builds", "판단 불가 · 비슷한 10승 빌드에 나온 상점 카드 없음"));
                break;
            default:
                first.Add(T("Cannot judge (gold, price or slots unreadable)", "판단 불가 (골드·가격·칸을 못 읽음)"));
                break;
        }
        if (action.CardIsEconomy && action.Kind is ShopActionKind.Buy or ShopActionKind.ShortGold or ShopActionKind.NoRoom)
            first.Add(T("economy card", "경제 카드"));
        if (shares != null && action.Kind is not (ShopActionKind.EconomyBuy or ShopActionKind.SaveGold))
            first.Add(shares);
        if (action.GoldNotNeeded)
        {
            first.Add(T("no need to save gold", "골드는 모으지 않아도 됨"));
            // One chance only, as a fact: a single reroll and three shops are different chances.
            if (action.Rule == "S40" && action.RerollChance is { } rc && action.RerollCost is { } cost)
                first.Add(F(T("reroll ({0} gold): fitting card about {1}%", "새로고침({0}골드)하면 맞는 카드 약 {1}%"), N(cost), N((int)Math.Round(rc * 100))));
            // S41's three-shop chance is not shown (same next-shops odds as save gold, which ran low).
        }

        var second = new List<string>();
        // A new card is suggested and a merge also passes: keep the suggestion, note the merge
        // (no evidence for an order between the two).
        if (MergeNote(action, nameOf, name) is { } note)
            second.Add(note);
        // Merges the lines above do not name: the fact only (no %, no order, no border).
        foreach (var m in action.MergeOffers)
        {
            var named = (action.Kind is ShopActionKind.Merge or ShopActionKind.MergeShortGold && action.Card?.TemplateId == m.TemplateId)
                || (action.MergeCard?.Offer.TemplateId == m.TemplateId && second.Count > 0 && MergeNote(action, nameOf, name) != null);
            if (named)
                continue;
            var fact = F(T("{0}: buying it upgrades it ({1} → {2})", "{0}: 사면 등급 올라감({1} → {2})"), nameOf(m.TemplateId), TierName(m.Tier), TierName(m.NextTier));
            if (LineWrap.Wrap(string.Join(" · ", second.Append(fact)), t => t.Length * 12f, 1920).Split('\n').Length <= 2)
                second.Add(fact);
        }
        foreach (var id in action.Economy)
            second.Add(F(T("{0}: economy card · ten-win stats cannot price it", "{0}: 경제 카드 · 10승 통계로는 값어치를 알 수 없음"), nameOf(id)));
        if (action.Tomorrow is { } items)
        {
            if (items.CountUnknown)
                second.Add(T("tomorrow's item count unknown", "내일 받을 물건 개수 모름"));
            else if (action.ClearForTomorrow is { } clear)
            {
                var freeAfter = action.Free!.Value - action.Taken;
                second.Add(F(T("{0} items tomorrow · {1} free → clear {2}", "내일 물건 {0}개 받음 · 빈칸 {1} → {2}칸 비우기"), N(items.Count), N(Math.Max(0, freeAfter)), N(clear))
                    + (items.SizeUnknown > 0 ? F(T(" ({0} of unknown size, counted as 1 slot)", " (크기 모름 {0}개는 1칸으로 셈)"), N(items.SizeUnknown)) : string.Empty));
            }
            if (items.HourlyCards > 0)
                second.Add(F(T("{0} card(s) also give items each hour", "시간마다 물건 주는 카드 {0}장 따로 있음"), N(items.HourlyCards)));
        }
        if (action.Kind == ShopActionKind.Buy && action.GoldTarget is { } target && action.GoldLeft < target)
            second.Add(F(T("{0} below the guide's {1}-gold target", "공략 목표 {1}골드보다 {0} 적음"), N(target - action.GoldLeft!.Value), N(target)));
        // The legend explains the badges; without similar builds no badges are shown, so no legend.
        // Days 1-3: one sentence that the share is a last-day measure (not on S43, which says so already).
        if (action.Similar && action.Kind != ShopActionKind.FewCards)
            second.Add(action.Day is >= 1 and <= 3 && action.Rule != "S43"
                ? T("% = ten-win decks' last day; early cards score low", "% = 10승 덱의 마지막 날 기준, 초반 카드는 낮게 나옴")
                : F(T("% = share of the {0} ten-win builds closest to mine using the card", "% = 내 카드와 가장 비슷한 10승 빌드 {0}개 중 쓰는 비율"), N(action.SampleCount)));
        return second.Count == 0 ? new[] { string.Join(" · ", first) } : new[] { string.Join(" · ", first), string.Join(" · ", second) };
    }

    // The three-shop chance is the first thing dropped when the line would pass two 1080p lines.
    private static string? Fits(List<string> first, string fact) =>
        LineWrap.Wrap(string.Join(" · ", first.Append(fact)), t => t.Length * 12f, 1920).Split('\n').Length <= 2 ? fact : null;

    /// <summary>
    /// "about 1 in N" with N rounded up, so it never reads better than the chance (42% → 1 in 3);
    /// from 50% on "1 in 2 or better", since "1 in 1" would read as certain.
    /// </summary>
    public static string Odds(double chance) =>
        chance >= 0.5
            ? T("a fitting card 1 in 2 or better", "2번 중 1번 이상 맞는 카드")
            : F(T("a fitting card about 1 in {0}", "약 {0}번 중 1번 맞는 카드"), N((int)Math.Ceiling(1 / Math.Max(chance, 1e-9) - 1e-9)));

    /// <summary>Jules guide economy targets (day → gold). Other heroes have none.</summary>
    public static int? GoldTarget(string? hero, int? day) =>
        hero == "Jules" && day is { } d
            ? d switch
            {
                4 => 20,
                5 => 30,
                6 => 40,
                _ => null,
            }
            : null;

    /// <summary>Minimum share of the closest builds for the tier-timing line (set from replay).</summary>
    public const int TierOutlookMinimumPercent = 50;

    private static readonly string[] TierNames = { "Bronze", "Silver", "Gold", "Diamond" };

    // Share of shop item and skill slots at the card's starting tier or above, from the game's
    // per-day tier table (index 0 Bronze .. 3 Diamond). Not the chance that this card appears.
    // Divided by the day's total, so float rounding cannot leave a sure tier just under 100%.
    // A day whose four values do not add up to about 1 is not shown: how the game draws then is unknown.
    public static double? TierShare(int startTier, IReadOnlyList<double>? weights)
    {
        if (weights is not { Count: 4 } || startTier is < 0 or > 3)
            return null;
        var total = weights.Sum();
        if (total < 0.99 || total > 1.01)
            return null;
        return weights.Skip(startTier).Sum() / total;
    }

    /// <summary>
    /// "Often used X starts at Gold · today (day 6) Gold+ 5% · day 7 20% · day 8 40% · regular shop".
    /// Null when the sample is not the closest builds, the card is below the minimum share,
    /// today's table is missing, or the tier is already certain.
    /// </summary>
    public static string? TierOutlook(
        TenWinFitResult fits,
        TenWinFit? mostUsedMissing,
        string cardName,
        int startTier,
        int today,
        Func<int, IReadOnlyList<double>?> weightsOfDay,
        int days = 3
    )
    {
        if (fits.Basis != TenWinFitBasis.Nearest || mostUsedMissing is not { } card || card.Percent < TierOutlookMinimumPercent)
            return null;
        if (TierShare(startTier, weightsOfDay(today)) is not { } now || now >= 0.995)
            return null;
        var tier = T(TierNames[startTier], new[] { "브론즈", "실버", "골드", "다이아" }[startTier]);
        var parts = new List<string>
        {
            F(T("often used {0} starts at {1}", "자주 쓰는 카드 {0}는 {1}부터"), cardName, tier),
            F(T("today (day {0}) {1}+ {2}%", "오늘({0}일) {1} 이상 {2}%"), N(today), tier, N((int)Math.Round(now * 100))),
        };
        for (var day = today + 1; day < today + days; day++)
            if (TierShare(startTier, weightsOfDay(day)) is { } later)
                parts.Add(F(T("day {0} {1}%", "{0}일 {1}%"), N(day), N((int)Math.Round(later * 100))));
        parts.Add(T("regular shop tier table", "일반 상점 기준"));
        return string.Join(" · ", parts);
    }
}
