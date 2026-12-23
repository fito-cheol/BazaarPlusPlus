namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>
/// One candidate's expected power gain in percent (PowerEstimate units: offense % + defense %).
/// Today: the gain lasts only until the end of the day. Unsolved of Considered cards (or picks) could not be worked out;
/// with Unsolved > 0 the percent counts only the solved ones (a lower bound). Percent null: nothing could be worked out (Why).
/// </summary>
public sealed record PowerValue(
    double? Percent,
    bool Today,
    int Unsolved,
    int Considered,
    string? Why = null
)
{
    /// <summary>Board items counted as 0 because their numbers show nothing the estimate reads.</summary>
    public int UnreadBoard { get; init; }
}

/// <summary>
/// Expected power gain per encounter candidate, from card numbers only (no fight is run).
/// Shops and free items: for each card that can show, the best of buying it into free board space, replacing the
/// weakest item it fits over, or merging into an owned copy of the same tier; not buying is 0. The value is the
/// expectation over the shown slots of the best card (slots independent, MerchantOdds model). Item numbers are the
/// data's tier attributes, not the in-run values (buffs and enchantments are not counted).
/// </summary>
public static class EncounterPower
{
    public const int BoardSlots = 10;

    private sealed record Unit(double Offense, double Defense);

    private static Unit Value(IReadOnlyDictionary<string, double> a, double o0, double d0) =>
        new(
            o0 > 0 ? 100 * PowerEstimate.OffenseOf(a) / o0 : 0,
            d0 > 0 ? 100 * PowerEstimate.SustainOf(a) * PowerEstimate.Horizon / d0 : 0
        );

    private static double Sum(Unit u) => u.Offense + u.Defense;

    /// <summary>Board items as PowerCards from the data (template, tier); items the data lacks are left out.</summary>
    public static IReadOnlyList<PowerCard> Board(
        MerchantPool pool,
        IEnumerable<(Guid Template, int Tier)> items
    ) =>
        items
            .Select(x =>
                pool.ItemAt(x.Template, x.Tier) is { } d
                    ? new PowerCard(x.Template, x.Tier, d.Attributes)
                    : null
            )
            .Where(c => c != null)
            .ToArray()!;

    // Gain of taking (card, tier); null when its numbers say nothing (no damage, burn, poison, shield, heal or regen).
    private static double? CardGain(MerchantPool pool, PowerInput input, Guid card, int tier)
    {
        if (pool.ItemAt(card, tier) is not { } item)
            return null;
        var o0 = PowerEstimate.Offense(input.Board);
        var d0 = PowerEstimate.Defense(input.MaxHealth, input.Board);
        var mine = Sum(Value(item.Attributes, o0, d0));
        if (
            mine <= 0
            && PowerEstimate.OffenseOf(item.Attributes) <= 0
            && PowerEstimate.SustainOf(item.Attributes) <= 0
        )
            return null;
        var used = input.Board.Sum(c => pool.ItemAt(c.Template, c.Tier)?.Slots ?? 0);
        var best = 0.0;
        if (used + item.Slots <= BoardSlots)
            best = mine;
        else
        {
            var weakest = input
                .Board.Where(c =>
                    (pool.ItemAt(c.Template, c.Tier)?.Slots ?? 0) + BoardSlots - used >= item.Slots
                )
                .Select(c => Sum(Value(c.Attributes, o0, d0)))
                .DefaultIfEmpty(double.NaN)
                .Min();
            if (!double.IsNaN(weakest))
                best = Math.Max(best, mine - weakest);
        }
        // Same card at the same tier merges into the next tier (below Diamond).
        foreach (
            var copy in input.Board.Where(c => c.Template == card && c.Tier == tier && tier < 3)
        )
            if (pool.ItemAt(card, tier + 1) is { } up)
                best = Math.Max(
                    best,
                    Sum(Value(up.Attributes, o0, d0)) - Sum(Value(copy.Attributes, o0, d0))
                );
        return Math.Max(0, best);
    }

