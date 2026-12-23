// "shops" mode: the shop suggestion (ShopActionAdvisor.Recommend) on every recorded shop, under
// two rule settings, plus the per-merchant odds check (predicted vs actual wanted card).
// dotnet run -c Release -- shops <GameData.db> <decisions folder> <builds.json> [--all]
using System.Globalization;
using BazaarPlusPlus.Game.ChoiceGuide;
using Newtonsoft.Json.Linq;

static class Shops
{
    sealed record Setting(string Name, ShopRules Rules, bool Tiers = false);

    static readonly string[] TierNames = { "Bronze", "Silver", "Gold", "Diamond", "Legendary" };

    // Share of the bought card among the candidates tied at the top (1 = alone at the top).
    static double Top(IReadOnlyList<ShopOffer> offers, Guid paid, Func<ShopOffer, double> score)
    {
        if (offers.Count == 0)
            return 0;
        var best = offers.Max(score);
        var top = offers.Where(o => Math.Abs(score(o) - best) < 1e-9).ToList();
        return top.Any(o => o.TemplateId == paid) ? 1.0 / top.Count : 0;
    }

    static Dictionary<string, double> RankHits(ShopOffer[] offers, Guid paid, IReadOnlyList<IReadOnlyCollection<Guid>> builds, Guid[] owned,
        IReadOnlyDictionary<Guid, IReadOnlyCollection<string>> ownedTiers, Guid[] skills, int? gold, MerchantPool pool)
    {
        var fits = BazaarPlusPlus.Game.ChoiceGuide.TenWinFitAdvisor.Rank(builds, owned, offers.Select(o => o.TemplateId)).Fits.ToDictionary(f => f.TemplateId, f => (double)f.Percent);
        double Pct(ShopOffer o) => fits.GetValueOrDefault(o.TemplateId);
        double TierW(ShopOffer o) => Array.IndexOf(TierNames, o.Tier) + 1 is var t && t > 0 ? t : 1;
        // Merge: same card owned at the same tier, below the top tier.
        bool Merges(ShopOffer o) => o.Tier != null && o.Tier != "Legendary" && ownedTiers.TryGetValue(o.TemplateId, out var ts) && ts.Contains(o.Tier);
        // Tag conditions the card meets: item pairs with owned cards, plus owned skills whose count it raises.
        int Conds(ShopOffer o)
        {
            var with = owned.Append(o.TemplateId).ToArray();
            var pairs = pool.SkillConditions.Pairs(with).Count(p => p.A == o.TemplateId || p.B == o.TemplateId);
            var raised = skills.Count(s => pool.SkillConditions.Of(s) is { Kind: SkillConditionKind.Condition, Partial: false } c && c.Fits.Contains(o.TemplateId));
            return pairs + raised;
        }
        var afford = gold is { } g ? offers.Where(o => o.Price is { } p && p <= g).ToArray() : offers;
        return new Dictionary<string, double>
        {
            ["0 now"] = Top(offers, paid, Pct),
            ["1 tier"] = Top(offers, paid, o => Pct(o) * TierW(o)),
            ["2 merge first"] = Top(offers, paid, o => (Merges(o) ? 1000 : 0) + Pct(o)),
            ["3 conditions"] = Top(offers, paid, o => Conds(o) * 1000 + Pct(o)),
            ["4 affordable"] = Top(afford, paid, Pct),
            ["5 all four"] = Top(afford, paid, o => (Merges(o) ? 1e6 : 0) + Conds(o) * 1000 + Pct(o) * TierW(o)),
            ["random"] = 1.0 / offers.Length,
            ["dearest"] = Top(offers, paid, o => o.Price ?? 0),
            ["3 alone"] = Top(offers, paid, o => Conds(o)),
        };
    }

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
            // The rules before the new score (175c19ce): 10% for any card count, median fallback 2, no hero mix.
            // "before" = the installed rules (8c83ea25): no owned tiers, so no merge. "table" adds the tiers.
            new Setting("before", table, Tiers: false),
            new Setting("table", table, Tiers: true),
        };
        var kinds = settings.ToDictionary(s => s.Name, _ => new SortedDictionary<string, int>());
        var bins = settings.ToDictionary(s => s.Name, _ => new double[10, 3]);
        var changes = new List<string>();
        var newBuys = new List<string>();
        var times = settings.ToDictionary(s => s.Name, _ => new List<double>());
        // Recommend alone (what runs on the main thread in game; the next shops run off it). stderr only.
        var mainMs = new List<double>();
        double? mainMsFirst = null;
        // Hero-wide basis check (cards >= hero_wide_minimum % of all the hero's ten-win builds), every
        // shop and days 1-2 apart; and the shops of the similar-build 20-30% bin. stderr only.
        var heroBins = new double[2, 10, 3];
        // stderr only: an owned card at the same tier (merge) the gold can buy, predicted vs shown.
        var mergeBins = new double[10, 3];
        var mergeShops = 0;
        // Distinct showings: (shop, day, same-tier prediction, card-appears prediction, merge shown, cards shown).
        var mergeShow = new List<(string Shop, string Kind, double? Same, double? Card, bool Hit, string Line)>();
        var bin2030 = new List<string>();
        // Calibration on distinct showings only: the first screen of a shop, and rerolls that bring new
        // cards. Same cards again and screens after a buy are left out. Slots come from the data. stderr only.
        var lastShown = new Dictionary<string, string[]>();
        var showings = new List<(string Shop, string Kind, int Day, double? Hero, bool HeroHit, double? Similar, bool SimilarHit)>();
        var showKinds = new Dictionary<string, int>();
        var slotsDiffer = 0;
        // save_chance check: shops the advisor could not suggest from (next-shops average known), and
        // whether a fitting card showed within the next 3 shops of the run. Counted on every screen
        // (as before) and on first screens only. stderr only.
        var visits = new List<(string Run, string Shop, bool First, double? Average, Guid[] Owned, IReadOnlyList<IReadOnlyCollection<Guid>> Builds, Guid[] Offers)>();
        // Every first screen: next-shops average for all of them, suggested or not, and what the shop showed.
        var firsts = new List<(string Run, string Shop, double? Average, bool Suggested, Guid[] Owned, IReadOnlyList<IReadOnlyCollection<Guid>> Builds, (Guid Id, int? Price)[] Offers, int? Gold)>();
        string[] testRuns = { "795557ca", "8d016806", "c678065a" };
        var goldCheck = new List<string>();
        var dearestByDay = new Dictionary<int, List<int>>();
        // First screens by rule id (S24-S26 after the gold check), and what was bought at that shop on any screen.
        var firstRules = new List<(bool Test, string Shop, string Rule, Guid? Top)>();
        var boughtAt = new Dictionary<string, HashSet<Guid>>();
        // Ranking candidates against the card actually bought (stderr only). Not "right": a reason to drop
        // a candidate that does worse than the current one.
        var rankShops = new HashSet<string>();
        var rankRows = new List<(bool Early, Dictionary<string, double> Hit)>();
        // Three-shop chance study: every screen, plus merchant odds inputs on each shop's first screen.
        var scr = new List<(string Run, string Shop, int Day, (Guid Id, int? Price)[] Offers, int? Gold, int Budget, Guid[] Owned, IReadOnlyList<IReadOnlyCollection<Guid>> Builds,
            double? Avg, bool Save, IReadOnlyList<MerchantGroup>? Groups, IReadOnlyList<double>? Tiers, int Slots)>();
        var rankDays = new List<(int Day, string Shop, double Now, double Random)>();
        // First screens that said "save gold": day, the stated 3-shop chance, what was bought there.
        var saveFirsts = new List<(string Run, string Shop, int Day, double? Chance, string? Bought, string Rule)>();
        int earlyBadgeScreens = 0, earlyLowBadges = 0, earlySimilarScreens = 0;
        string[] sealedRuns = { "795557ca", "8d016806", "c678065a", "81be19e1" };
        var shops = 0;
        var pairs = new SortedDictionary<(string, string), int>();
        var lostBuys = new List<string>();
        var saveList = new List<string>();
        var eligible = 0;
        static bool setting_eligible(ShopAction a) => a.MergePercents.Count > 0;
        // Test input for tools/run-review: AdviceLog-shaped lines from the replayed shops.
        var adviceAt = Array.IndexOf(args, "--advice-out");
        var adviceOut = adviceAt >= 0 ? args[adviceAt + 1] : null;
        if (adviceOut != null)
        {
            // Never clear a folder: it could be the game's real AdviceLog. Refuse one that has lines.
            Directory.CreateDirectory(adviceOut);
            if (Directory.GetFiles(adviceOut, "*.jsonl").Length > 0)
            {
                Console.Error.WriteLine($"--advice-out {adviceOut} already has .jsonl files; give an empty folder");
                return 2;
            }
        }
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
                var ownedTiers = record["owned"]!
                    .Where(x => x["tier"] is { Type: JTokenType.String })
                    .GroupBy(x => Guid.Parse((string)x["template"]!))
                    .ToDictionary(g => g.Key, g => (IReadOnlyCollection<string>)g.Select(x => (string)x["tier"]!).ToArray());
                var skills = record["skills"]!.Values<string>().Select(x => Guid.Parse(x!)).ToArray();
                var gold = (int?)record["gold"];
                var income = (int?)record["income"] ?? 0;
                var day = (int?)record["day"];
                int? free = (int?)record["board_free"] + (int?)record["stash_free"];
                int? place = (int?)record["board_free"] is { } bf && (int?)record["stash_free"] is { } sf ? Math.Max(bf, sf) : null;
                var shop = (JArray)record["shop"]!;
                var offers = shop.Select(x => new ShopOffer(Guid.Parse((string)x["template"]!), (int?)x["price"], (int?)x["size"] ?? 1) { Tier = (string?)x["tier"] }).ToArray();
                var a = record;
                var builds40 = library[h];
                Guid.TryParse((string?)record["encounter"], out var encounter);
                var state = new MerchantState(NextShopOdds.HeroNames(hero!), day ?? 0, skills, owned);
                string? checkedRule = null;
                var results = new Dictionary<string, ShopAction>();
                foreach (var setting in settings)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var action = ShopActionAdvisor.Recommend(builds40, owned, offers, gold, free, null, null, place, day, null, setting.Rules, setting.Tiers ? ownedTiers : null);
                    if (setting.Name == "table")
                    {
                        mainMsFirst ??= clock.Elapsed.TotalMilliseconds;
                        mainMs.Add(clock.Elapsed.TotalMilliseconds);
                    }
                    if (ShopActionAdvisor.NeedsNextShops(action) && gold != null && day != null)
                    {
                        var input = new NextShopOdds.Input(builds40, owned, hero!, day.Value, skills, gold.Value + income, encounter, tiers.Where(t => t.Key == day || t.Key == day + 1).ToDictionary(t => t.Key, t => t.Value)) { Gold = gold };
                        var next = NextShopOdds.Run(pool, rows, input, setting.Rules);
                        action = ShopActionAdvisor.Recommend(builds40, owned, offers, gold, free, null, null, place, day, next?.Average, setting.Rules, setting.Tiers ? ownedTiers : null);
                        // stderr only: the rule with the three-shop chance scaled to what was seen (3-shop study, all anchors:
                        // predicted 15%, seen 32% on first screens, 40% with rerolls). Rules unchanged.
                        if (setting.Name == "table" && next?.Average is { } na && !testRuns.Any(file.StartsWith))
                            foreach (var (tag, k) in new[] { ("x2.1", 0.32 / 0.15), ("x2.7", 0.40 / 0.15) })
                            {
                                var c3 = Math.Min(0.999, ShopActionAdvisor.WithinShops(na, 3) * k);
                                var alt = ShopActionAdvisor.Recommend(builds40, owned, offers, gold, free, null, null, place, day, 1 - Math.Pow(1 - c3, 1.0 / 3), setting.Rules, setting.Tiers ? ownedTiers : null);
                                Console.Error.WriteLine($"CORR\t{tag}\t{file}\t{day}\t{(int?)record["hour"]}\t{encounter}\t{action.Rule}\t{alt.Rule}\t{ShopActionAdvisor.WithinShops(na, 3):F3}\t{c3:F3}");
                            }
                        // stderr only: would the gold check turn this "save gold" into facts? (no reroll state in the dump)
                        if (setting.Name == "table" && next?.MaxWantedPrice is { } dear)
                            (dearestByDay.TryGetValue(day.Value, out var dl) ? dl : dearestByDay[day.Value] = new List<int>()).Add(dear);
                        if (setting.Name == "table" && action.Kind == ShopActionKind.SaveGold)
                        {
                            var checkedAction = ShopActionAdvisor.GoldCheck(action, next, gold, setting.Rules);
                            checkedRule = checkedAction.Rule;
                            goldCheck.Add($"{(testRuns.Any(file.StartsWith) ? "test" : "main")}\t{file}\td{day}\th{(int?)record["hour"]}\tgold {gold}\t{action.Rule}\tavg {next?.Average:P0}\tgold now {next?.GoldNow:P0}\tany gold {next?.AnyGold:P0}\tdearest {next?.MaxWantedPrice}\t-> {checkedAction.Kind}/{checkedAction.Rule}");
                        }
                    }
                    times[setting.Name].Add(clock.Elapsed.TotalMilliseconds);
                    results[setting.Name] = action;
                    if (setting.Name == "table" && adviceOut != null)
                    {
                        WriteAdvice(adviceOut, record, action, clock.Elapsed.TotalMilliseconds, offers, builds40, owned, setting.Rules);
                        // The overlay text too, for before/after comparisons (stderr only, not in the advice file).
                        BazaarPlusPlus.Localization.L.Install(() => "ko", () => BazaarPlusPlus.Localization.BppChineseLocaleMode.Mainland);
                        // Merge facts: every mergeable card the gold covers, why it is not S27 (stderr only).
                        foreach (var mo in action.MergeOffers)
                        {
                            var all = ShopActionAdvisor.Merges(builds40, owned, offers, ownedTiers, setting.Rules).FirstOrDefault(x => x.Offer.TemplateId == mo.TemplateId);
                            var why = all == null ? "not in similar ten-win builds (no fit)"
                                : all.Passes ? "passes"
                                : all.Threshold == null ? $"no threshold for this card count (fit {all.Fit.Percent}%, hero {all.HeroPercent}%)"
                                : all.Fit.Percent < all.Threshold ? $"fit {all.Fit.Percent}% below threshold {all.Threshold}%"
                                : all.Fit.Percent < all.HeroPercent ? $"fit {all.Fit.Percent}% below hero {all.HeroPercent}%"
                                : "basis not similar builds";
                            Console.Error.WriteLine($"MERGEWHY\t{file}\t{day}\t{(int?)record["hour"]}\t{action.Rule}\t{action.Kind}\t{mo.TemplateId}\t{name(mo.TemplateId)}\t{mo.Tier}\t{mo.NextTier}\t{gold}\t{record["bought"]}\t{why}");
                        }
                        Console.Error.WriteLine($"SHOPTEXT {file} d{day} h{(int?)record["hour"]} {action.Kind} {action.Rule} {action.Card?.TemplateId} :: " + string.Join(" / ", ShopActionAdvisor.Describe(action, name)));
                    }
                    if (setting.Name == "table" && action.Kind == ShopActionKind.SaveGold)
                        saveList.Add($"| {file} | {day} | {(int?)record["hour"]} | {action.Rule} | {action.NextShops:P0} | {action.SaveChanceValue:P0} |");
                    var label = action.Kind + "/" + action.Rule;
                    kinds[setting.Name][label] = kinds[setting.Name].GetValueOrDefault(label) + 1;
                    // Odds check at this merchant: predicted chance of a wanted card among the shown slots.
                    if (action.Kind == ShopActionKind.SaveGold || action.Rule is "S16" or "S17" or "S24" or "S25" or "S26")
                        saves[setting.Name]++;
                    if (day != null && tiers.TryGetValue(day.Value, out var dayTiers) && pool.Resolve(encounter, state) is { Kind: MerchantPoolKind.Shop } resolved)
                    {
                        if (setting.Name == "table" && gold is { } wallet)
                        {
                            bool Merge(Guid id, int tier) => tier < 3 && ownedTiers.TryGetValue(id, out var have) && have.Contains(TierNames[tier]) && pool.BuyPrice(id, tier) is { } price && price <= wallet;
                            if (MerchantOdds.AtLeastOne(resolved.Groups, dayTiers, Merge, shop.Count) is { } mp)
                            {
                                mergeShops++;
                                var mb = Math.Min(9, (int)(mp * 10));
                                mergeBins[mb, 0]++;
                                mergeBins[mb, 1] += offers.Any(o => o.Tier is { } t && Array.IndexOf(TierNames, t) < 3 && ownedTiers.TryGetValue(o.TemplateId, out var have) && have.Contains(t) && o.Price <= wallet) ? 1 : 0;
                                mergeBins[mb, 2] += mp;
                            }
                        }
                        if (setting.Name == "table")
                        {
                            var all = resolved.Groups.SelectMany(g => g.Cards).Select(c => c.TemplateId).Distinct().Where(id => !owned.Contains(id)).ToArray();
                            var heroWanted = BazaarPlusPlus.Game.ChoiceGuide.TenWinFitAdvisor.Rank(builds40, Array.Empty<Guid>(), all).Fits.Where(f => f.Percent >= 5).Select(f => f.TemplateId).ToHashSet();
                            if (MerchantOdds.AtLeastOne(resolved.Groups, dayTiers, (id, _) => heroWanted.Contains(id), shop.Count) is { } heroPredicted)
                            {
                                var hb = Math.Min(9, (int)(heroPredicted * 10));
                                foreach (var row in day <= 2 ? new[] { 0, 1 } : new[] { 0 })
                                {
                                    heroBins[row, hb, 0]++;
                                    heroBins[row, hb, 1] += offers.Any(o => heroWanted.Contains(o.TemplateId)) ? 1 : 0;
                                    heroBins[row, hb, 2] += heroPredicted;
                                }
                            }
                        }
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
                            if (setting.Name == "table" && bin == 2)
                                bin2030.Add($"{file} d{day} h{(int?)record["hour"]} merchant {name(encounter)} shop {string.Join(",", offers.Select(o => name(o.TemplateId)))} wanted shown {offers.Count(o => wanted.Contains(o.TemplateId))} predicted {predicted:P0}");
                        }
                    }
                }
                {
                    var shopKey = $"{file}|{day}|{(int?)record["hour"]}|{encounter}";
                    var shownIds = offers.Select(o => o.TemplateId.ToString()).OrderBy(x => x, StringComparer.Ordinal).ToArray();
                    string kind;
                    if (Guid.TryParse((string?)record["bought"], out var boughtId))
                        (boughtAt.TryGetValue(shopKey, out var bs) ? bs : boughtAt[shopKey] = new HashSet<Guid>()).Add(boughtId);
                    if (Guid.TryParse((string?)record["bought"], out var paid) && day != null && !sealedRuns.Any(file.StartsWith)
                        && offers.Length > 1 && offers.Any(o => o.TemplateId == paid) && rankShops.Add(shopKey))
                    {
                        rankRows.Add((day <= 3, RankHits(offers, paid, builds40, owned, ownedTiers, skills, gold, pool)));
                        rankDays.Add((day ?? 0, $"{file}|{day}|{(int?)record["hour"]}|{encounter}", rankRows[^1].Hit["0 now"], rankRows[^1].Hit["random"]));
                    }
                    if (!lastShown.ContainsKey(shopKey))
                        firstRules.Add((testRuns.Any(file.StartsWith), shopKey, checkedRule ?? results["table"].Rule ?? "?", results["table"].Card?.TemplateId));
                    if (!lastShown.TryGetValue(shopKey, out var prev))
                        kind = "first";
                    else if (prev.SequenceEqual(shownIds))
                        kind = "same";
                    else
                    {
                        var left = prev.ToList();
                        kind = shownIds.All(left.Remove) ? "after_buy" : "new_cards";
                    }
                    lastShown[shopKey] = shownIds;
                    showKinds[kind] = showKinds.GetValueOrDefault(kind) + 1;
                    if (kind is "first" or "new_cards" && day != null && tiers.TryGetValue(day.Value, out var dt)
                        && pool.Resolve(encounter, state) is { Kind: MerchantPoolKind.Shop } rs)
                    {
                        var slots = Math.Max(1, pool.Encounter(encounter)?.Limit ?? 3);
                        if (slots != offers.Length)
                            slotsDiffer++;
                        var all = rs.Groups.SelectMany(g => g.Cards).Select(c => c.TemplateId).Distinct().Where(id => !owned.Contains(id)).ToArray();
                        var heroWanted = BazaarPlusPlus.Game.ChoiceGuide.TenWinFitAdvisor.Rank(builds40, Array.Empty<Guid>(), all).Fits.Where(f => f.Percent >= 5).Select(f => f.TemplateId).ToHashSet();
                        var hp = MerchantOdds.AtLeastOne(rs.Groups, dt, (id, _) => heroWanted.Contains(id), slots);
                        var rules = settings.First(x => x.Name == "table").Rules;
                        var offered = rs.Groups.SelectMany(g => g.Cards).Select(c => c.TemplateId).Distinct().ToArray();
                        var wanted = ShopActionAdvisor.Wanted(builds40, owned, offered, rules);
                        double? sp = wanted.Count > 0 ? MerchantOdds.AtLeastOne(rs.Groups, dt, wanted, slots) : null;
                        if (gold is { } g2)
                        {
                            bool SameTier(Guid id, int tier) => tier < 3 && ownedTiers.TryGetValue(id, out var have) && have.Contains(TierNames[tier]) && pool.BuyPrice(id, tier) is { } pr && pr <= g2;
                            // The game shows an owned card at the owned tier (records: every owned card shown was at its owned tier).
                            bool CardAppears(Guid id, int _) => ownedTiers.TryGetValue(id, out var have) && have.Select(t => Array.IndexOf(TierNames, t)).Any(t => t >= 0 && t < 3 && pool.BuyPrice(id, t) is { } pr && pr <= g2);
                            var hit = offers.Any(o => o.Tier is { } t && Array.IndexOf(TierNames, t) < 3 && ownedTiers.TryGetValue(o.TemplateId, out var have) && have.Contains(t) && o.Price <= g2);
                            mergeShow.Add((shopKey, kind, MerchantOdds.AtLeastOne(rs.Groups, dt, SameTier, slots), MerchantOdds.AtLeastOne(rs.Groups, dt, CardAppears, slots), hit,
                                $"{file} d{day} h{(int?)record["hour"]} {name(encounter)} {kind}"));
                        }
                        showings.Add((shopKey, kind, day.Value, hp, offers.Any(o => heroWanted.Contains(o.TemplateId)), sp, offers.Any(o => wanted.Contains(o.TemplateId))));
                    }
                }
                {
                    var t = results["table"];
                    var visitKey = $"{file}|{day}|{(int?)record["hour"]}|{encounter}";
                    var firstOfShop = !visits.Any(v => v.Shop == visitKey);
                    if (!firstOfShop && !testRuns.Any(file.StartsWith))
                        scr.Add((file, visitKey, day ?? 0, offers.Select(o => (o.TemplateId, o.Price)).ToArray(), gold, (gold ?? 0) + income, owned, builds40, null, false, null, null, 0));
                    if (firstOfShop && !testRuns.Any(file.StartsWith))
                    {
                        double? avg = null;
                        if (gold != null && day != null)
                        {
                            var nextInput = new NextShopOdds.Input(builds40, owned, hero!, day.Value, skills, gold.Value + income, encounter, tiers.Where(x => x.Key == day || x.Key == day + 1).ToDictionary(x => x.Key, x => x.Value));
                            avg = NextShopOdds.Run(pool, rows, nextInput, settings.First(x => x.Name == "table").Rules)?.Average;
                        }
                        {
                            var rsx = pool.Resolve(encounter, state);
                            var tx = day is { } dd && tiers.TryGetValue(dd, out var tt) ? tt : null;
                            scr.Add((file, visitKey, day ?? 0, offers.Select(o => (o.TemplateId, o.Price)).ToArray(), gold, (gold ?? 0) + income, owned, builds40, avg, t.Kind == ShopActionKind.SaveGold,
                                rsx is { Kind: MerchantPoolKind.Shop } ? rsx.Groups : null, tx, Math.Max(1, pool.Encounter(encounter)?.Limit ?? 3)));
                        }
                        if (t.Kind == ShopActionKind.SaveGold)
                            saveFirsts.Add((file, visitKey, day ?? 0, t.SaveChanceValue, Guid.TryParse((string?)record["bought"], out var bg) ? name(bg) : null, t.Rule ?? "?"));
                        if (day <= 3 && t.Similar)
                        {
                            earlySimilarScreens++;
                            var low = offers.Where(o => !owned.Contains(o.TemplateId)).Count(o => t.MergePercents.ContainsKey(o.TemplateId) ? false
                                : BazaarPlusPlus.Game.ChoiceGuide.TenWinFitAdvisor.Rank(builds40, owned, new[] { o.TemplateId }).Fits[0].Percent < 20);
                            if (low > 0) { earlyBadgeScreens++; earlyLowBadges += low; }
                        }
                        firsts.Add((file, visitKey, avg, t.Kind is ShopActionKind.Buy or ShopActionKind.Merge, owned, builds40, offers.Select(o => (o.TemplateId, o.Price)).ToArray(), gold));
                    }
                    visits.Add((file, visitKey, !visits.Any(v => v.Shop == visitKey), t.Kind != ShopActionKind.Buy ? t.NextShops : null, owned, builds40, offers.Select(o => o.TemplateId).ToArray()));
                }
                var before = results["before"];
                var after = results["table"];
                // The earlier rules had no separate "hero-wide favourite" reason: it was "below threshold".
                string KindOf(ShopAction x, bool earlier) => x.Kind.ToString();
                string Show(ShopAction x, bool earlier) =>
                    (x.Card is { } c ? $"{KindOf(x, earlier)} {name(c.TemplateId)} {c.Percent}% (hero {x.HeroPercent}%)" : KindOf(x, earlier))
                    + (x.MergeCard is { } m && x.Kind != ShopActionKind.Merge && x.Kind != ShopActionKind.MergeShortGold ? $" + merge note {name(m.Offer.TemplateId)} {m.Fit.Percent}%" : "");
                if (setting_eligible(results["table"]))
                    eligible++;
                var bought = Guid.TryParse((string?)record["bought"], out var pickedId) ? pickedId : (Guid?)null;
                var kindsPair = (KindOf(before, true), KindOf(after, false));
                pairs[kindsPair] = pairs.GetValueOrDefault(kindsPair) + 1;
                if (Show(before, true) != Show(after, false))
                {
                    string Row(ShopAction x, bool earlier) =>
                        $"| {file} | {day} | {(int?)a["hour"]} | {after.OwnedKinds} | {KindOf(x, earlier)} | {(x.Card is { } c ? name(c.TemplateId) : "")} | {(x.Card is { } c2 ? c2.Percent + "%" : "")} | {(x.Card != null ? x.HeroPercent + "%" : "")} | {(x.Card is { } c3 && bought == c3.TemplateId ? "Y" : bought == null ? "-" : "N")} | {(bought is { } bid ? name(bid) : "-")} |";
                    changes.Add($"| {file} | {day} | {(int?)a["hour"]} | {after.OwnedKinds} | {Show(before, true)} | {Show(after, false)} [{after.Rule}] | {(bought is { } bid ? name(bid) : "-")} |");
                    if (after.Kind == ShopActionKind.Buy && before.Kind != ShopActionKind.Buy)
                        newBuys.Add(Row(after, false));
                    if (before.Kind == ShopActionKind.Buy && after.Kind != ShopActionKind.Buy)
                        lostBuys.Add(Row(before, true) + $" {KindOf(after, false)} [{after.Rule}] |");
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
            if (mainMs.Count > 0)
            {
                mainMs.Sort();
                Console.Error.WriteLine($"main-thread Recommend ms: median {mainMs[mainMs.Count / 2]:F1}, 95% {mainMs[(int)(mainMs.Count * 0.95)]:F1}, max {mainMs[^1]:F1}, first {mainMsFirst:F1}");
                mainMs.Clear();
            }
            if (setting.Name == "table")
            {
                for (var row = 0; row < 2; row++)
                {
                    Console.Error.WriteLine(row == 0 ? "hero-wide basis, every shop:" : "hero-wide basis, days 1-2:");
                    for (var i = 0; i < 10; i++)
                        if (heroBins[row, i, 0] > 0)
                        {
                            var n = heroBins[row, i, 0];
                            var k = heroBins[row, i, 1];
                            var mean = heroBins[row, i, 2] / n;
                            var (lo, hi) = (Wilson(k, n), 1 - Wilson(n - k, n));
                            Console.Error.WriteLine($"   {i * 10}-{i * 10 + 10}%: shops {n}, predicted {mean:P0}, actual {k / n:P0} (95% {lo:P0}-{hi:P0}){(n >= 20 ? (mean >= lo && mean <= hi ? " in" : " OUT") : "")}");
                        }
                }
                Console.Error.WriteLine($"merge (owned card, same tier, gold can buy), {mergeShops} shops:");
                for (var i = 0; i < 10; i++)
                    if (mergeBins[i, 0] > 0)
                    {
                        var n = mergeBins[i, 0];
                        var k = mergeBins[i, 1];
                        var mean = mergeBins[i, 2] / n;
                        var (lo, hi) = (Wilson(k, n), 1 - Wilson(n - k, n));
                        Console.Error.WriteLine($"   {i * 10}-{i * 10 + 10}%: shops {n}, predicted {mean:P1}, actual {k / n:P1} (95% {lo:P0}-{hi:P0}){(n >= 20 ? (mean >= lo && mean <= hi ? " in" : " OUT") : "")}");
                    }
                foreach (var (label, pick) in new (string, Func<(string Shop, string Kind, double? Same, double? Card, bool Hit, string Line), double?>)[] { ("same tier", x => x.Same), ("card appears", x => x.Card) })
                {
                    Console.Error.WriteLine($"merge, distinct showings, {label} (95% by resampling shops):");
                    double[] me = { 0, 0.1, 0.2, 0.3, 0.4, 0.5, 1.0001 };
                    for (var i = 0; i < me.Length - 1; i++)
                    {
                        var rowsIn = mergeShow.Where(x => pick(x) is { } p && p >= me[i] && p < me[i + 1]).ToList();
                        if (rowsIn.Count == 0)
                            continue;
                        var byShop = rowsIn.GroupBy(x => x.Shop).Select(g => (n: g.Count(), k: g.Count(x => x.Hit))).ToArray();
                        var rng = new Random(7);
                        var draws = new List<double>();
                        for (var d = 0; d < 4000; d++)
                        {
                            double n = 0, k = 0;
                            for (var j = 0; j < byShop.Length; j++)
                            {
                                var g = byShop[rng.Next(byShop.Length)];
                                n += g.n;
                                k += g.k;
                            }
                            draws.Add(k / n);
                        }
                        draws.Sort();
                        var mean = rowsIn.Average(x => pick(x)!.Value);
                        var actual = rowsIn.Count(x => x.Hit) / (double)rowsIn.Count;
                        Console.Error.WriteLine($"   {me[i] * 100:F0}-{Math.Min(100, me[i + 1] * 100):F0}%: showings {rowsIn.Count}, shops {byShop.Length}, predicted {mean:P1}, actual {actual:P1} (95% {draws[100]:P0}-{draws[3899]:P0}) {(mean >= draws[100] && mean <= draws[3899] ? "in" : "OUT")}");
                        if (me[i] >= 0.4 && label == "same tier")
                            foreach (var x in rowsIn)
                                Console.Error.WriteLine($"      {x.Line} predicted {pick(x):P0} shown {x.Hit}");
                    }
                }
                Console.Error.WriteLine("showings: " + string.Join(", ", showKinds.Select(k => $"{k.Key} {k.Value}")) + $"; data slots differ from shown cards on {slotsDiffer} of {showings.Count} distinct showings");
                double[] edges = { 0, 0.2, 0.4, 0.6, 1.0001 };
                foreach (var (label, pick) in new (string, Func<(string Shop, string Kind, int Day, double? Hero, bool HeroHit, double? Similar, bool SimilarHit), (double?, bool)>)[]
                    { ("hero-wide", x => (x.Hero, x.HeroHit)), ("similar-build", x => (x.Similar, x.SimilarHit)) })
                    foreach (var (dayLabel, keep) in new (string, Func<int, bool>)[] { ("all days", _ => true), ("days 1-2", d => d <= 2) })
                    {
                        Console.Error.WriteLine($"{label}, distinct showings, {dayLabel} (95% by resampling shops):");
                        for (var i = 0; i < 4; i++)
                        {
                            var rowsIn = showings.Where(x => keep(x.Day)).Select(x => (x.Shop, v: pick(x))).Where(x => x.v.Item1 is { } p && p >= edges[i] && p < edges[i + 1]).ToList();
                            if (rowsIn.Count == 0)
                                continue;
                            var byShop = rowsIn.GroupBy(x => x.Shop).Select(g => (n: g.Count(), k: g.Count(x => x.v.Item2), p: g.Sum(x => x.v.Item1!.Value))).ToArray();
                            var rng = new Random(7);
                            var diffs = new List<double>();
                            for (var draw = 0; draw < 4000; draw++)
                            {
                                double n = 0, k = 0;
                                for (var j = 0; j < byShop.Length; j++)
                                {
                                    var g = byShop[rng.Next(byShop.Length)];
                                    n += g.n;
                                    k += g.k;
                                }
                                diffs.Add(k / n);
                            }
                            diffs.Sort();
                            var nn = rowsIn.Count;
                            var mean = rowsIn.Average(x => x.v.Item1!.Value);
                            var actual = rowsIn.Count(x => x.v.Item2) / (double)nn;
                            var (lo, hi) = (diffs[100], diffs[3899]);
                            Console.Error.WriteLine($"   {edges[i] * 100:F0}-{Math.Min(100, edges[i + 1] * 100):F0}%: showings {nn}, shops {byShop.Length}, predicted {mean:P0}, actual {actual:P0} (95% {lo:P0}-{hi:P0}) {(mean >= lo && mean <= hi ? "in" : "OUT")}");
                        }
                    }
                var rulesTable = settings.First(x => x.Name == "table").Rules;
                foreach (var (label, firstOnly) in new[] { ("every screen (as before)", false), ("first screens only", true) })
                {
                    var list = visits.Where(v => !firstOnly || v.First).ToList();
                    int hiN = 0, hiK = 0, loN = 0, loK = 0;
                    for (var i = 0; i < list.Count; i++)
                    {
                        if (list[i].Average is not { } avg)
                            continue;
                        // The next 3 shops of the same run (other shop keys), their first screens.
                        var later = list.Skip(i + 1).Where(v => v.Run == list[i].Run && v.Shop != list[i].Shop && v.First).Take(3).ToList();
                        if (later.Count < 3)
                            continue;
                        var hit = later.Any(v => ShopActionAdvisor.Wanted(list[i].Builds, list[i].Owned, v.Offers, rulesTable).Count > 0);
                        if (avg >= 0.10) { hiN++; hiK += hit ? 1 : 0; } else { loN++; loK += hit ? 1 : 0; }
                    }
                    Console.Error.WriteLine($"save_chance check, {label}: average >= 10%: {hiK} of {hiN} saw a fitting card within 3 shops; below 10%: {loK} of {loN}");
                }
                {
                    // Predicted 1-(1-avg)^3 against a buyable fitting card on the next 3 first screens.
                    var rowsOut = new List<(string Run, double Pred, bool Hit, bool Suggested)>();
                    int noAvg = 0, tooFew = 0;
                    for (var i = 0; i < firsts.Count; i++)
                    {
                        var f = firsts[i];
                        if (f.Average is not { } avg) { noAvg++; continue; }
                        var later = firsts.Skip(i + 1).Where(v => v.Run == f.Run).Take(3).ToList();
                        if (later.Count < 3) { tooFew++; continue; }
                        var hit = later.Any(v =>
                        {
                            var w = ShopActionAdvisor.Wanted(f.Builds, f.Owned, v.Offers.Select(o => o.Id), rulesTable);
                            return v.Offers.Any(o => w.Contains(o.Id) && (o.Price == null || v.Gold == null || o.Price <= v.Gold));
                        });
                        rowsOut.Add((f.Run, 1 - Math.Pow(1 - avg, 3), hit, f.Suggested));
                    }
                    Console.Error.WriteLine($"save_chance, first screens {firsts.Count} (test runs out): no average {noAvg}, fewer than 3 later shops {tooFew}, counted {rowsOut.Count}");
                    double[] cut = { 0, 0.27, 0.5, 1.0001 };
                    foreach (var (group, keep) in new (string, Func<bool, bool>)[] { ("all", _ => true), ("suggested", x => x), ("not suggested", x => !x) })
                        for (var i = 0; i < 3; i++)
                        {
                            var g = rowsOut.Where(x => keep(x.Suggested) && x.Pred >= cut[i] && x.Pred < cut[i + 1]).ToList();
                            if (g.Count == 0) continue;
                            var byRun = g.GroupBy(x => x.Run).Select(x => (n: x.Count(), k: x.Count(y => y.Hit))).ToArray();
                            var rng = new Random(7);
                            var draws = new List<double>();
                            for (var d = 0; d < 4000; d++)
                            {
                                double n = 0, k = 0;
                                for (var j = 0; j < byRun.Length; j++) { var q = byRun[rng.Next(byRun.Length)]; n += q.n; k += q.k; }
                                draws.Add(k / n);
                            }
                            draws.Sort();
                            var mean = g.Average(x => x.Pred);
                            var actual = g.Count(x => x.Hit) / (double)g.Count;
                            Console.Error.WriteLine($"   {group} {cut[i]:0.00}-{Math.Min(1, cut[i + 1]):0.00}: shops {g.Count}, runs {byRun.Length}, predicted {mean:P0}, actual {actual:P0} (95% {draws[100]:P0}-{draws[3899]:P0})");
                        }
                }
                foreach (var (label, pick) in new (string, Func<bool, bool>)[] { ("all days", _ => true), ("days 1-3", e => e), ("day 4+", e => !e) })
                {
                    var rowsIn = rankRows.Where(x => pick(x.Early)).ToList();
                    if (rowsIn.Count == 0)
                        continue;
                    Console.Error.WriteLine($"bought card ranked first, {label}, {rowsIn.Count} shops (first screen with a buy, sealed runs out):");
                    var rnd = new Random(7);
                    foreach (var k in rowsIn[0].Hit.Keys)
                    {
                        var hits = rowsIn.Select(x => x.Hit[k]).ToArray();
                        var diffs = rowsIn.Select(x => x.Hit[k] - x.Hit["0 now"]).ToArray();
                        var boot = Enumerable.Range(0, 4000).Select(_ => Enumerable.Range(0, diffs.Length).Average(_ => diffs[rnd.Next(diffs.Length)])).OrderBy(x => x).ToArray();
                        Console.Error.WriteLine($"  {k,-16} {hits.Sum(),5:F1} ({hits.Average():P0})  vs now {diffs.Average():+0%;-0%;0%} (95% {boot[100]:+0%;-0%;0%} to {boot[3899]:+0%;-0%;0%})");
                    }
                }
                {
                    Console.Error.WriteLine("bought card ranked first by day band (same 49 shops; 95% by resampling shops):");
                    foreach (var (label, keep) in new (string, Func<int, bool>)[] { ("days 1-3", d => d <= 3), ("days 4-7", d => d >= 4 && d <= 7), ("days 8+", d => d >= 8) })
                    {
                        var rowsIn = rankDays.Where(x => keep(x.Day)).ToList();
                        if (rowsIn.Count == 0)
                            continue;
                        var rnd = new Random(7);
                        (double, double) Ci(Func<(int Day, string Shop, double Now, double Random), double> f)
                        {
                            var b = Enumerable.Range(0, 4000).Select(_ => Enumerable.Range(0, rowsIn.Count).Average(_ => f(rowsIn[rnd.Next(rowsIn.Count)]))).OrderBy(x => x).ToArray();
                            return (b[100], b[3899]);
                        }
                        var (nl, nh) = Ci(x => x.Now);
                        var (rl, rh) = Ci(x => x.Random);
                        Console.Error.WriteLine($"  {label}: shops {rowsIn.Count}, now {rowsIn.Average(x => x.Now):P0} (95% {nl:P0}-{nh:P0}), random {rowsIn.Average(x => x.Random):P0} (95% {rl:P0}-{rh:P0})");
                    }
                    Console.Error.WriteLine($"save gold first screens: {saveFirsts.Count}");
                    foreach (var x in saveFirsts)
                    {
                        var i = firsts.FindIndex(f => f.Shop == x.Shop);
                        string seen = "fewer than 3 later shops";
                        if (i >= 0)
                        {
                            var f = firsts[i];
                            var later = firsts.Skip(i + 1).Where(v => v.Run == f.Run).Take(3).ToList();
                            if (later.Count == 3)
                                seen = later.Any(v =>
                                {
                                    var w = ShopActionAdvisor.Wanted(f.Builds, f.Owned, v.Offers.Select(o => o.Id), rulesTable);
                                    return v.Offers.Any(o => w.Contains(o.Id) && (o.Price == null || v.Gold == null || o.Price <= v.Gold));
                                }) ? "fitting card seen" : "none seen";
                        }
                        Console.Error.WriteLine($"SAVEG\t{x.Run}\t{x.Day}\t{x.Rule}\t{x.Chance:F3}\t{x.Bought}\t{seen}");
                    }
                    {
                        // Each anchor: a shop's first screen with a predicted average; the next 3 other shops of the run.
                        // One change at a time against the base (later first screens, anchor's wanted list, anchor's gold + income).
                        var firstsS = scr.Where(x => x.Slots > 0).ToList();
                        var screensOf = scr.GroupBy(x => x.Shop).ToDictionary(g => g.Key, g => g.ToList());
                        foreach (var (label, keepA) in new (string, Func<int, bool>)[] { ("save gold anchors", i => firstsS[i].Save), ("save gold, day 4+", i => firstsS[i].Save && firstsS[i].Day >= 4), ("all anchors", _ => true), ("all, day 4+", i => firstsS[i].Day >= 4) })
                        {
                            var rowsC = new List<(double Pred, bool Base, bool Reroll, bool Gold, bool Owned, double? Select, string Run)>();
                            for (var i = 0; i < firstsS.Count; i++)
                            {
                                var a = firstsS[i];
                                if (a.Avg is not { } avg || !keepA(i))
                                    continue;
                                var later = firstsS.Skip(i + 1).Where(v => v.Run == a.Run).Take(3).ToList();
                                if (later.Count < 3)
                                    continue;
                                bool Hit(IEnumerable<(Guid Id, int? Price)> offs, IReadOnlyList<IReadOnlyCollection<Guid>> b, Guid[] own, int limit)
                                {
                                    var list = offs.ToList();
                                    var w = ShopActionAdvisor.Wanted(b, own, list.Select(o => o.Id), rulesTable);
                                    return list.Any(o => w.Contains(o.Id) && (o.Price == null || o.Price <= limit));
                                }
                                var baseHit = later.Any(v => Hit(v.Offers, a.Builds, a.Owned, a.Budget));
                                var reroll = later.Any(v => screensOf[v.Shop].Any(sc => Hit(sc.Offers, a.Builds, a.Owned, a.Budget)));
                                var goldHit = later.Any(v => Hit(v.Offers, a.Builds, a.Owned, v.Gold ?? a.Budget));
                                var ownHit = later.Any(v => Hit(v.Offers, v.Builds, v.Owned, a.Budget));
                                // Selection: the anchor's wanted list at the merchants actually visited, against the average merchant.
                                double? sel = null;
                                if (later.All(v => v.Groups != null && v.Tiers != null))
                                {
                                    var offered = later.SelectMany(v => v.Groups!.SelectMany(g => g.Cards).Select(c => c.TemplateId)).Distinct().ToArray();
                                    var w = ShopActionAdvisor.Wanted(a.Builds, a.Owned, offered, rulesTable);
                                    var miss = 1.0;
                                    foreach (var v in later)
                                        miss *= 1 - (MerchantOdds.AtLeastOne(v.Groups!, v.Tiers!, (id, t) => w.Contains(id) && (pool.BuyPrice(id, t) is not { } p || p <= a.Budget), v.Slots) ?? 0);
                                    sel = 1 - miss;
                                }
                                rowsC.Add((ShopActionAdvisor.WithinShops(avg, 3), baseHit, reroll, goldHit, ownHit, sel, a.Run));
                            }
                            if (rowsC.Count == 0)
                                continue;
                            var rnd = new Random(7);
                            string Ci(Func<(double Pred, bool Base, bool Reroll, bool Gold, bool Owned, double? Select, string Run), double> f, List<(double Pred, bool Base, bool Reroll, bool Gold, bool Owned, double? Select, string Run)> rs)
                            {
                                var b = Enumerable.Range(0, 4000).Select(_ => Enumerable.Range(0, rs.Count).Average(_ => f(rs[rnd.Next(rs.Count)]))).OrderBy(x => x).ToArray();
                                return $"{rs.Average(f):P0} (95% {b[100]:P0}-{b[3899]:P0})";
                            }
                            var withSel = rowsC.Where(x => x.Select != null).ToList();
                            Console.Error.WriteLine($"3-shop study, {label}: shops {rowsC.Count}, runs {rowsC.Select(x => x.Run).Distinct().Count()}; predicted {Ci(x => x.Pred, rowsC)}");
                            Console.Error.WriteLine($"   actual base {Ci(x => x.Base ? 1 : 0, rowsC)}; +rerolls {Ci(x => x.Reroll ? 1 : 0, rowsC)}; later gold {Ci(x => x.Gold ? 1 : 0, rowsC)}; later owned cards {Ci(x => x.Owned ? 1 : 0, rowsC)}");
                            if (withSel.Count > 0)
                                Console.Error.WriteLine($"   chosen merchants ({withSel.Count} shops): predicted at the merchants visited {Ci(x => x.Select!.Value, withSel)} vs average-merchant {Ci(x => x.Pred, withSel)}, actual base {Ci(x => x.Base ? 1 : 0, withSel)}");
                        }
                    }
                    Console.Error.WriteLine($"days 1-3 first screens with similar-build badges: {earlySimilarScreens}, with a new-card badge below 20%: {earlyBadgeScreens} ({earlyLowBadges} badges)");
                }
                foreach (var test in new[] { false, true })
                {
                    var list = firstRules.Where(f => f.Test == test).ToList();
                    Console.Error.WriteLine($"first screens by rule ({(test ? "test runs" : "main runs")}, {list.Count}): " + string.Join(", ", list.GroupBy(f => f.Rule).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")));
                    foreach (var rule in new[] { "S20", "S21", "S09" })
                    {
                        var at = list.Where(f => f.Rule == rule && f.Top != null).ToList();
                        Console.Error.WriteLine($"  {rule} top pick bought at that shop: {at.Count(f => boughtAt.TryGetValue(f.Shop, out var b) && b.Contains(f.Top!.Value))} of {at.Count}, anything bought {list.Count(f => f.Rule == rule && boughtAt.ContainsKey(f.Shop))} of {list.Count(f => f.Rule == rule)}");
                    }
                }
                // Dearest wanted card the next shops can show, by day, over the shops where it was worked out.
                Console.Error.WriteLine("dearest wanted price by day: " + string.Join(", ", Enumerable.Range(1, 10).Select(d =>
                    dearestByDay.TryGetValue(d, out var v) ? $"d{d} {v.Min()}-{v.Max()} ({v.Count})" : $"d{d} none")));
                Console.Error.WriteLine($"gold check on save-gold shops ({goldCheck.Count}):");
                foreach (var line in goldCheck)
                    Console.Error.WriteLine("   " + line);
                Console.Error.WriteLine("similar-build 20-30% shops:");
                foreach (var line in bin2030)
                    Console.Error.WriteLine("   " + line);
            }
            var b = bins[setting.Name];
            for (var i = 0; i < 10; i++)
                if (b[i, 0] > 0)
                    Console.WriteLine($"   predicted {i * 10}-{i * 10 + 10}%: shops {b[i, 0]}, predicted {b[i, 2] / b[i, 0]:P0}, actual {b[i, 1] / b[i, 0]:P0}, actual 95% lower {Wilson(b[i, 1], b[i, 0]):P0}");
        }
        var report = new System.Text.StringBuilder();
        report.AppendLine("# before → table: 바뀐 상점 추천 (설정 이름은 Shops.cs settings)");
        report.AppendLine();
        report.AppendLine($"같은 카드·같은 등급(Bronze~Gold)을 가진 상점 카드가 있는 상점 {eligible}곳.");
        report.AppendLine($"상점 {shops}곳, 바뀐 곳 {changes.Count}곳. 「산 카드」는 사용자가 그 상점에서 실제로 산 카드(참고 값, 정답 아님).");
        report.AppendLine();
        report.AppendLine("## 종류별 전 → 후");
        report.AppendLine();
        report.AppendLine("| 전 | 후 | 상점 |");
        report.AppendLine("|---|---|---|");
        foreach (var p in pairs.Where(p => p.Key.Item1 != p.Key.Item2 || true))
            report.AppendLine($"| {p.Key.Item1} | {p.Key.Item2} | {p.Value} |");
        void Table(string title, IEnumerable<string> lines, string head)
        {
            report.AppendLine();
            report.AppendLine(title);
            report.AppendLine();
            report.AppendLine(head);
            report.AppendLine("|" + string.Concat(Enumerable.Repeat("---|", head.Count(ch => ch == '|') - 1)));
            foreach (var line in lines)
                report.AppendLine(line);
        }
        const string buyHead = "| 판 | 날 | 시 | 가진 카드 종류 | 추천 | 카드 | 비슷한 빌드 | 영웅 전체 | 산 카드와 같음 | 산 카드 |";
        Table($"## 새로 생긴 사기 {newBuys.Count}곳", newBuys, buyHead);
        Table($"## 사라진 사기 {lostBuys.Count}곳 (마지막 칸: 새 추천)", lostBuys, buyHead + " 새 추천 |");
        Table($"## 표 규칙의 돈 모으기 {saveList.Count}곳", saveList, "| 판 | 날 | 시 | 규칙 | 다음 상점 평균 | 앞으로 3곳 안 확률 |");
        Table($"## 바뀐 추천 전부 {changes.Count}곳", changes, "| 판 | 날 | 시 | 가진 카드 종류 | 전 | 후 [규칙] | 산 카드 |");
        var outAt = Array.IndexOf(args, "--out");
        if (outAt >= 0)
            File.WriteAllText(args[outAt + 1], report.ToString());
        else
            Console.WriteLine(report.ToString());
        return 0;
    }

    // One AdviceLog line (ShopFitBadges.Advise fields) for a replayed shop. Marked test_input:
    // made from a decision record, not written by the game. t = seq seconds.
    static void WriteAdvice(string folder, JObject record, ShopAction action, double ms, ShopOffer[] offers, IReadOnlyList<IReadOnlyCollection<Guid>> builds, Guid[] owned, ShopRules? rules)
    {
        var fits = ShopActionAdvisor.Fits(builds, owned, offers.Select(o => o.TemplateId).ToArray(), rules);
        var percent = fits.Fits.ToDictionary(f => f.TemplateId, f => f.Percent);
        var line = new JObject
        {
            ["t"] = ((long?)record["seq"] ?? 0) * 1000,
            ["run_id"] = record["run"],
            ["test_input"] = true,
            ["kind"] = action.Kind.ToString(),
            ["rule"] = action.Rule,
            ["percent_basis"] = fits.Basis.ToString(),
            ["card"] = action.Card?.TemplateId.ToString(),
            ["card_percent"] = action.Card?.Percent,
            ["hero_percent"] = action.HeroPercent,
            ["threshold_percent"] = action.Threshold,
            ["owned_kinds"] = action.OwnedKinds,
            ["similar"] = action.Similar,
            ["samples"] = action.SampleCount,
            ["next_shops"] = action.NextShops is { } avg
                ? new JObject { ["average"] = avg, ["save_shops"] = ShopActionAdvisor.SaveShops, ["within_save_shops"] = ShopActionAdvisor.WithinShops(avg, ShopActionAdvisor.SaveShops) }
                : null,
            ["shop"] = new JArray(record["shop"]!.Select(x => new JObject
            {
                ["instance"] = x["id"],
                ["template"] = x["template"],
                ["tier"] = x["tier"],
                ["price"] = x["price"],
                ["percent"] = Guid.TryParse((string?)x["template"], out var id) && percent.TryGetValue(id, out var p) ? p : null,
            })),
            ["owned"] = new JArray(owned.Select(id => id.ToString())),
            ["hero"] = record["hero"],
            ["day"] = record["day"],
            ["hour"] = record["hour"],
            ["encounter"] = record["encounter"],
            ["gold"] = record["gold"],
            ["income"] = record["income"],
            ["read_ms"] = Math.Round(ms, 2),
        };
        File.AppendAllText(Path.Combine(folder, (string)record["run"]! + ".jsonl"), line.ToString(Newtonsoft.Json.Formatting.None) + "\n");
    }

    // Wilson score interval, lower end (95%).
    static double Wilson(double hits, double n)
    {
        const double z = 1.96;
        var p = hits / n;
        return (p + z * z / (2 * n) - z * Math.Sqrt(p * (1 - p) / n + z * z / (4 * n * n))) / (1 + z * z / n);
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
            if (!args.Contains("--all") && (file.Contains("795557ca") || file.Contains("8d016806") || file.Contains("c678065a") || file.Contains("81be19e1")))
                continue;
            string? hero = null;
            var buffer = new List<JObject>();
            JObject? last = null;
            foreach (var text in File.ReadLines(file))
            {
                var r = JObject.Parse(text);
                if ((string?)r["command"] == "InitializeRun")
                    hero = (string?)r["args"]?["selectedHero"] ?? hero;
                // The player's actual pick in the shop just before (reference only, not "right").
                if ((string?)r["command"] == "SelectItem" && last != null)
                {
                    var picked = r["args"]?.ToString(Newtonsoft.Json.Formatting.None) ?? "";
                    var hit = last["shop"]!.FirstOrDefault(x => (string?)x["id"] is { Length: > 0 } id && picked.Contains(id));
                    if (hit != null && (last["bought"] == null || last["bought"]!.Type == JTokenType.Null))
                        last["bought"] = hit["template"];
                }
                if ((string?)r["command"] != "SelectItem")
                    last = null;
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
                    ["seq"] = r["seq"],
                    ["gold"] = a["player"]?["Gold"],
                    ["income"] = a["player"]?["Income"],
                    ["level"] = level,
                    ["encounter"] = a["encounter"],
                    ["board_free"] = boardFree,
                    ["stash_free"] = stashFree,
                    ["shop"] = new JArray(shop.Select(x => { var c = Card((string?)x["template"]); c["id"] = x["id"]; c["tier"] = x["tier"]; c["price"] = x["buy"]; c["sell"] = x["sell"]; c["size"] = Size(x); return c; })),
                    ["owned"] = new JArray(items.Select(x => { var c = Card((string?)x["template"]); c["tier"] = x["tier"]; return c; })),
                    ["skills"] = new JArray((a["skills"] as JArray ?? new JArray()).OfType<JObject>().Where(x => (string?)x["owner"] == "Player").Select(x => (string?)x["template"])),
                };
                record["bought"] = null;
                buffer.Add(record);
                last = record;
            }
            foreach (var record in buffer)
            {
                dump?.WriteLine(record.ToString(Newtonsoft.Json.Formatting.None));
                yield return record;
            }
        }
    }
}
