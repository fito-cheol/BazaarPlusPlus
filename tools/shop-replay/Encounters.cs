// "encounters" mode: the "where to go" suggestion (EncounterChoiceAdvisor) on every recorded
// encounter choice screen, plus fixed test cases. The player's pick is shown for reference only.
// dotnet run -c Release -- encounters <GameData.db> <decisions folder> <builds.json>
using System.Diagnostics;
using BazaarPlusPlus.Game.ChoiceGuide;
using Newtonsoft.Json.Linq;

static class Encounters
{
    static readonly string[] Types = { "EventEncounter", "CombatEncounter", "PvpEncounter", "PedestalEncounter" };

    public static int Run(string[] args, MerchantPool pool, IReadOnlyDictionary<int, IReadOnlyList<double>> tiers, Func<Guid, string> name)
    {
        BazaarPlusPlus.Localization.L.Install(() => "ko", () => BazaarPlusPlus.Localization.BppChineseLocaleMode.Mainland);
        var builds = JObject.Parse(File.ReadAllText(args[3]));
        var ids = builds["cards"]!.Values<string>().Select(s => Guid.Parse(s!)).ToArray();
        var library = ((JObject)builds["heroes"]!).Properties().ToDictionary(
            p => p.Name,
            p => (IReadOnlyList<IReadOnlyCollection<Guid>>)p.Value["builds"]!.Select(b => (IReadOnlyCollection<Guid>)b[0]!.Values<int>().Select(i => ids[i]).ToHashSet()).ToArray()
        );
        IReadOnlyList<IReadOnlyCollection<Guid>> Lib(string hero) => library.GetValueOrDefault(hero == "Hero8" ? "TheDragons" : hero) ?? Array.Empty<IReadOnlyCollection<Guid>>();

        // Test case from the user's screen (Vanessa, day 1 hour 0, 15 gold, no cards).
        var vanessa = new EncounterChoiceAdvisor.Input(
            Lib("Vanessa"), Array.Empty<Guid>(), "Vanessa", 1, Array.Empty<Guid>(), 15, tiers.GetValueOrDefault(1),
            new[] { "85db60ee-3619-4e39-bfb2-2f4ac56f172b", "e2fc8bd4-b97d-485b-8bb6-5c966d336c4a", "1005cb9f-87f3-4087-a695-a54b7315d586" }
                .Select(s => new EncounterChoiceAdvisor.Candidate(Guid.Parse(s), null)).ToArray()
        );
        var v = EncounterChoiceAdvisor.Advise(pool, vanessa);
        Console.WriteLine("case vanessa-day1: " + v.Rule + " " + v.Kind);
        foreach (var line in EncounterChoiceAdvisor.Describe(v, name))
            Console.WriteLine("  " + line);
        foreach (var o in v.Options)
            Console.WriteLine($"  {name(o.Template)}: {o.Kind} chance={o.Chance?.ToString("F3") ?? "-"} cards={o.Cards} wanted={o.Wanted} limit={o.Limit} xp={o.Experience} reason={o.Reason}");

        int screens = 0, picked = 0, agree = 0, withUser = 0, badPick = 0;
        var byRule = new SortedDictionary<string, int>();
        var byKind = new SortedDictionary<string, int>();
        var times = new List<double>();
        var samples = new List<string>();
        foreach (var file in Directory.GetFiles(args[2], "*.jsonl").OrderBy(f => f, StringComparer.Ordinal))
        {
            if (file.Contains("795557ca") || file.Contains("8d016806") || file.Contains("c678065a"))
                continue;
            string? hero = null;
            var seen = new HashSet<string>();
            (JObject Screen, EncounterChoice Choice, string[] Instances, string Text)? last = null;
            foreach (var text in File.ReadLines(file))
            {
                var r = JObject.Parse(text);
                if ((string?)r["command"] == "InitializeRun")
                    hero = (string?)r["args"]?["selectedHero"] ?? hero;
                if ((string?)r["command"] == "SelectEncounter" && last is { } prev)
                {
                    var id = (string?)r["args"]?["id"];
                    var at = Array.IndexOf(prev.Instances, id);
                    if (at >= 0)
                    {
                        withUser++;
                        if (prev.Choice.Pick == at)
                            agree++;
                    }
                    last = null;
                }
                if (r["after"] is not JObject a || hero == null || (string?)a["state"] != "Choice")
                    continue;
                var selection = (a["selection"] as JArray ?? new JArray()).OfType<JObject>().Where(x => Types.Contains((string?)x["type"])).ToArray();
                if (selection.Length == 0)
                    continue;
                var key = file + "|" + string.Join(",", selection.Select(x => (string?)x["id"]));
                if (!seen.Add(key))
                    continue;
                var owned = (a["items"] as JArray ?? new JArray()).OfType<JObject>().Where(x => (string?)x["type"] == "Item" && (string?)x["owner"] == "Player").Select(x => Guid.Parse((string)x["template"]!)).ToArray();
                var skills = (a["skills"] as JArray ?? new JArray()).OfType<JObject>().Where(x => (string?)x["owner"] == "Player").Select(x => Guid.Parse((string)x["template"]!)).ToArray();
                var day = (int?)a["day"] ?? 1;
                var input = new EncounterChoiceAdvisor.Input(
                    Lib(hero), owned, hero, day, skills, (int?)a["player"]?["Gold"], tiers.GetValueOrDefault(day),
                    selection.Where(x => Guid.TryParse((string?)x["template"], out var g) && g != Guid.Empty).Select(x => new EncounterChoiceAdvisor.Candidate(Guid.Parse((string)x["template"]!), (string?)x["id"])).ToArray()
                );
                var clock = Stopwatch.StartNew();
                var choice = EncounterChoiceAdvisor.Advise(pool, input);
                times.Add(clock.Elapsed.TotalMilliseconds);
                screens++;
                byRule[choice.Rule + " " + choice.Kind] = byRule.GetValueOrDefault(choice.Rule + " " + choice.Kind) + 1;
                foreach (var o in choice.Options)
                    byKind[o.Kind.ToString()] = byKind.GetValueOrDefault(o.Kind.ToString()) + 1;
                if (choice.Pick is { } p)
                {
                    picked++;
                    if (choice.Options[p].Chance is not > 0)
                        badPick++;
                }
                var described = string.Join(" / ", EncounterChoiceAdvisor.Describe(choice, name));
                if (samples.Count < 12)
                    samples.Add($"{Path.GetFileNameWithoutExtension(file)} d{day} gold {(int?)a["player"]?["Gold"]} kinds {choice.OwnedKinds}: {described}");
                last = (a, choice, selection.Select(x => (string?)x["id"] ?? "").ToArray(), described);
            }
        }
        times.Sort();
        Console.WriteLine($"screens {screens}, picked {picked} ({(screens == 0 ? 0 : 100.0 * picked / screens):F1}%), pick with chance 0: {badPick}");
        Console.WriteLine($"player's pick known {withUser}, same as suggestion {agree} (reference only)");
        foreach (var pair in byRule)
            Console.WriteLine($"  rule {pair.Key}: {pair.Value}");
        foreach (var pair in byKind)
            Console.WriteLine($"  candidate {pair.Key}: {pair.Value}");
        if (times.Count > 0)
            Console.WriteLine($"advise ms: median {times[times.Count / 2]:F2}, max {times[^1]:F2}");
        foreach (var s in samples)
            Console.WriteLine("  " + s);
        return 0;
    }
}
