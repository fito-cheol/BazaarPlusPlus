namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>
/// Ten-win share chooser (combat engine test round 2, enc_choice2.py ratio_fn at 20b1e880), behind the switch
/// encounter_share_pick. A card's share = how many of the 40 closest ten-win builds of the hero hold it, divided by 40
/// (40 even with fewer builds). Closeness: each of my hand cards other than the card itself adds ln(builds / builds
/// holding it); ties by build order. Owned cards are not left out. A candidate's value is E[max(0, best share among
/// what it hands out)]: a shop draws its slots (3 when unknown) with replacement by per-slot chance, a card the gold
/// cannot buy counting 0; a free pick draws k of its cards without replacement, equally likely; event items are all
/// given. The test averages 5 random draws; here the expectation is exact. Candidates without cards (health, skill
/// upgrade, other events, monsters) have no value ("not compared"); the pick counts them 0 like the test.
/// </summary>
public static class EncounterShare
{
    public const int Nearest = 40;

    public sealed record Result(IReadOnlyList<double?> Values, int? Pick, bool Tied);

    public static Result Score(
        MerchantPool pool,
        EncounterChoiceAdvisor.Input input,
        EncounterChoice choice
    )
    {
        var builds = input.Builds.Select(b => b as ISet<Guid> ?? new HashSet<Guid>(b)).ToArray();
        var hand = (input.BoardItems?.Select(x => x.Template) ?? input.Owned)
            .Where(g => g != Guid.Empty)
            .ToHashSet();
        var memo = new Dictionary<Guid, double>();
        double Share(Guid card)
        {
            if (memo.TryGetValue(card, out var m))
                return m;
            if (builds.Length == 0)
                return memo[card] = 0;
            var own = hand.Where(x => x != card).ToArray();
            var weight = own.ToDictionary(
                x => x,
                x =>
                    builds.Count(b => b.Contains(x)) is var n and > 0
                        ? Math.Log((double)builds.Length / n)
                        : 0
            );
            var near = Enumerable
                .Range(0, builds.Length)
                .Select(k => (k, score: own.Where(builds[k].Contains).Sum(x => weight[x])))
                .OrderByDescending(e => e.score)
                .ThenBy(e => e.k)
                .Take(Nearest);
            return memo[card] = near.Count(e => builds[e.k].Contains(card)) / (double)Nearest;
        }

        var values = choice.Options.Select(o => Value(pool, input, o, Share)).ToArray();
        var scores = values.Select(v => v ?? 0).ToArray();
        if (scores.Length == 0)
            return new Result(values, null, false);
        var best = scores.Max();
        // Nothing to go on (every value 0, e.g. monsters only): no pick, the usual suggestion stays.
        if (best <= 0)
            return new Result(values, null, false);
        var top = Enumerable.Range(0, scores.Length).Where(i => scores[i] == best).ToArray();
        return new Result(values, top[0], top.Length > 1);
    }

    private static double? Value(
        MerchantPool pool,
        EncounterChoiceAdvisor.Input input,
        EncounterOption o,
        Func<Guid, double> share
    )
    {
        if (
            o.Kind == EncounterOptionKind.Shop
            && o.Groups is { } groups
            && input.DayTiers is { } dayTiers
        )
        {
            var offer = new List<(double W, double V)>();
            foreach (
                var c in groups
                    .SelectMany(g => g.Cards)
                    .GroupBy(c => c.TemplateId)
                    .Select(g => g.First())
            )
            foreach (var t in c.Tiers.Where(t => t < 4 && dayTiers[t] > 0))
                if (
                    MerchantOdds.PerSlot(
                        groups,
                        dayTiers,
                        (id, tier) => id == c.TemplateId && tier == t
                    )
                        is { } w
                    && w > 0
                )
                {
                    var price = pool.BuyPrice(c.TemplateId, t);
                    var affordable = input.Gold == null || price == null || price <= input.Gold;
                    offer.Add((w, affordable ? share(c.TemplateId) : 0));
                }
            return offer.Count == 0 ? null : WithReplacement(offer, o.Limit ?? 3);
        }
        if (o.GiftCards is { Count: > 0 } gifts)
        {
            var v = gifts.Select(c => share(c.TemplateId)).ToArray();
            return WithoutReplacement(v, Math.Min(v.Length, o.Limit ?? v.Length));
        }
        if (o.EventItems.Count > 0)
            return Math.Max(0, o.EventItems.Max(c => share(c.TemplateId)));
        return null;
    }

    /// <summary>E[max(0, max of k draws)] with replacement, weights normalised.</summary>
    public static double WithReplacement(IReadOnlyList<(double W, double V)> offer, int k)
    {
        var total = offer.Sum(x => x.W);
        double e = 0,
            below = 0;
        foreach (var level in offer.Select(x => Math.Max(0, x.V)).Distinct().OrderBy(v => v))
        {
            var upTo = offer.Where(x => Math.Max(0, x.V) <= level).Sum(x => x.W) / total;
            e += level * (Math.Pow(upTo, k) - Math.Pow(below, k));
            below = upTo;
        }
        return e;
    }

    /// <summary>E[max(0, max of k cards drawn without replacement, equally likely)].</summary>
    public static double WithoutReplacement(IReadOnlyList<double> values, int k)
    {
        if (k <= 0)
            return 0;
        var v = values.Select(x => Math.Max(0, x)).OrderByDescending(x => x).ToArray();
        var n = v.Length;
        double e = 0;
        // P(the i-th highest is the best drawn) = C(n-1-i, k-1) / C(n, k).
        for (var i = 0; i <= n - k; i++)
            e += v[i] * Choose(n - 1 - i, k - 1) / Choose(n, k);
        return e;
    }

    private static double Choose(int n, int r)
    {
        if (r < 0 || r > n)
            return 0;
        double c = 1;
        for (var i = 1; i <= r; i++)
            c = c * (n - r + i) / i;
        return c;
    }
}
