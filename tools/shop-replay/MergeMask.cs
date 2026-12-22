// Held-out test for the "merge an owned card" suggestion, with the mod's own ranking.
// dotnet run -c Release -- merge-mask <builds.json> [first seed] [last seed] [group|near|self]
//
// For each hero: hold one ten-win build out; the player "owns" some of its cards plus decoys (hero
// cards not in that build, hero-wide share within ±2 points of a build card); 35-75% of the owned
// cards come from the build. For every owned card c: rank c against the closest builds found with
// the other owned cards (ShopActionAdvisor.Fits, i.e. TenWinFitAdvisor.Rank), and apply the buy rule
// used for new cards (BuyThreshold by the other owned kinds, at least the hero-wide share).
// Passing card = suggested merge. Reports how many passing cards stay in the held-out build.
// Default "group": the held-out build's whole linked group (builds joined at Jaccard >= 0.6, as in
// the new-card test weights_eval.py) is left out, so near copies of it cannot lift the score.
// "near": only builds >= 0.6 like it; "self": the build alone. Cards of one build are counted
// separately, so the 95% range may be narrower than the truth.
using System.Globalization;
using BazaarPlusPlus.Game.ChoiceGuide;
using Newtonsoft.Json.Linq;

static class MergeMask
{
    public static int Run(string[] args)
    {
        var builds = JObject.Parse(File.ReadAllText(args[1]));
        var ids = builds["cards"]!.Values<string>().Select(s => Guid.Parse(s!)).ToArray();
        var library = ((JObject)builds["heroes"]!).Properties().ToDictionary(
            p => p.Name,
            p => p.Value["builds"]!.Select(b => (IReadOnlyCollection<Guid>)b[0]!.Values<int>().Select(i => ids[i]).ToHashSet()).ToArray()
        );
        var first = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 201;
        var last = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 208;
        // band → (evaluated real, evaluated decoy, passed real, passed decoy)
        var bands = new SortedDictionary<string, int[]>();
        void Add(string band, bool real, bool passed)
        {
            foreach (var key in new[] { band, "all" })
            {
                var c = bands.TryGetValue(key, out var v) ? v : bands[key] = new int[4];
                c[real ? 0 : 1]++;
                if (passed)
                    c[real ? 2 : 3]++;
            }
        }
        var mode = args.Length > 4 ? args[4] : "group";
        long removed = 0, trials = 0;
        var gid = library.ToDictionary(p => p.Key, p => Groups(p.Value));
        for (var seed = first; seed <= last; seed++)
        {
            var rnd = new Random(seed);
            foreach (var (hero, all) in library)
            {
                var share = all.SelectMany(b => b).GroupBy(c => c).ToDictionary(g => g.Key, g => (double)g.Count() / all.Length);
                var pool = share.Keys.OrderBy(c => c).ToArray();
                for (var trial = 0; trial < 40; trial++)
                {
                    var j = rnd.Next(all.Length);
                    var target = all[j];
                    var others = Exclude(all, j, mode, gid[hero]);
                    removed += all.Length - 1 - others.Length; trials++;
                    var total = rnd.Next(4, 13);
                    var realCount = Math.Clamp((int)Math.Round(total * (0.35 + 0.40 * rnd.NextDouble())), 1, target.Count);
                    var real = target.OrderBy(_ => rnd.Next()).Take(realCount).ToList();
                    var owned = new HashSet<Guid>(real);
                    var decoys = new List<Guid>();
                    for (var d = 0; d < total - realCount; d++)
                    {
                        var like = real[rnd.Next(real.Count)];
                        var cands = pool.Where(c => !target.Contains(c) && !owned.Contains(c) && Math.Abs(share[c] - share[like]) <= 0.02).ToArray();
                        if (cands.Length == 0)
                            continue;
                        var pick = cands[rnd.Next(cands.Length)];
                        owned.Add(pick);
                        decoys.Add(pick);
                    }
                    foreach (var c in owned)
                    {
                        var rest = owned.Where(x => x != c).ToArray();
                        var fits = ShopActionAdvisor.Fits(others, rest, new[] { c });
                        var threshold = ShopActionAdvisor.BuyThreshold(others, rest);
                        var kinds = ShopActionAdvisor.OwnedKinds(others, rest);
                        var band = kinds <= 1 ? "0-1" : kinds == 2 ? "2" : kinds <= 4 ? "3-4" : kinds <= 7 ? "5-7" : "8+";
                        var fit = fits.Fits.FirstOrDefault(f => f.TemplateId == c);
                        var heroPercent = (int)Math.Round(others.Count(b => b.Contains(c)) * 100.0 / others.Length);
                        var passed = fits.Basis == TenWinFitBasis.Nearest && threshold is { } t && fit != null && fit.Percent >= t && fit.Percent >= heroPercent;
                        Add(band, target.Contains(c), passed);
                    }
                }
            }
        }
        Console.WriteLine($"mode {mode}, near builds removed per trial {(double)removed / trials:F1}");
        Console.WriteLine($"seeds {first}-{last}, 8 heroes x 40 held-out builds per seed, owned 4-12 cards with 35-75% from the build");
        Console.WriteLine("| 다른 가진 카드 종류 | 평가 카드(남는/섞인) | 무작위 적중(남는 비율) | 기준 넘은 카드 | 그중 남는 카드 | 95% 범위 | 섞인 카드 중 기준 넘음 | 통과 |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        foreach (var key in new[] { "0-1", "2", "3-4", "5-7", "8+", "all" })
        {
            if (!bands.TryGetValue(key, out var c))
                continue;
            var passed = c[2] + c[3];
            var (lo, hi) = Wilson(c[2], passed);
            var decoyRate = c[1] == 0 ? double.NaN : (double)c[3] / c[1];
            var ok = passed > 0 && lo >= 0.70 && decoyRate <= 0.12;
            Console.WriteLine(
                $"| {key} | {c[0]}/{c[1]} | {(double)c[0] / (c[0] + c[1]):P1} | {passed} | {(passed == 0 ? "-" : ((double)c[2] / passed).ToString("P1", CultureInfo.InvariantCulture))} | {(passed == 0 ? "-" : $"{lo:P1}~{hi:P1}")} | {decoyRate:P1} | {(ok ? "Y" : "N")} |"
            );
        }
        return 0;
    }

    static double Jac(IReadOnlyCollection<Guid> a, IReadOnlyCollection<Guid> b)
    {
        var n = a.Count(b.Contains);
        return (double)n / (a.Count + b.Count - n);
    }
    static IReadOnlyCollection<Guid>[] Exclude(IReadOnlyCollection<Guid>[] all, int j, string mode, int[] g) =>
        mode == "self" ? all.Where((_, i) => i != j).ToArray()
        : mode == "near" ? all.Where((b, i) => i != j && Jac(b, all[j]) < 0.6).ToArray()
        : all.Where((_, i) => g[i] != g[j]).ToArray();
    static int[] Groups(IReadOnlyCollection<Guid>[] all)
    {
        var p = Enumerable.Range(0, all.Length).ToArray();
        int Find(int i) { while (p[i] != i) i = p[i] = p[p[i]]; return i; }
        for (var a = 0; a < all.Length; a++)
            for (var b = a + 1; b < all.Length; b++)
                if (Jac(all[a], all[b]) >= 0.6) p[Find(a)] = Find(b);
        return Enumerable.Range(0, all.Length).Select(Find).ToArray();
    }

    static (double, double) Wilson(int hits, int n)
    {
        if (n == 0)
            return (double.NaN, double.NaN);
        const double z = 1.96;
        var p = (double)hits / n;
        var d = 1 + z * z / n;
        var c = (p + z * z / (2 * n)) / d;
        var m = z * Math.Sqrt(p * (1 - p) / n + z * z / (4.0 * n * n)) / d;
        return (c - m, c + m);
    }
}
