#nullable enable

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
