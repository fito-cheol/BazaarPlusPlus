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
    public sealed record Result(double Average, double Low, double High, int Shops, int Unknown);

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
    );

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
        return Compute(
            pool,
            rows,
            set,
            state,
            day => input.DayTiers.TryGetValue(day, out var tiers) ? tiers : null,
            (card, tier) => wanted.Contains(card) && pool.BuyPrice(card, tier) is { } price && price <= input.Money
        );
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
