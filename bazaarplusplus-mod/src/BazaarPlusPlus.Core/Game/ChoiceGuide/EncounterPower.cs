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

    /// <summary>Monsters: the value counts only if the fight is won (not computed).</summary>
    public bool IfWon { get; init; }

    /// <summary>"table": the card effect table's unit (remaining health difference); "board": % of my board's numbers.</summary>
    public string Unit { get; init; } = "board";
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
    private static double? CardGain(
        MerchantPool pool,
        PowerInput input,
        Guid card,
        int tier,
        CardEffectTable? fx
    )
    {
        if (fx != null)
            return TableGain(pool, input, card, tier, fx);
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

    // Table path: same-tier copy owned -> up; free space -> add; else add minus the weakest board item's add
    // (both in the table). Anything missing -> null (counted as not worked out).
    private static double? TableGain(
        MerchantPool pool,
        PowerInput input,
        Guid card,
        int tier,
        CardEffectTable fx
    )
    {
        double? best = null;
        foreach (
            var copy in input.Board.Where(c => c.Template == card && c.Tier == tier && tier < 3)
        )
            if (fx.Up(card, tier, input.Hero) is { } up)
                best = Math.Max(best ?? 0, up);
        if (
            fx.Add(card, tier, input.Hero) is not { } add
            || pool.ItemAt(card, tier) is not { } item
        )
            return best is { } b0 ? Math.Max(0, b0) : null;
        var used = input.Board.Sum(c => pool.ItemAt(c.Template, Math.Max(0, c.Tier))?.Slots ?? 0);
        if (used + item.Slots <= BoardSlots)
            return Math.Max(0, Math.Max(best ?? 0, add));
        var weakest = input
            .Board.Where(c =>
                (pool.ItemAt(c.Template, Math.Max(0, c.Tier))?.Slots ?? 0) + BoardSlots - used
                >= item.Slots
            )
            .Select(c => fx.Add(c.Template, c.Tier, input.Hero))
            .ToArray();
        if (weakest.Length == 0)
            return best is { } b1 ? Math.Max(0, b1) : 0;
        if (weakest.Any(w => w == null))
            return best is { } b2 ? Math.Max(0, b2) : null;
        return Math.Max(0, Math.Max(best ?? 0, add - weakest.Min()!.Value));
    }

    /// <summary>A paying shop: groups, the day's tier table, gold and shown slots.</summary>
    public static PowerValue Shop(
        MerchantPool pool,
        PowerInput input,
        IReadOnlyList<MerchantGroup> groups,
        IReadOnlyList<double> dayTiers,
        int gold,
        int slots,
        CardEffectTable? fx = null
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
                        ? CardGain(pool, input, c.TemplateId, t, fx)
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
        int limit,
        CardEffectTable? fx = null
    )
    {
        var gains = cards
            .Select(c =>
                (
                    c,
                    g: c.Tiers.Where(t => t < 4)
                        .Select(t => CardGain(pool, input, c.TemplateId, t, fx))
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

    // Grandmaster by the table: the better "up" of every pair of Bronze-Gold skills, averaged; pairs with a missing
    // entry are left out and counted.
    private static PowerResult TableGrandmaster(PowerInput input, CardEffectTable fx)
    {
        var ups = input
            .Skills.Where(s => s.Tier is >= 0 and <= 2)
            .Select(s => fx.Up(s.Template, s.Tier, input.Hero))
            .ToList();
        var pairs = new List<double>();
        var left = 0;
        if (ups.Count == 1)
        {
            if (ups[0] is { } only)
                pairs.Add(only);
            else
                left++;
        }
        for (var i = 0; i < ups.Count; i++)
        for (var j = i + 1; j < ups.Count; j++)
            if (ups[i] is { } a && ups[j] is { } b)
                pairs.Add(Math.Max(a, b));
            else
                left++;
        var mean = pairs.Count > 0 ? pairs.Average() : 0;
        return new PowerResult("grandmaster", 0, 0, mean, Array.Empty<string>())
        {
            Pairs = pairs.Count,
            PairsLeftOut = left,
        };
    }

    /// <summary>
    /// A monster, if won: one card of the monster's items and skills is handed out with no choice (records, 6 dev runs:
    /// 30 wins, one card each; 20 of 21 linked wins gave one of the monster's own cards). The value is the mean of
    /// max(0, gain) over the monster's cards. Whether the fight is won is not computed; shown only with a table.
    /// </summary>
    public static PowerValue Monster(
        MerchantPool pool,
        PowerInput input,
        Guid encounter,
        CardEffectTable? fx
    )
    {
        var loot = pool.MonsterLoot(encounter);
        if (loot.Count == 0)
            return new PowerValue(null, false, 0, 0, "monster loot not linked")
            {
                Unit = fx == null ? "board" : "table",
                IfWon = true,
            };
        // Assumption: each card on the monster's board is equally likely to be the one handed out (30 wins in the dev
        // records, one card each; the weights cannot be told from 21 linked wins). A card that would not help counts 0
        // (max(0, gain)); cards not worked out count 0 too, so the mean is a lower bound ("or more").
        var sum = 0.0;
        var solved = 0;
        var unsolved = 0;
        foreach (var x in loot)
        {
            var g = x.Skill
                ? fx?.Add(x.Card, x.Tier, input.Hero)
                : CardGain(pool, input, x.Card, x.Tier, fx);
            if (g is { } v)
            {
                sum += Math.Max(0, v);
                solved++;
            }
            else
                unsolved++;
        }
        double? mean = solved > 0 ? sum / loot.Count : null;
        return new PowerValue(
            mean,
            false,
            unsolved,
            loot.Count,
            mean == null ? "loot not in table" : null
        )
        {
            Unit = fx == null ? "board" : "table",
            IfWon = true,
        };
    }

    /// <summary>An event: the best pick by max health (lasting or today only) or a skill upgrade offer.</summary>
    public static PowerValue Event(
        MerchantPool pool,
        PowerInput input,
        EncounterOption option,
        CardEffectTable? fx = null
    )
    {
        var values = new List<(double Percent, bool Today)>();
        var unsolved = 0;
        foreach (var pick in option.Picks)
        {
            if (pick.MaxHealth > 0 && fx != null)
            {
                // Table unit: the health share times the table's effect of 1% max health.
                if (fx.HealthPerPercent is { } hpp && input.MaxHealth > 0)
                    values.Add((100.0 * pick.MaxHealth / input.MaxHealth * hpp, pick.Today));
                else
                    unsolved++;
            }
            else if (pick.MaxHealth > 0)
                values.Add(
                    (PowerEstimate.MaxHealth(input, pick.MaxHealth).TotalPercent, pick.Today)
                );
            else
                unsolved++;
        }
        if (option.Upgrades is { CardType: "Skill" })
        {
            var gm =
                fx != null ? TableGrandmaster(input, fx) : PowerEstimate.Grandmaster(pool, input);
            if (gm.Pairs > 0)
                values.Add((gm.TotalPercent, false));
            else if (option.UpgradeEligible != 0)
                unsolved++;
        }
        // Items handed out: valued like a free pick of one of them (a lower bound when more are given).
        if (option.EventItems.Count > 0)
        {
            var free = Free(pool, input, option.EventItems, 1, fx);
            if (free.Percent is { } fp)
                values.Add((fp, false));
            unsolved += free.Unsolved;
        }
        var considered =
            option.Picks.Count + (option.Upgrades != null ? 1 : 0) + option.EventItems.Count;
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
