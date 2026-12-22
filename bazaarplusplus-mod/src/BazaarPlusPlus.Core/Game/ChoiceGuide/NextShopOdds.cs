#nullable enable

using BazaarPlusPlus.Core.GameState;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>One row of the day_hours table: the encounters one hour of a day can bring.</summary>
public sealed record DayHourRow(Guid SetId, int Day, IReadOnlyList<Guid> Encounters);

/// <summary>
/// "Next shops": the average chance that a shop coming later today or tomorrow shows a wanted
/// card. The hours inside a day carry no order in the data, so every hour row of today and
/// tomorrow counts once and every shop in a row equally. Encounters that are not shops are left
/// out; shops whose offer cannot be worked out are left out too and counted in Unknown.
/// </summary>
public static class NextShopOdds
{
    public sealed record Result(double Average, double Low, double High, int Shops, int Unknown)
    {
        /// <summary>The same average with no gold limit: well above Average means gold is what stops a buy.</summary>
        public double? AnyGold { get; init; }

        /// <summary>The same average with only the gold held now (no income): the "gold now" side of the check.</summary>
        public double? GoldNow { get; init; }

        /// <summary>Highest buy price among wanted cards the next shops can show (tiers with a chance above 0); null if any price is unknown.</summary>
        public int? MaxWantedPrice { get; init; }

        /// <summary>This shop rerolled once: chance of a fitting card still affordable after the cost (null: no reroll known).</summary>
        public double? Reroll { get; init; }

        public int? RerollCost { get; init; }
    }

    /// <summary>Game state read on the main thread; the work below runs off it.</summary>
    public sealed record Input(
        IReadOnlyList<IReadOnlyCollection<Guid>> Builds,
        IReadOnlyCollection<Guid> Owned,
        string Hero,
        int Day,
        IReadOnlyCollection<Guid> Skills,
        int Money,
        Guid? Current,
        IReadOnlyDictionary<int, IReadOnlyList<double>> DayTiers
    )
    {
        /// <summary>Gold now (Money adds the income for later shops); with the reroll fields, for the reroll chance.</summary>
        public int? Gold { get; init; }

        public int? RerollCost { get; init; }

        public int? RerollsLeft { get; init; }
    }

    /// <summary>Every name card data may use for a hero (The Dragons: "TheDragons" and "Hero8").</summary>
    public static IReadOnlyCollection<string> HeroNames(string hero) =>
        TheDragonsHeroId.IsAlias(hero) ? new[] { TheDragonsHeroId.CanonicalId, TheDragonsHeroId.LegacyId } : new[] { hero };

