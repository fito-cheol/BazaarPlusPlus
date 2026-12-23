// "encounters" mode: the "where to go" suggestion (EncounterChoiceAdvisor) on every recorded
// encounter choice screen, plus fixed test cases. The player's pick is shown for reference only.
// dotnet run -c Release -- encounters <GameData.db> <decisions folder> <builds.json>
using System.Diagnostics;
using BazaarPlusPlus.Game.ChoiceGuide;
using Newtonsoft.Json.Linq;

static class Encounters
{
    static readonly string[] Types = { "EventEncounter", "CombatEncounter", "PvpEncounter", "PedestalEncounter" };
    static readonly string[] TierNames = { "Bronze", "Silver", "Gold", "Diamond", "Legendary" };

    public static int Run(string[] args, MerchantPool pool, DayHourRow[] rows, IReadOnlyDictionary<int, IReadOnlyList<double>> tiers, Func<Guid, string> name, Func<Guid, string?> describe)
    {
        BazaarPlusPlus.Localization.L.Install(() => "ko", () => BazaarPlusPlus.Localization.BppChineseLocaleMode.Mainland);
        var builds = JObject.Parse(File.ReadAllText(args[3]));
        var ids = builds["cards"]!.Values<string>().Select(s => Guid.Parse(s!)).ToArray();
        var library = ((JObject)builds["heroes"]!).Properties().ToDictionary(
            p => p.Name,
            p => (IReadOnlyList<IReadOnlyCollection<Guid>>)p.Value["builds"]!.Select(b => (IReadOnlyCollection<Guid>)b[0]!.Values<int>().Select(i => ids[i]).ToHashSet()).ToArray()
        );
        IReadOnlyList<IReadOnlyCollection<Guid>> Lib(string hero) => library.GetValueOrDefault(hero == "Hero8" ? "TheDragons" : hero) ?? Array.Empty<IReadOnlyCollection<Guid>>();

        // Test case from the user's screen (Vanessa, day 1 hour 0, 15 gold, income 5, no cards).
        var vanessa = new EncounterChoiceAdvisor.Input(
            Lib("Vanessa"), Array.Empty<Guid>(), "Vanessa", 1, Array.Empty<Guid>(), 15, tiers.GetValueOrDefault(1),
            new[] { "85db60ee-3619-4e39-bfb2-2f4ac56f172b", "e2fc8bd4-b97d-485b-8bb6-5c966d336c4a", "1005cb9f-87f3-4087-a695-a54b7315d586" }
                .Select(s => new EncounterChoiceAdvisor.Candidate(Guid.Parse(s), null)).ToArray()
        )
        {
            Income = 5,
            OwnedTiers = Array.Empty<int>(),
            Rows = rows,
            TomorrowTiers = tiers.GetValueOrDefault(2),
        };
        var v = EncounterChoiceAdvisor.Advise(pool, vanessa);
        Console.WriteLine($"case vanessa-day1: {v.Rule} {v.Kind} basis={v.Basis} next={v.NextAverage:F3}");
        foreach (var line in EncounterChoiceAdvisor.Describe(v, name, describe))
            Console.WriteLine("  " + line);
        foreach (var o in v.Options)
            Console.WriteLine($"  {name(o.Template)}: {o.Kind} chance={o.Chance?.ToString("F3") ?? "-"} reroll={o.RerollChance?.ToString("F3") ?? "-"}({o.RerollsUsed}) cards={o.Cards} wanted={o.Wanted} limit={o.Limit}");

        int screens = 0, withUser = 0, agree = 0, badPick = 0;
        var byRule = new SortedDictionary<string, int>();
        var pickedKind = new SortedDictionary<string, int>();
        var byDay = new SortedDictionary<int, (int Screens, int Picks)>();
        var gaps = new List<double>();
        var times = new List<double>();
        var picks = new List<string>();
        var shopFree = new List<(bool Order, string Now, string Full, string Line)>();
        foreach (var file in Directory.GetFiles(args[2], "*.jsonl").OrderBy(f => f, StringComparer.Ordinal))
        {
            if (file.Contains("795557ca") || file.Contains("8d016806") || file.Contains("c678065a") || file.Contains("81be19e1"))
                continue;
            string? hero = null;
            var seen = new HashSet<string>();
            (EncounterChoice Choice, string[] Instances)? last = null;
            foreach (var text in File.ReadLines(file))
            {
                var r = JObject.Parse(text);
                if ((string?)r["command"] == "InitializeRun")
                    hero = (string?)r["args"]?["selectedHero"] ?? hero;
                if ((string?)r["command"] == "SelectEncounter" && last is { } prev)
                {
                    var at = Array.IndexOf(prev.Instances, (string?)r["args"]?["id"]);
                    if (at >= 0 && prev.Choice.Pick != null)
                    {
                        withUser++;
                        if (prev.Choice.Pick == at)
                            agree++;
                    }
                    last = null;
                }
                if (r["after"] is not JObject a || hero == null || (string?)a["state"] != "Choice")
                    continue;
                var selection = (a["selection"] as JArray ?? new JArray()).OfType<JObject>()
                    .Where(x => Types.Contains((string?)x["type"]) && Guid.TryParse((string?)x["template"], out var g) && g != Guid.Empty)
                    .ToArray();
                if (selection.Length == 0)
                    continue;
                if (!seen.Add(file + "|" + string.Join(",", selection.Select(x => (string?)x["id"]))))
                    continue;
                var items = (a["items"] as JArray ?? new JArray()).OfType<JObject>().Where(x => (string?)x["type"] == "Item" && (string?)x["owner"] == "Player").ToArray();
                var owned = items.Select(x => Guid.Parse((string)x["template"]!)).ToArray();
                var skills = (a["skills"] as JArray ?? new JArray()).OfType<JObject>().Where(x => (string?)x["owner"] == "Player").Select(x => Guid.Parse((string)x["template"]!)).ToArray();
                var day = (int?)a["day"] ?? 1;
                var input = new EncounterChoiceAdvisor.Input(
                    Lib(hero), owned, hero, day, skills, (int?)a["player"]?["Gold"], tiers.GetValueOrDefault(day),
                    selection.Select(x => new EncounterChoiceAdvisor.Candidate(Guid.Parse((string)x["template"]!), (string?)x["id"])).ToArray()
                )
                {
                    Income = (int?)a["player"]?["Income"],
                    OwnedTiers = items.Select(x => Array.IndexOf(TierNames, (string?)x["tier"])).Where(t => t >= 0).ToArray(),
                    Rows = rows,
                    Current = Guid.TryParse((string?)a["encounter"], out var cur) ? cur : null,
                    TomorrowTiers = tiers.GetValueOrDefault(day + 1),
                };
                var clock = Stopwatch.StartNew();
                var choice = EncounterChoiceAdvisor.Advise(pool, input);
                times.Add(clock.Elapsed.TotalMilliseconds);
                screens++;
                byRule[choice.Rule + " " + choice.Kind] = byRule.GetValueOrDefault(choice.Rule + " " + choice.Kind) + 1;
                var d = byDay.GetValueOrDefault(day);
                byDay[day] = (d.Screens + 1, d.Picks + (choice.Pick != null ? 1 : 0));
                var chances = choice.Options.Where(o => o.Kind is EncounterOptionKind.Shop or EncounterOptionKind.FreeItems && o.Chance != null).Select(o => o.Chance!.Value).OrderByDescending(c => c).ToArray();
                if (chances.Length > 1)
                    gaps.Add(chances[0] - chances[1]);
                // Every screen's line on stderr, for checking a given screen.
                Console.Error.WriteLine($"{Path.GetFileNameWithoutExtension(file)} d{day} h{(int?)a["hour"]} [{choice.Rule}] " + string.Join(" / ", EncounterChoiceAdvisor.Describe(choice, name, describe)));
                // stderr only: shop vs free item on one screen. The shop chance compared is the first screen
                // (rerolls left out in order mode); "full" uses the rerolls the gold allows instead.
                {
                    var shopOpt = choice.Options.Where(o => o.Kind == EncounterOptionKind.Shop && o.Chance != null).ToArray();
                    var freeOpt = choice.Options.Where(o => o.Kind == EncounterOptionKind.FreeItems && o.Chance != null).ToArray();
                    if (shopOpt.Length > 0 && freeOpt.Length > 0)
                    {
                        var full = choice.Options.Select(o => o.Kind == EncounterOptionKind.Shop && o.RerollChance != null ? o with { Chance = o.RerollChance } : o).ToList();
                        int? alt = choice.HideNumbers
                            ? EncounterChoiceAdvisor.Order(full, ShopRules.Current).Pick
                            : choice.Pick;
                        string K(int? i) => i is { } k ? choice.Options[k].Kind.ToString() : "none";
                        string Pct(EncounterOptionKind kind, bool f) => string.Join("/", choice.Options.Where(o => o.Kind == kind && o.Chance != null).Select(o => $"{(f && o.RerollChance != null ? o.RerollChance : o.Chance):P0}"));
                        shopFree.Add((choice.HideNumbers, K(choice.Pick), K(alt),
                            $"{Path.GetFileNameWithoutExtension(file)} d{day} h{(int?)a["hour"]} gold {(int?)a["player"]?["Gold"]} kinds {choice.OwnedKinds} [{choice.Rule}] shop {Pct(EncounterOptionKind.Shop, false)} (with rerolls {Pct(EncounterOptionKind.Shop, true)}) free {Pct(EncounterOptionKind.FreeItems, false)}: now {K(choice.Pick)}, full {K(alt)}"));
                    }
                }
                if (choice.Pick is { } p)
                {
                    pickedKind[choice.Options[p].Kind.ToString()] = pickedKind.GetValueOrDefault(choice.Options[p].Kind.ToString()) + 1;
                    if (choice.Options[p].Kind != EncounterOptionKind.Economy && choice.Options[p].Chance is not > 0)
                        badPick++;
                    picks.Add($"{Path.GetFileNameWithoutExtension(file)} d{day} h{(int?)a["hour"]} 골드 {(int?)a["player"]?["Gold"]} 카드 {choice.OwnedKinds}종 [{choice.Rule}]\n      " + string.Join("\n      ", EncounterChoiceAdvisor.Describe(choice, name, describe)));
                }
                last = (choice, selection.Select(x => (string?)x["id"] ?? "").ToArray());
            }
        }
        Console.Error.WriteLine($"shop and free item on one screen: {shopFree.Count} (order mode {shopFree.Count(x => x.Order)}), pick changes with the shop's rerolls counted: {shopFree.Count(x => x.Now != x.Full)}");
        foreach (var g in shopFree.GroupBy(x => x.Now + " -> " + x.Full))
            Console.Error.WriteLine($"  {g.Key}: {g.Count()}");
        foreach (var x in shopFree)
            Console.Error.WriteLine("  " + x.Line);
        times.Sort();
        var picked = pickedKind.Values.Sum();
        Console.WriteLine($"screens {screens}, picked {picked} ({(screens == 0 ? 0 : 100.0 * picked / screens):F1}%), item pick with chance 0: {badPick}");
        Console.WriteLine($"picked screens with the player's pick known {withUser}, same {agree} (reference only)");
        foreach (var pair in byRule)
            Console.WriteLine($"  rule {pair.Key}: {pair.Value}");
        foreach (var pair in pickedKind)
            Console.WriteLine($"  picked {pair.Key}: {pair.Value}");
        foreach (var pair in byDay)
            Console.WriteLine($"  day {pair.Key}: screens {pair.Value.Screens}, picks {pair.Value.Picks} ({100.0 * pair.Value.Picks / pair.Value.Screens:F0}%)");
        gaps.Sort();
        Console.WriteLine($"item top-2 gaps: {gaps.Count} screens, under 2pt {gaps.Count(g => g < 0.02)}, under 5pt {gaps.Count(g => g < 0.05)}, under 10pt {gaps.Count(g => g < 0.1)}");
        if (times.Count > 0)
            Console.WriteLine($"advise ms (off main thread): median {times[times.Count / 2]:F2}, max {times[^1]:F2}");
        // Ten picked screens spread over the list: seven item picks, three economy picks.
        IEnumerable<string> Spread(List<string> list, int n) => list.Where((_, i) => i % Math.Max(1, list.Count / n) == 0).Take(n);
        var economyPicks = picks.Where(x => x.Contains("[S36]")).ToList();
        var itemPicks = picks.Where(x => !x.Contains("[S36]")).ToList();
        foreach (var s in Spread(itemPicks, 10 - Math.Min(3, economyPicks.Count)).Concat(Spread(economyPicks, 3)))
            Console.WriteLine("  " + s);
        return 0;
    }
}