    /// <summary>A paying shop: groups, the day's tier table, gold and shown slots.</summary>
    public static PowerValue Shop(
        MerchantPool pool,
        PowerInput input,
        IReadOnlyList<MerchantGroup> groups,
        IReadOnlyList<double> dayTiers,
        int gold,
        int slots
    )
    {
        var gains = new Dictionary<(Guid, int), double?>();
        foreach (var c in groups.SelectMany(g => g.Cards))
        foreach (var t in c.Tiers)
            if (
                dayTiers.Count == 4
                && t < 4
                && dayTiers[t] > 0
                && !gains.ContainsKey((c.TemplateId, t))
            )
                gains[(c.TemplateId, t)] =
                    pool.BuyPrice(c.TemplateId, t) is { } price && price <= gold
                        ? CardGain(pool, input, c.TemplateId, t)
                        : 0;
        var unsolved = gains
            .Where(g => g.Value == null)
            .Select(g => g.Key.Item1)
            .Distinct()
            .Count();
        var considered = gains.Keys.Select(k => k.Item1).Distinct().Count();
        double? Slot(double g) =>
            MerchantOdds.PerSlot(
                groups,
                dayTiers,
                (id, tier) => gains.TryGetValue((id, tier), out var v) && v >= g
            );
        return Expect(
            gains.Values.Where(v => v > 0).Select(v => v!.Value),
            Slot,
            slots,
            unsolved,
            considered
        );
    }

    /// <summary>Free items: the cards and the tiers the data fixes for them, picked uniformly; limit shown.</summary>
    public static PowerValue Free(
        MerchantPool pool,
        PowerInput input,
        IReadOnlyList<MerchantCard> cards,
        int limit
    )
    {
        var gains = cards
            .Select(c =>
                (
                    c,
                    g: c.Tiers.Where(t => t < 4)
                        .Select(t => CardGain(pool, input, c.TemplateId, t))
                        .ToArray()
                )
            )
            .ToArray();
        var unsolved = gains.Count(x => x.g.Length == 0 || x.g.All(v => v == null));
        double? Slot(double g) =>
            gains.Length == 0
                ? 0
                : gains.Sum(x => x.g.Length == 0 ? 0 : (double)x.g.Count(v => v >= g) / x.g.Length)
                    / gains.Length;
        return Expect(
            gains.SelectMany(x => x.g).Where(v => v > 0).Select(v => v!.Value),
            Slot,
            limit,
            unsolved,
            gains.Length
        );
    }

    // E[max over n slots] = sum over gain steps of (step) × P(max >= gain), slots independent.
    private static PowerValue Expect(
        IEnumerable<double> values,
        Func<double, double?> perSlot,
        int n,
        int unsolved,
        int considered
    )
    {
        var levels = values.Distinct().OrderByDescending(v => v).ToArray();
        var total = 0.0;
        for (var i = 0; i < levels.Length; i++)
        {
            if (perSlot(levels[i]) is not { } p)
                return new PowerValue(null, false, unsolved, considered, "tiers unknown");
            var step = levels[i] - (i + 1 < levels.Length ? levels[i + 1] : 0);
            total += step * (1 - Math.Pow(1 - p, Math.Max(1, n)));
        }
        return considered > 0 && unsolved == considered
            ? new PowerValue(null, false, unsolved, considered, "no card numbers")
            : new PowerValue(total, false, unsolved, considered);
    }

    /// <summary>
    /// Board items with a cooldown whose numbers give no damage, burn, poison, shield, heal or regen (their effect is in
    /// abilities the card numbers do not show). With any of them the board's base is unknown, so no percent is given.
    /// </summary>
    public static int UnreadBoard(PowerInput input) =>
        input.Board.Count(c =>
            PowerEstimate.OffenseOf(c.Attributes) <= 0 && PowerEstimate.SustainOf(c.Attributes) <= 0
        );

    /// <summary>An event: the best pick by max health (lasting or today only) or a skill upgrade offer.</summary>
    public static PowerValue Event(MerchantPool pool, PowerInput input, EncounterOption option)
    {
        var values = new List<(double Percent, bool Today)>();
        var unsolved = 0;
        foreach (var pick in option.Picks)
        {
            if (pick.MaxHealth > 0)
                values.Add(
                    (PowerEstimate.MaxHealth(input, pick.MaxHealth).TotalPercent, pick.Today)
                );
            else
                unsolved++;
        }
        if (option.Upgrades is { CardType: "Skill" })
        {
            var gm = PowerEstimate.Grandmaster(pool, input);
            if (gm.Pairs > 0)
                values.Add((gm.TotalPercent, false));
            else if (option.UpgradeEligible != 0)
                unsolved++;
        }
        var considered = option.Picks.Count + (option.Upgrades != null ? 1 : 0);
        if (values.Count == 0)
            return new PowerValue(
                null,
                false,
                unsolved,
                considered,
                considered == 0 ? "no readable effect" : "effect not in card numbers"
            );
        // Lasting and today-only gains are not compared on one scale yet: the lasting best is shown when there is one.
        var lasting = values.Where(v => !v.Today).ToArray();
        var best =
            lasting.Length > 0
                ? lasting.OrderByDescending(v => v.Percent).First()
                : values.OrderByDescending(v => v.Percent).First();
        return new PowerValue(best.Percent, best.Today, unsolved, considered);
    }
}