    /// <summary>
    /// The whole next-shop step: the set, the cards the next shops can offer, which of them are
    /// wanted (the buy threshold) and affordable with wallet plus income, and the average.
    /// </summary>
    public static Result? Run(MerchantPool pool, IReadOnlyList<DayHourRow> rows, Input input, ShopRules? rules = null)
    {
        if (PickSet(rows, input.Day, input.Current) is not { } set)
            return null;
        var state = new MerchantState(HeroNames(input.Hero), input.Day, input.Skills, input.Owned);
        var offered = rows.Where(r => r.SetId == set && (r.Day == input.Day || r.Day == input.Day + 1))
            .SelectMany(r => r.Encounters)
            .Distinct()
            .SelectMany(e => pool.Resolve(e, state).Groups.SelectMany(g => g.Cards).Select(c => c.TemplateId))
            .Distinct()
            .ToArray();
        var wanted = ShopActionAdvisor.Wanted(input.Builds, input.Owned, offered, rules);
        IReadOnlyList<double>? TiersOf(int day) => input.DayTiers.TryGetValue(day, out var tiers) ? tiers : null;
        var anyGold = Compute(pool, rows, set, state, TiersOf, (card, _) => wanted.Contains(card))?.Average;
        var goldNowAverage = input.Gold is { } held
            ? Compute(pool, rows, set, state, TiersOf, (card, tier) => wanted.Contains(card) && pool.BuyPrice(card, tier) is { } p && p <= held)?.Average
            : null;
        // Highest price a wanted card can cost in the next shops: only groups, cards and tiers with a chance.
        int? maxPrice = 0;
        foreach (var row in rows.Where(r => r.SetId == set && (r.Day == input.Day || r.Day == input.Day + 1)))
        {
            if (TiersOf(row.Day) is not { } dayTiers)
                continue;
            foreach (var encounter in row.Encounters.Distinct())
            {
                var resolved = pool.Resolve(encounter, state with { Day = row.Day });
                if (resolved.Kind != MerchantPoolKind.Shop)
                    continue;
                foreach (var group in resolved.Groups.Where(g => g.Weight > 0))
                    foreach (var card in group.Cards.Where(c => wanted.Contains(c.TemplateId)))
                        foreach (var tier in card.Tiers.Where(t => t >= 0 && t < dayTiers.Count && dayTiers[t] > 0))
                            maxPrice = maxPrice is { } m && pool.BuyPrice(card.TemplateId, tier) is { } price ? Math.Max(m, price) : null;
            }
        }
        double? reroll = null;
        if (input.Current is { } here && input.Gold is { } goldNow && input.RerollCost is { } cost && input.RerollsLeft is > 0 && cost <= goldNow
            && TiersOf(input.Day) is { } today && pool.Resolve(here, state) is { Kind: MerchantPoolKind.Shop } shop)
        {
            // Only the current shop's own cards, with the gold left after paying the reroll.
            var current = shop.Groups.SelectMany(g => g.Cards).Select(c => c.TemplateId).Distinct().ToArray();
            var wantedHere = ShopActionAdvisor.Wanted(input.Builds, input.Owned, current, rules);
            reroll = MerchantOdds.AtLeastOne(shop.Groups, today, (card, tier) => wantedHere.Contains(card) && pool.BuyPrice(card, tier) is { } p && p <= goldNow - cost, Math.Max(1, pool.Encounter(here)?.Limit ?? 3));
        }
        return Compute(
            pool,
            rows,
            set,
            state,
            TiersOf,
            (card, tier) => wanted.Contains(card) && pool.BuyPrice(card, tier) is { } price && price <= input.Money
        ) is { } result
            ? result with { AnyGold = anyGold, GoldNow = goldNowAverage, MaxWantedPrice = maxPrice, Reroll = reroll, RerollCost = reroll == null ? null : input.RerollCost }
            : null;
    }

    /// <summary>The run's set: the one whose rows for today hold the current encounter, else the largest.</summary>
    public static Guid? PickSet(IReadOnlyList<DayHourRow> rows, int day, Guid? current) =>
        rows.Where(r => r.Day == day && current is { } c && r.Encounters.Contains(c)).Select(r => (Guid?)r.SetId).FirstOrDefault()
        ?? rows.GroupBy(r => r.SetId).OrderByDescending(g => g.Count()).Select(g => (Guid?)g.Key).FirstOrDefault();

    public static Result? Compute(
        MerchantPool pool,
        IReadOnlyList<DayHourRow> rows,
        Guid setId,
        MerchantState state,
        Func<int, IReadOnlyList<double>?> tiersOfDay,
        Func<Guid, int, bool> wanted,
        int slots = 3
    )
    {
        var chances = new List<double>();
        var unknown = 0;
        var cache = new Dictionary<(Guid, int), double?>();
        foreach (var row in rows.Where(r => r.SetId == setId && (r.Day == state.Day || r.Day == state.Day + 1)))
        {
            if (tiersOfDay(row.Day) is not { } tiers)
                continue;
            foreach (var encounter in row.Encounters)
            {
                if (!cache.TryGetValue((encounter, row.Day), out var chance))
                {
                    var resolved = pool.Resolve(encounter, state with { Day = row.Day });
                    chance = resolved.Kind switch
                    {
                        MerchantPoolKind.Shop => MerchantOdds.AtLeastOne(resolved.Groups, tiers, wanted, slots) ?? double.NaN,
                        MerchantPoolKind.Unknown => double.NaN,
                        _ => null,
                    };
                    cache[(encounter, row.Day)] = chance;
                }
                if (chance is not { } value)
                    continue;
                if (double.IsNaN(value))
                    unknown++;
                else
                    chances.Add(value);
            }
        }
        // More unknown shops than known ones: the average would rest on too little.
        return chances.Count == 0 || unknown > chances.Count
            ? null
            : new Result(chances.Average(), chances.Min(), chances.Max(), chances.Count, unknown);
    }
}
