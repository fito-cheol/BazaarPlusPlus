// "shops" mode: the shop suggestion (ShopActionAdvisor.Recommend) on every recorded shop, under
// two rule settings, plus the per-merchant odds check (predicted vs actual wanted card).
// dotnet run -c Release -- shops <GameData.db> <decisions folder> <builds.json> [--all]
using System.Globalization;
using BazaarPlusPlus.Game.ChoiceGuide;
using Newtonsoft.Json.Linq;

static class Shops
{
    sealed record Setting(string Name, ShopRules Rules);

    public static int Run(string[] args, MerchantPool pool, DayHourRow[] rows, IReadOnlyDictionary<int, IReadOnlyList<double>> tiers, Func<Guid, string> name)
    {
        var builds = JObject.Parse(File.ReadAllText(args[3]));
        var ids = builds["cards"]!.Values<string>().Select(s => Guid.Parse(s!)).ToArray();
        var library = ((JObject)builds["heroes"]!).Properties().ToDictionary(
            p => p.Name,
            p => (IReadOnlyList<IReadOnlyCollection<Guid>>)p.Value["builds"]!.Select(b => (IReadOnlyCollection<Guid>)b[0]!.Values<int>().Select(i => ids[i]).ToHashSet()).ToArray()
        );
        var table = ShopRules.Current!;
        var settings = new[]
        {
            new Setting("before", table.With("minimum_percent", 10).With("shop_minimum_median_shared", 2).With("hero_mix_weight", 0)),
            new Setting("table", table),
        };
        var kinds = settings.ToDictionary(s => s.Name, _ => new SortedDictionary<string, int>());
        var bins = settings.ToDictionary(s => s.Name, _ => new double[10, 3]);
        var changes = new List<string>();
        var newBuys = new List<string>();
        var times = settings.ToDictionary(s => s.Name, _ => new List<double>());
        var shops = 0;
        var saves = settings.ToDictionary(s => s.Name, _ => 0);
        foreach (var record in Records(args, name))
        {
            {
                shops++;
                var file = (string)record["run"]!;
                var hero = (string)record["hero"]!;
                var h = hero == "Hero8" ? "TheDragons" : hero;
                if (!library.ContainsKey(h))
                    continue;
                var owned = record["owned"]!.Select(x => Guid.Parse((string)x["template"]!)).ToArray();
                var skills = record["skills"]!.Values<string>().Select(x => Guid.Parse(x!)).ToArray();
                var gold = (int?)record["gold"];
                var income = (int?)record["income"] ?? 0;
                var day = (int?)record["day"];
                int? free = (int?)record["board_free"] + (int?)record["stash_free"];
                int? place = (int?)record["board_free"] is { } bf && (int?)record["stash_free"] is { } sf ? Math.Max(bf, sf) : null;
                var shop = (JArray)record["shop"]!;
                var offers = shop.Select(x => new ShopOffer(Guid.Parse((string)x["template"]!), (int?)x["price"], (int?)x["size"] ?? 1)).ToArray();
                var a = record;
                var builds40 = library[h];
                Guid.TryParse((string?)record["encounter"], out var encounter);
                var state = new MerchantState(NextShopOdds.HeroNames(hero!), day ?? 0, skills, owned);
                var results = new Dictionary<string, ShopAction>();
                foreach (var setting in settings)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var action = ShopActionAdvisor.Recommend(builds40, owned, offers, gold, free, null, null, place, day, null, setting.Rules);
                    if (action.Kind is ShopActionKind.Weak or ShopActionKind.NoMatch && action.Similar && gold != null && day != null)
                    {
                        var input = new NextShopOdds.Input(builds40, owned, hero!, day.Value, skills, gold.Value + income, encounter, tiers.Where(t => t.Key == day || t.Key == day + 1).ToDictionary(t => t.Key, t => t.Value));
                        var next = NextShopOdds.Run(pool, rows, input, setting.Rules);
                        action = ShopActionAdvisor.Recommend(builds40, owned, offers, gold, free, null, null, place, day, next?.Average, setting.Rules);
                    }
                    times[setting.Name].Add(clock.Elapsed.TotalMilliseconds);
                    results[setting.Name] = action;
                    var label = action.Kind + "/" + action.Rule;
                    kinds[setting.Name][label] = kinds[setting.Name].GetValueOrDefault(label) + 1;
                    // Odds check at this merchant: predicted chance of a wanted card among the shown slots.
                    if (action.Kind == ShopActionKind.SaveGold || action.Rule is "S16" or "S17")
                        saves[setting.Name]++;
                    if (day != null && tiers.TryGetValue(day.Value, out var dayTiers) && pool.Resolve(encounter, state) is { Kind: MerchantPoolKind.Shop } resolved)
                    {
                        var offered = resolved.Groups.SelectMany(g => g.Cards).Select(c => c.TemplateId).Distinct().ToArray();
                        var wanted = ShopActionAdvisor.Wanted(builds40, owned, offered, setting.Rules);
                        if (ShopActionAdvisor.Fits(builds40, owned, offered, setting.Rules).Basis == BazaarPlusPlus.Game.ChoiceGuide.TenWinFitBasis.Nearest
                            && MerchantOdds.AtLeastOne(resolved.Groups, dayTiers, wanted, shop.Count) is { } predicted)
                        {
                            var bin = Math.Min(9, (int)(predicted * 10));
                            var b = bins[setting.Name];
                            b[bin, 0]++;
                            b[bin, 1] += offers.Any(o => wanted.Contains(o.TemplateId)) ? 1 : 0;
                            b[bin, 2] += predicted;
                        }
                    }
                }
                var before = results["before"];
                var after = results["table"];
                string Show(ShopAction x) =>
                    x.Card is { } c ? $"{x.Kind} {name(c.TemplateId)} {c.Percent}% (hero {x.HeroPercent}%)" : x.Kind.ToString();
                if (Show(before) != Show(after))
                {
                    var where = $"{file} {h} day {day} hour {(int?)a["hour"]} gold {gold}";
                    changes.Add($"{where}: {Show(before)} -> {Show(after)}");
                    if (after.Kind == ShopActionKind.Buy && before.Kind != ShopActionKind.Buy)
                        newBuys.Add($"{where}: {Show(after)} [{after.Rule}]; was {Show(before)}");
                }
            }
        }
        Console.WriteLine($"shops {shops}");
        foreach (var setting in settings)
        {
            var t = times[setting.Name];
            t.Sort();
            Console.WriteLine($"== {setting.Name} (save gold {saves[setting.Name]}): " + string.Join(", ", kinds[setting.Name].Select(p => $"{p.Key} {p.Value}")));
            Console.WriteLine($"   time per shop: median {t[t.Count / 2].ToString("F1", CultureInfo.InvariantCulture)} ms, 95% {t[(int)(t.Count * 0.95)].ToString("F1", CultureInfo.InvariantCulture)} ms, max {t[^1].ToString("F1", CultureInfo.InvariantCulture)} ms");
            var b = bins[setting.Name];
            for (var i = 0; i < 10; i++)
                if (b[i, 0] > 0)
                    Console.WriteLine($"   predicted {i * 10}-{i * 10 + 10}%: shops {b[i, 0]}, predicted {b[i, 2] / b[i, 0]:P0}, actual {b[i, 1] / b[i, 0]:P0}");
        }
        Console.WriteLine($"changed {changes.Count}:");
        foreach (var c in changes)
            Console.WriteLine("  " + c);
        Console.WriteLine($"new buys {newBuys.Count}:");
        foreach (var c in newBuys)
            Console.WriteLine("  " + c);
        return 0;
    }

    // Shops from decision records (a folder of *.jsonl) or from a dump made by --dump (a file).
    // Unknown values stay null: a price or a free slot is never made up. Only card names are kept.
    static IEnumerable<JObject> Records(string[] args, Func<Guid, string> name)
    {
        if (File.Exists(args[2]))
        {
            foreach (var line in File.ReadLines(args[2]))
                yield return JObject.Parse(line);
            yield break;
        }
        var dumpAt = Array.IndexOf(args, "--dump");
        using var dump = dumpAt >= 0 ? new StreamWriter(args[dumpAt + 1]) : null;
        int[] boardSlots = { 4, 4, 6, 8 };
        var seen = new HashSet<string>();
        foreach (var file in Directory.GetFiles(args[2], "*.jsonl").OrderBy(f => f, StringComparer.Ordinal))
        {
            if (!args.Contains("--all") && (file.Contains("795557ca") || file.Contains("8d016806")))
                continue;
            string? hero = null;
            foreach (var text in File.ReadLines(file))
            {
                var r = JObject.Parse(text);
                if ((string?)r["command"] == "InitializeRun")
                    hero = (string?)r["args"]?["selectedHero"] ?? hero;
                if (r["after"] is not JObject a || hero == null)
                    continue;
                var shop = (a["selection"] as JArray ?? new JArray()).OfType<JObject>().Where(x => (string?)x["type"] == "Item" && x["buy"]?.Type == JTokenType.Integer).ToArray();
                if (shop.Length == 0 || a["reroll_cost"] == null || a["reroll_cost"]!.Type == JTokenType.Null)
                    continue;
                var items = (a["items"] as JArray ?? new JArray()).OfType<JObject>().Where(x => (string?)x["type"] == "Item" && (string?)x["owner"] == "Player").ToArray();
                var key = file + "|" + string.Join(",", shop.Select(x => (string?)x["id"])) + "|" + string.Join(",", items.Select(x => (string?)x["id"]).OrderBy(x => x));
                if (!seen.Add(key))
                    continue;
                int? Size(JObject x) => (string?)x["size"] switch { "Small" => 1, "Medium" => 2, "Large" => 3, _ => null };
                var level = (int?)a["player"]?["Level"];
                var sockets = items.Select(x => (string?)x["section"] + "/" + (string?)x["socket"]).ToArray();
                var known = sockets.Length == sockets.Distinct().Count() && items.All(x => Size(x) != null);
                // Board slots by level (1: 4, 2: 6, 3: 8, 4+: 10), as the replay scripts; unknown on overlapping sockets.
                int? boardFree = !known || level == null ? null : (level < 4 ? boardSlots[Math.Max(1, level.Value)] : 10) - items.Where(x => (string?)x["section"] == "Hand").Sum(x => Size(x)!.Value);
                int? stashFree = !known ? null : 10 - items.Where(x => (string?)x["section"] == "Stash").Sum(x => Size(x)!.Value);
                JObject Card(string? template) => new() { ["template"] = template, ["name"] = Guid.TryParse(template, out var g) ? name(g) : null };
                var record = new JObject
                {
                    ["run"] = Path.GetFileNameWithoutExtension(file)[^8..],
                    ["hero"] = hero,
                    ["day"] = a["day"],
                    ["hour"] = a["hour"],
                    ["gold"] = a["player"]?["Gold"],
                    ["income"] = a["player"]?["Income"],
                    ["level"] = level,
                    ["encounter"] = a["encounter"],
                    ["board_free"] = boardFree,
                    ["stash_free"] = stashFree,
                    ["shop"] = new JArray(shop.Select(x => { var c = Card((string?)x["template"]); c["tier"] = x["tier"]; c["price"] = x["buy"]; c["sell"] = x["sell"]; c["size"] = Size(x); return c; })),
                    ["owned"] = new JArray(items.Select(x => Card((string?)x["template"]))),
                    ["skills"] = new JArray((a["skills"] as JArray ?? new JArray()).OfType<JObject>().Where(x => (string?)x["owner"] == "Player").Select(x => (string?)x["template"])),
                };
                dump?.WriteLine(record.ToString(Newtonsoft.Json.Formatting.None));
                yield return record;
            }
        }
    }
}
