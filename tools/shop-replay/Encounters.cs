// "encounters" mode: the "where to go" suggestion (EncounterChoiceAdvisor) on every recorded
// encounter choice screen, plus fixed test cases. The player's pick is shown for reference only.
// dotnet run -c Release -- encounters <GameData.db> <decisions folder> <builds.json>
using System.Diagnostics;
using BazaarPlusPlus.Game.ChoiceGuide;
using Newtonsoft.Json.Linq;

static class Encounters
{
    static readonly string[] Types =
    {
        "EventEncounter",
        "CombatEncounter",
        "PvpEncounter",
        "PedestalEncounter",
    };

    static CardEffectTable WithOtherHero(CardEffectTable table)
    {
        table.AllowOtherHero = Environment.GetEnvironmentVariable("BPP_OTHER_HERO") == "1";
        return table;
    }

    static readonly string[] TierNames = { "Bronze", "Silver", "Gold", "Diamond", "Legendary" };

    public static int Run(
        string[] args,
        MerchantPool pool,
        DayHourRow[] rows,
        IReadOnlyDictionary<int, IReadOnlyList<double>> tiers,
        Func<Guid, string> name,
        Func<Guid, string?> describe
    )
    {
        BazaarPlusPlus.Localization.L.Install(
            () => "ko",
            () => BazaarPlusPlus.Localization.BppChineseLocaleMode.Mainland
        );
        var builds = JObject.Parse(File.ReadAllText(args[3]));
        var ids = builds["cards"]!.Values<string>().Select(s => Guid.Parse(s!)).ToArray();
        var library = ((JObject)builds["heroes"]!)
            .Properties()
            .ToDictionary(
                p => p.Name,
                p =>
                    (IReadOnlyList<IReadOnlyCollection<Guid>>)
                        p.Value["builds"]!
                            .Select(b =>
                                (IReadOnlyCollection<Guid>)
                                    b[0]!.Values<int>().Select(i => ids[i]).ToHashSet()
                            )
                            .ToArray()
            );
        IReadOnlyList<IReadOnlyCollection<Guid>> Lib(string hero) =>
            library.GetValueOrDefault(hero == "Hero8" ? "TheDragons" : hero)
            ?? Array.Empty<IReadOnlyCollection<Guid>>();

        // Test case from the user's screen (Vanessa, day 1 hour 0, 15 gold, income 5, no cards).
        var vanessa = new EncounterChoiceAdvisor.Input(
            Lib("Vanessa"),
            Array.Empty<Guid>(),
            "Vanessa",
            1,
            Array.Empty<Guid>(),
            15,
            tiers.GetValueOrDefault(1),
            new[]
            {
                "85db60ee-3619-4e39-bfb2-2f4ac56f172b",
                "e2fc8bd4-b97d-485b-8bb6-5c966d336c4a",
                "1005cb9f-87f3-4087-a695-a54b7315d586",
            }
                .Select(s => new EncounterChoiceAdvisor.Candidate(Guid.Parse(s), null))
                .ToArray()
        )
        {
            Income = 5,
            OwnedTiers = Array.Empty<int>(),
            Rows = rows,
            TomorrowTiers = tiers.GetValueOrDefault(2),
        };
        var v = EncounterChoiceAdvisor.Advise(pool, vanessa);
        Console.WriteLine(
            $"case vanessa-day1: {v.Rule} {v.Kind} basis={v.Basis} next={v.NextAverage:F3}"
        );
        foreach (var line in EncounterChoiceAdvisor.Describe(v, name, describe))
            Console.WriteLine("  " + line);
        foreach (var o in v.Options)
            Console.WriteLine(
                $"  {name(o.Template)}: {o.Kind} chance={o.Chance?.ToString("F3") ?? "-"} reroll={o.RerollChance?.ToString("F3") ?? "-"}({o.RerollsUsed}) cards={o.Cards} wanted={o.Wanted} limit={o.Limit}"
            );

        int screens = 0,
            withUser = 0,
            agree = 0,
            badPick = 0;
        var byRule = new SortedDictionary<string, int>();
        var pickedKind = new SortedDictionary<string, int>();
        var byDay = new SortedDictionary<int, (int Screens, int Picks)>();
        var gaps = new List<double>();
        var times = new List<double>();
        var picks = new List<string>();
        var shopFree = new List<(bool Order, string Now, string Full, string Line)>();
        var silent = new List<SilentScreen>();
        var eventFacts = new List<(string Key, string Name, string Why, bool OldBare)>();
        // BPP_ENCOUNTER_OUTCOMES=<path>: one JSON line per encounter screen for the combat engine (run id: 8 chars).
        var outcomesPath = Environment.GetEnvironmentVariable("BPP_ENCOUNTER_OUTCOMES");
        var outcomes = new List<JObject>();
        JObject? pendingOutcome = null;
        string[]? pendingInstances = null;
        // Size and sell price by tier, from the card data (SellPrice) or StandardPrices.ItemSellPrices.
        var sizeSell = SizeSell(args[1]);
        foreach (
            var file in Directory
                .GetFiles(args[2], "*.jsonl")
                .OrderBy(f => f, StringComparer.Ordinal)
        )
        {
            if (
                file.Contains("795557ca")
                || file.Contains("8d016806")
                || file.Contains("c678065a")
                || file.Contains("81be19e1")
            )
                continue;
            string? hero = null;
            var seen = new HashSet<string>();
            (EncounterChoice Choice, string[] Instances)? last = null;
            foreach (var text in File.ReadLines(file))
            {
                var r = JObject.Parse(text);
                if ((string?)r["command"] == "InitializeRun")
                    hero = (string?)r["args"]?["selectedHero"] ?? hero;
                if (
                    (string?)r["command"] == "SelectEncounter"
                    && silent.Count > 0
                    && silent[^1].Taken == null
                    && silent[^1].File == file
                )
                {
                    var s0 = silent[^1];
                    var at0 = Array.IndexOf(s0.Instances, (string?)r["args"]?["id"]);
                    silent[^1] = s0 with { Taken = at0 >= 0 ? s0.Kinds[at0] : "other" };
                }
                if (
                    (string?)r["command"] == "SelectEncounter"
                    && pendingOutcome != null
                    && pendingInstances != null
                )
                {
                    var took = Array.IndexOf(pendingInstances, (string?)r["args"]?["id"]);
                    pendingOutcome["taken"] = took >= 0 ? took : null;
                    pendingOutcome = null;
                }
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
                var selection = (a["selection"] as JArray ?? new JArray())
                    .OfType<JObject>()
                    .Where(x =>
                        Types.Contains((string?)x["type"])
                        && Guid.TryParse((string?)x["template"], out var g)
                        && g != Guid.Empty
                    )
                    .ToArray();
                if (selection.Length == 0)
                    continue;
                if (
                    !seen.Add(
                        file + "|" + string.Join(",", selection.Select(x => (string?)x["id"]))
                    )
                )
                    continue;
                var items = (a["items"] as JArray ?? new JArray())
                    .OfType<JObject>()
                    .Where(x => (string?)x["type"] == "Item" && (string?)x["owner"] == "Player")
                    .ToArray();
                var owned = items.Select(x => Guid.Parse((string)x["template"]!)).ToArray();
                var skills = (a["skills"] as JArray ?? new JArray())
                    .OfType<JObject>()
                    .Where(x => (string?)x["owner"] == "Player")
                    .Select(x => Guid.Parse((string)x["template"]!))
                    .ToArray();
                var day = (int?)a["day"] ?? 1;
                var input = new EncounterChoiceAdvisor.Input(
                    Lib(hero),
                    owned,
                    hero,
                    day,
                    skills,
                    (int?)a["player"]?["Gold"],
                    tiers.GetValueOrDefault(day),
                    selection
                        .Select(x => new EncounterChoiceAdvisor.Candidate(
                            Guid.Parse((string)x["template"]!),
                            (string?)x["id"]
                        ))
                        .ToArray()
                )
                {
                    Income = (int?)a["player"]?["Income"],
                    // Every player item counts as on the board (the records do not say board or stash).
                    // Board: items in the hand (section Hand) with their recorded numbers; older records without them use data tiers.
                    Effects =
                        Environment.GetEnvironmentVariable("BPP_CARD_EFFECTS")
                            is { Length: > 0 } fxPath
                        && CardEffectTable.Load(fxPath).Table is { } fxTable
                            // BPP_OTHER_HERO=1: compare with other heroes' rows (off in game).
                            ? WithOtherHero(fxTable)
                            : null,
                    BoardCards = items.Any(x => x["attrs"] is JObject)
                        ? items
                            .Where(x => (string?)x["section"] is null or "Hand")
                            .Select(x => new PowerCard(
                                Guid.Parse((string)x["template"]!),
                                Array.IndexOf(TierNames, (string?)x["tier"]),
                                (x["attrs"] as JObject ?? new JObject())
                                    .Properties()
                                    .Where(p =>
                                        p.Value.Type is JTokenType.Integer or JTokenType.Float
                                    )
                                    .ToDictionary(p => p.Name, p => (double)p.Value)
                            ))
                            .ToArray()
                        : null,
                    // Board only (section Hand or unknown), like the game's walk.Board and like BoardCards below.
                    BoardItems = items
                        .Where(x => (string?)x["section"] is null or "Hand")
                        .Select(x =>
                            (
                                Guid.Parse((string)x["template"]!),
                                Array.IndexOf(TierNames, (string?)x["tier"])
                            )
                        )
                        .Where(x => x.Item2 >= 0)
                        .ToArray(),
                    SkillCards = (a["skills"] as JArray ?? new JArray())
                        .OfType<JObject>()
                        .Where(x => (string?)x["owner"] == "Player")
                        .Select(x =>
                            (
                                Guid.Parse((string)x["template"]!),
                                Array.IndexOf(TierNames, (string?)x["tier"])
                            )
                        )
                        .Where(x => x.Item2 >= 0)
                        .ToArray(),
                    PlayerAttributes = (a["player"] as JObject)
                        ?.Properties()
                        .Where(p => p.Value.Type == JTokenType.Integer)
                        .ToDictionary(p => p.Name, p => (int)p.Value),
                    SkillTiers = (a["skills"] as JArray ?? new JArray())
                        .OfType<JObject>()
                        .Where(x => (string?)x["owner"] == "Player")
                        .Select(x => Array.IndexOf(TierNames, (string?)x["tier"]))
                        .Where(t => t >= 0)
                        .ToArray(),
                    OwnedTiers = items
                        .Select(x => Array.IndexOf(TierNames, (string?)x["tier"]))
                        .Where(t => t >= 0)
                        .ToArray(),
                    OwnedCardTiers = items
                        .Select(x =>
                            (
                                Id: Guid.Parse((string)x["template"]!),
                                Tier: Array.IndexOf(TierNames, (string?)x["tier"])
                            )
                        )
                        .Where(x => x.Tier >= 0)
                        .GroupBy(x => x.Id)
                        .ToDictionary(
                            g => g.Key,
                            g => (IReadOnlyCollection<int>)g.Select(x => x.Tier).ToArray()
                        ),
                    Rows = rows,
                    Current = Guid.TryParse((string?)a["encounter"], out var cur) ? cur : null,
                    TomorrowTiers = tiers.GetValueOrDefault(day + 1),
                };
                var clock = Stopwatch.StartNew();
                // BPP_SHARE_PICK=1 or 2: the ten-win share chooser on at that encounter_share_pick level, to check before switching it on.
                var choice = EncounterChoiceAdvisor.Advise(
                    pool,
                    input,
                    Environment.GetEnvironmentVariable("BPP_SHARE_PICK") is "1" or "2"
                        ? ShopRules.Current!.With(
                            "encounter_share_pick",
                            Environment.GetEnvironmentVariable("BPP_SHARE_PICK") == "2" ? 2 : 1
                        )
                        : null
                );
                if (outcomesPath != null)
                {
                    var dayTiers = tiers.GetValueOrDefault(day);
                    JArray Offer(IReadOnlyList<MerchantGroup>? groups)
                    {
                        var list = new JArray();
                        if (groups == null || dayTiers == null)
                            return list;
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
                                    is { } ps
                                && ps > 0
                            )
                                list.Add(
                                    new JObject
                                    {
                                        ["card"] = c.TemplateId.ToString(),
                                        ["tier"] = TierNames[t],
                                        ["per_slot"] = Math.Round(ps, 6),
                                        ["price"] = pool.BuyPrice(c.TemplateId, t),
                                    }
                                );
                        return list;
                    }
                    var line = new JObject
                    {
                        ["run"] = Path.GetFileNameWithoutExtension(file)[..8],
                        ["hero"] = hero,
                        ["day"] = day,
                        ["hour"] = (int?)a["hour"],
                        ["gold"] = (int?)a["player"]?["Gold"],
                        ["player"] = a["player"]?.DeepClone(),
                        ["board"] = new JArray(
                            items.Select(x => new JObject
                            {
                                ["card"] = x["template"],
                                ["tier"] = x["tier"],
                                ["section"] = x["section"],
                                ["socket"] = x["socket"],
                                ["enchant"] = x["enchant"],
                                ["attrs"] = x["attrs"]?.DeepClone(),
                            })
                        ),
                        ["skills"] = new JArray(
                            (a["skills"] as JArray ?? new JArray())
                                .OfType<JObject>()
                                .Where(x => (string?)x["owner"] == "Player")
                                .Select(x => new JObject
                                {
                                    ["card"] = x["template"],
                                    ["tier"] = x["tier"],
                                })
                        ),
                        ["day_tiers"] = dayTiers == null ? null : new JArray(dayTiers),
                        ["candidates"] = new JArray(
                            choice.Options.Select(o => new JObject
                            {
                                ["encounter"] = o.Template.ToString(),
                                ["kind"] = o.Kind.ToString(),
                                ["slots"] = o.Limit,
                                ["offer"] =
                                    o.Kind == EncounterOptionKind.Shop ? Offer(o.Groups) : null,
                                ["free_cards"] =
                                    o.GiftCards == null
                                        ? null
                                        : new JArray(
                                            o.GiftCards.Select(c => new JObject
                                            {
                                                ["card"] = c.TemplateId.ToString(),
                                                ["tiers"] = new JArray(
                                                    c.Tiers.Select(t => TierNames[Math.Min(t, 3)])
                                                ),
                                            })
                                        ),
                                ["event_items"] =
                                    o.EventItems.Count == 0
                                        ? null
                                        : new JArray(
                                            o.EventItems.Select(c => new JObject
                                            {
                                                ["card"] = c.TemplateId.ToString(),
                                                ["tier"] = TierNames[Math.Min(c.Tiers.First(), 3)],
                                            })
                                        ),
                                ["picks"] =
                                    o.Picks.Count == 0
                                        ? null
                                        : new JArray(
                                            o.Picks.Select(p => new JObject
                                            {
                                                ["max_health"] = p.MaxHealth,
                                                ["health_regen"] = p.HealthRegen,
                                                ["experience"] = p.Experience,
                                                ["today_only"] = p.Today,
                                            })
                                        ),
                                ["skill_upgrade"] = o.Upgrades is { } up
                                    ? new JObject
                                    {
                                        ["card_type"] = up.CardType,
                                        ["max_shown"] = up.MaxShown,
                                        ["from_tiers"] = new JArray(up.FromTiers),
                                        ["eligible"] = o.UpgradeEligible,
                                    }
                                    : null,
                                ["gold_reward"] = o.Gold,
                                ["income"] = o.Income,
                                ["experience"] = o.Experience,
                            })
                        ),
                        ["taken"] = null,
                        ["share"] =
                            choice.Share == null
                                ? null
                                : new JArray(
                                    choice.Share.Values.Select(v =>
                                        v == null ? null : (JToken)Math.Round(v.Value, 9)
                                    )
                                ),
                        ["share_pick"] = choice.Share?.Pick,
                        ["share_tied"] = choice.Share?.Tied,
                    };
                    outcomes.Add(line);
                    pendingOutcome = line;
                    pendingInstances = choice
                        .Options.Select(o => o.Instance ?? string.Empty)
                        .ToArray();
                }
                // Event candidates that show only "event": counted with why (stderr summary at the end).
                foreach (
                    var o in choice.Options.Where(o =>
                        o.Kind is EncounterOptionKind.Other or EncounterOptionKind.Economy
                    )
                )
                {
                    var bare =
                        o.Gold == null
                        && o.Income == null
                        && o.MaxHealth == null
                        && !o.Upgrade
                        && !o.Enchant
                        && !o.IncomeLoss
                        && o.EventExperience == null
                        && o.HealthRegen == null
                        && o.ScaledGold == null
                        && o.ScaledIncome == null
                        && o.UnknownAmounts.Count == 0
                        && o.Upgrades == null
                        && o.GivenItemKinds == 0
                        && o.SpawnedItemKinds == 0;
                    var effs = pool.Choices(o.Template);
                    var why =
                        !bare ? "facts"
                        : effs.Count == 0 ? "no effect read (not an event card in the data?)"
                        : effs.Any(p => p.Unread) ? "amount not readable"
                        : effs.SelectMany(p => p.OtherActions).Distinct().OrderBy(x => x).ToArray()
                            is { Length: > 0 } acts
                            ? "other actions: " + string.Join("+", acts)
                        : "no ability";
                    // Before this change only fixed gold, income, max health, upgrade, enchant and income loss were shown.
                    var oldBare =
                        o.Gold == null
                        && o.Income == null
                        && effs.All(p => p.MaxHealth <= 0)
                        && !o.Upgrade
                        && !o.Enchant
                        && !o.IncomeLoss;
                    eventFacts.Add(
                        (
                            Path.GetFileNameWithoutExtension(file)
                                + "|"
                                + day
                                + "|"
                                + (int?)a["hour"]
                                + "|"
                                + o.Template,
                            name(o.Template),
                            why,
                            oldBare
                        )
                    );
                }
                times.Add(clock.Elapsed.TotalMilliseconds);
                screens++;
                byRule[choice.Rule + " " + choice.Kind] =
                    byRule.GetValueOrDefault(choice.Rule + " " + choice.Kind) + 1;
                var d = byDay.GetValueOrDefault(day);
                byDay[day] = (d.Screens + 1, d.Picks + (choice.Pick != null ? 1 : 0));
                var chances = choice
                    .Options.Where(o =>
                        o.Kind is EncounterOptionKind.Shop or EncounterOptionKind.FreeItems
                        && o.Chance != null
                    )
                    .Select(o => o.Chance!.Value)
                    .OrderByDescending(c => c)
                    .ToArray();
                if (chances.Length > 1)
                    gaps.Add(chances[0] - chances[1]);
                // Every screen's line on stderr, for checking a given screen.
                Console.Error.WriteLine(
                    $"{Path.GetFileNameWithoutExtension(file)} d{day} h{(int?)a["hour"]} [{choice.Rule}] "
                        + string.Join(
                            " / ",
                            EncounterChoiceAdvisor.Describe(choice, name, describe)
                        )
                );
                // stderr only: shop vs free item on one screen. The shop chance compared is the first screen
                // (rerolls left out in order mode); "full" uses the rerolls the gold allows instead.
                {
                    var shopOpt = choice
                        .Options.Where(o => o.Kind == EncounterOptionKind.Shop && o.Chance != null)
                        .ToArray();
                    var freeOpt = choice
                        .Options.Where(o =>
                            o.Kind == EncounterOptionKind.FreeItems && o.Chance != null
                        )
                        .ToArray();
                    if (shopOpt.Length > 0 && freeOpt.Length > 0)
                    {
                        var full = choice
                            .Options.Select(o =>
                                o.Kind == EncounterOptionKind.Shop && o.RerollChance != null
                                    ? o with
                                    {
                                        Chance = o.RerollChance,
                                    }
                                    : o
                            )
                            .ToList();
                        int? alt = choice.HideNumbers
                            ? EncounterChoiceAdvisor.Order(full, ShopRules.Current).Pick
                            : choice.Pick;
                        string K(int? i) => i is { } k ? choice.Options[k].Kind.ToString() : "none";
                        string Pct(EncounterOptionKind kind, bool f) =>
                            string.Join(
                                "/",
                                choice
                                    .Options.Where(o => o.Kind == kind && o.Chance != null)
                                    .Select(o =>
                                        $"{(f && o.RerollChance != null ? o.RerollChance : o.Chance):P0}"
                                    )
                            );
                        if (choice.Pick == null)
                            Silent(
                                pool,
                                choice,
                                a,
                                hero,
                                day,
                                skills,
                                owned,
                                file,
                                sizeSell,
                                silent
                            );
                        shopFree.Add(
                            (
                                choice.HideNumbers,
                                K(choice.Pick),
                                K(alt),
                                $"{Path.GetFileNameWithoutExtension(file)} d{day} h{(int?)a["hour"]} gold {(int?)a["player"]?["Gold"]} kinds {choice.OwnedKinds} [{choice.Rule}] shop {Pct(EncounterOptionKind.Shop, false)} (with rerolls {Pct(EncounterOptionKind.Shop, true)}) free {Pct(EncounterOptionKind.FreeItems, false)}: now {K(choice.Pick)}, full {K(alt)}"
                            )
                        );
                    }
                }
                if (choice.Pick is { } p)
                {
                    pickedKind[choice.Options[p].Kind.ToString()] =
                        pickedKind.GetValueOrDefault(choice.Options[p].Kind.ToString()) + 1;
                    if (
                        choice.Options[p].Kind != EncounterOptionKind.Economy
                        && choice.Options[p].Chance is not > 0
                    )
                        badPick++;
                    picks.Add(
                        $"{Path.GetFileNameWithoutExtension(file)} d{day} h{(int?)a["hour"]} 골드 {(int?)a["player"]?["Gold"]} 카드 {choice.OwnedKinds}종 [{choice.Rule}]\n      "
                            + string.Join(
                                "\n      ",
                                EncounterChoiceAdvisor.Describe(choice, name, describe)
                            )
                    );
                }
                last = (choice, selection.Select(x => (string?)x["id"] ?? "").ToArray());
            }
        }
        Console.Error.WriteLine(
            $"shop and free item on one screen: {shopFree.Count} (order mode {shopFree.Count(x => x.Order)}), pick changes with the shop's rerolls counted: {shopFree.Count(x => x.Now != x.Full)}"
        );
        foreach (var g in shopFree.GroupBy(x => x.Now + " -> " + x.Full))
            Console.Error.WriteLine($"  {g.Key}: {g.Count()}");
        foreach (var x in shopFree)
            Console.Error.WriteLine("  " + x.Line);
        {
            var distinct = eventFacts.GroupBy(x => x.Key).Select(g => g.First()).ToList();
            Console.Error.WriteLine(
                $"event candidates (screen x candidate): {distinct.Count}, only \"event\" before {distinct.Count(x => x.OldBare)}, now {distinct.Count(x => x.Why != "facts")}; newly shown: {string.Join(", ", distinct.Where(x => x.OldBare && x.Why == "facts").GroupBy(x => x.Name).Select(g => $"{g.Key} {g.Count()}"))}"
            );
            foreach (
                var g in distinct
                    .Where(x => x.Why != "facts")
                    .GroupBy(x => x.Why)
                    .OrderByDescending(g => g.Count())
            )
                Console.Error.WriteLine(
                    $"  {g.Key}: {g.Count()} ({string.Join(", ", g.Select(x => x.Name).Distinct().Take(6))})"
                );
        }
        if (outcomesPath != null)
            File.WriteAllLines(
                outcomesPath,
                outcomes.Select(o => o.ToString(Newtonsoft.Json.Formatting.None))
            );
        Console.Error.WriteLine($"silent screens: {silent.Count}");
        foreach (var g in silent.GroupBy(x => x.Rule + " " + x.Why).OrderBy(g => g.Key))
            Console.Error.WriteLine(
                $"  {g.Key}: {g.Count()} (gold {string.Join(",", g.Select(x => x.Gold))}; income {string.Join(",", g.Select(x => x.Income))})"
            );
        var dom = silent.Where(x => x.Fail.Count == 0).ToArray();
        Console.Error.WriteLine(
            $"  free can't be worse: {dom.Length}; player took: {string.Join(", ", dom.GroupBy(x => x.Taken ?? "unknown").Select(g => g.Key + " " + g.Count()))}"
        );
        foreach (
            var g in silent
                .Where(x => x.Fail.Count > 0)
                .SelectMany(x => x.Fail)
                .GroupBy(f => f)
                .OrderByDescending(g => g.Count())
        )
            Console.Error.WriteLine($"  not counted, {g.Key}: {g.Count()}");
        foreach (var x in silent)
            Console.Error.WriteLine(
                "  "
                    + x.Line
                    + $" took {x.Taken ?? "unknown"}"
                    + (
                        x.Fail.Count > 0
                            ? " | not counted: " + string.Join("; ", x.Fail)
                            : " | free can't be worse"
                    )
            );
        times.Sort();
        var picked = pickedKind.Values.Sum();
        Console.WriteLine(
            $"screens {screens}, picked {picked} ({(screens == 0 ? 0 : 100.0 * picked / screens):F1}%), item pick with chance 0: {badPick}"
        );
        Console.WriteLine(
            $"picked screens with the player's pick known {withUser}, same {agree} (reference only)"
        );
        foreach (var pair in byRule)
            Console.WriteLine($"  rule {pair.Key}: {pair.Value}");
        foreach (var pair in pickedKind)
            Console.WriteLine($"  picked {pair.Key}: {pair.Value}");
        foreach (var pair in byDay)
            Console.WriteLine(
                $"  day {pair.Key}: screens {pair.Value.Screens}, picks {pair.Value.Picks} ({100.0 * pair.Value.Picks / pair.Value.Screens:F0}%)"
            );
        gaps.Sort();
        Console.WriteLine(
            $"item top-2 gaps: {gaps.Count} screens, under 2pt {gaps.Count(g => g < 0.02)}, under 5pt {gaps.Count(g => g < 0.05)}, under 10pt {gaps.Count(g => g < 0.1)}"
        );
        if (times.Count > 0)
            Console.WriteLine(
                $"advise ms (off main thread): median {times[times.Count / 2]:F2}, max {times[^1]:F2}"
            );
        // Ten picked screens spread over the list: seven item picks, three economy picks.
        IEnumerable<string> Spread(List<string> list, int n) =>
            list.Where((_, i) => i % Math.Max(1, list.Count / n) == 0).Take(n);
        var economyPicks = picks.Where(x => x.Contains("[S36]")).ToList();
        var itemPicks = picks.Where(x => !x.Contains("[S36]")).ToList();
        foreach (
            var s in Spread(itemPicks, 10 - Math.Min(3, economyPicks.Count))
                .Concat(Spread(economyPicks, 3))
        )
            Console.WriteLine("  " + s);
        return 0;
    }

    sealed record SilentScreen(
        string File,
        string Rule,
        string Why,
        int? Gold,
        int? Income,
        List<string> Fail,
        string[] Instances,
        string[] Kinds,
        string Line,
        string? Taken = null
    );

    static string Txt(object? v) =>
        v is byte[] b ? System.Text.Encoding.UTF8.GetString(b) : (string)v!;

    static Dictionary<Guid, (int Size, int[] Sell)> SizeSell(string db)
    {
        var map = new Dictionary<Guid, (int, int[])>();
        using var c = new Microsoft.Data.Sqlite.SqliteConnection(
            new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
            {
                DataSource = db,
                Mode = Microsoft.Data.Sqlite.SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()
        );
        c.Open();
        using var m = c.CreateCommand();
        m.CommandText = "SELECT Data FROM game_modes";
        var std = JObject.Parse(Txt(m.ExecuteScalar()))["StandardPrices"]?["ItemSellPrices"];
        using var q = c.CreateCommand();
        q.CommandText = "SELECT Id, Data FROM cards";
        using var rd = q.ExecuteReader();
        while (rd.Read())
        {
            if (!Guid.TryParse(Txt(rd.GetValue(0)), out var id))
                continue;
            var j = JObject.Parse(Txt(rd.GetValue(1)));
            if ((string?)j["$type"] != "TCardItem")
                continue;
            var size = (string?)j["Size"];
            var sell = new int[4];
            var last = 0;
            for (var t = 0; t < 4; t++)
                sell[t] = last =
                    (int?)j["Tiers"]?[TierNames[t]]?["Attributes"]?["SellPrice"]
                    ?? (int?)std?[size ?? ""]?[TierNames[t]]
                    ?? last;
            map[id] = (
                size switch
                {
                    "Small" => 1,
                    "Medium" => 2,
                    "Large" => 3,
                    _ => 0,
                },
                sell
            );
        }
        return map;
    }

    // One screen with a shop and a free item where nothing was suggested: the reason, and whether the
    // free item cannot be worse than any shop without comparing chances.
    static void Silent(
        MerchantPool pool,
        EncounterChoice choice,
        JObject a,
        string hero,
        int day,
        Guid[] skills,
        Guid[] owned,
        string file,
        Dictionary<Guid, (int Size, int[] Sell)> sizeSell,
        List<SilentScreen> list
    )
    {
        var items = choice
            .Options.Where(o =>
                o.Kind is EncounterOptionKind.Shop or EncounterOptionKind.FreeItems
                && o.Chance != null
            )
            .OrderByDescending(o => o.Chance)
            .ToArray();
        var gold = (int?)a["player"]?["Gold"];
        var best =
            items.Length > 0
                ? (
                    choice.FloorFirstScreen
                        ? items[0].Chance
                        : items[0].RerollChance ?? items[0].Chance
                )
                : null;
        var why =
            choice.Basis == null ? "no basis"
            : items.Length > 0 && best < choice.ItemMinimum ? "all below floor"
            : choice.NextAverage is { } n && items.Length > 0 && items[0].Chance < n
                ? "below next shops"
            : "other";
        var state = new MerchantState(NextShopOdds.HeroNames(hero), day, skills, owned);
        var fail = new List<string>();
        var shops = choice.Options.Where(o => o.Kind == EncounterOptionKind.Shop).ToArray();
        var frees = choice.Options.Where(o => o.Kind == EncounterOptionKind.FreeItems).ToArray();
        // No fitting card affordable in any shop: chance 0 (needs a basis), or no card at all at the gold.
        var noneAffordable = shops.All(o =>
        {
            var groups = pool.Resolve(o.Template, state).Groups;
            return groups
                .SelectMany(g => g.Cards)
                .All(card =>
                    Enumerable
                        .Range(0, 4)
                        .All(t =>
                            pool.BuyPrice(card.TemplateId, t) is not { } p
                            || p > (gold ?? int.MaxValue)
                        )
                );
        });
        var zero = shops.All(o => o.Chance == 0 && (o.RerollChance ?? 0) == 0);
        if (!zero && !noneAffordable)
            fail.Add(
                shops.Any(o => o.Chance == null)
                    ? "shop chance unknown (no basis) and a card is affordable"
                    : "a shop has a fitting card at the gold"
            );
        var xpShop = shops.Select(o => o.Experience).ToArray();
        var xpFree = frees.Select(o => o.Experience).Max();
        if (xpFree == null || xpShop.Any(x => x == null))
            fail.Add("experience unknown");
        else if (xpShop.Any(x => x > xpFree))
            fail.Add("shop gives more experience");
        var freeCards = frees
            .SelectMany(o =>
            {
                var g = pool.Gift(o.Template, state);
                return g.Kind == MerchantPoolKind.Shop
                    ? g.Cards.Select(c => c.TemplateId)
                    : pool.Resolve(o.Template, state)
                        .Groups.SelectMany(x => x.Cards)
                        .Select(c => c.TemplateId);
            })
            .Distinct()
            .ToArray();
        var hand = (a["items"] as JArray ?? new JArray())
            .OfType<JObject>()
            .Where(x => (string?)x["owner"] == "Player" && (string?)x["section"] == "Hand")
            .Sum(x =>
                (string?)x["size"] switch
                {
                    "Small" => 1,
                    "Medium" => 2,
                    "Large" => 3,
                    _ => 0,
                }
            );
        var maxSize = freeCards
            .Select(c => sizeSell.TryGetValue(c, out var v) ? v.Size : 0)
            .DefaultIfEmpty(0)
            .Max();
        var minSell = freeCards
            .Select(c =>
                sizeSell.TryGetValue(c, out var v)
                    ? v.Sell.Where(x => x > 0).DefaultIfEmpty(0).Min()
                    : 0
            )
            .DefaultIfEmpty(0)
            .Min();
        if (freeCards.Length == 0 || freeCards.Any(c => !sizeSell.ContainsKey(c)))
            fail.Add("free card size or price not in data");
        else if (minSell <= 0 && 10 - hand < maxSize)
            fail.Add("no room and not sellable");
        var dayTiers = Enumerable.Range(0, 4).ToArray();
        if (
            shops.Any(o =>
                pool.Resolve(o.Template, state)
                    .Groups.SelectMany(g => g.Cards)
                    .Any(c =>
                        owned.Contains(c.TemplateId)
                        && Enumerable
                            .Range(0, 4)
                            .Any(t => pool.BuyPrice(c.TemplateId, t) is { } p && p <= (gold ?? 0))
                    )
            )
        )
            fail.Add("an owned card the gold can buy (upgrade) can show in a shop (any tier)");
        var shopSkills = shops.Any(o => pool.OffersSkills(o.Template));
        if (shopSkills)
            fail.Add("a shop sells skills");
        var line =
            $"{Path.GetFileNameWithoutExtension(file)} d{day} h{(int?)a["hour"]} gold {gold} income {(int?)a["player"]?["Income"]} [{choice.Rule}] {why}; shops {string.Join("/", shops.Select(o => $"{o.Chance:P0}~{o.RerollChance:P0} xp{o.Experience}"))} free {string.Join("/", frees.Select(o => $"{o.Chance:P0} xp{o.Experience}"))} cards {freeCards.Length} size<= {maxSize} sell>= {minSell} board {hand}/10, nothing affordable {noneAffordable}";
        var sel = choice.Options.Select(o => o.Instance ?? "").ToArray();
        list.Add(
            new SilentScreen(
                file,
                choice.Rule,
                why,
                gold,
                (int?)a["player"]?["Income"],
                fail,
                sel,
                choice.Options.Select(o => o.Kind.ToString()).ToArray(),
                line
            )
        );
    }
}
