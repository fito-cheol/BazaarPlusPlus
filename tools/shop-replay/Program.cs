// Shop replay: the mod's real Core code (MerchantPool, NextShopOdds, ShopActionAdvisor) on the game
// data file and recorded shop inputs. Game data and records stay outside the repo.
//
// dotnet run -c Release -- <GameData.db> <cases.json> <lib.json> [--mod-names]
// dotnet run -c Release -- merge-mask <builds.json> [seeds 201..208]  (see MergeMask.cs)
// dotnet run -c Release -- shops <GameData.db> <decisions folder> <builds.json> [--all]  (see Shops.cs)
// dotnet run -c Release -- encounters <GameData.db> <decisions folder> <builds.json>  (see Encounters.cs)
//   cases.json: [{ "h": hero as the mod names it, "hero": hero as card data names it, "day", "skills",
//                  "own", "money", "nx": [average, ...] or null (expected, optional) }]
//   lib.json:   { hero: [[card ids of one ten-win build], ...] }
//   --mod-names: pass "h" (what the mod passes, e.g. TheDragons) instead of "hero".
using System.Diagnostics;
using BazaarPlusPlus.Game.ChoiceGuide;
using Microsoft.Data.Sqlite;
using Newtonsoft.Json.Linq;

if (args.Length > 1 && args[0] == "merge-mask")
    return MergeMask.Run(args);
var shopsMode = args.Length > 0 && args[0] is "shops" or "encounters" or "skills";
var dbPath =
    shopsMode ? args[1]
    : args.Length > 0 ? args[0]
    : "";
if (args.Length < 3)
{
    Console.Error.WriteLine("usage: <GameData.db> <cases.json> <lib.json> [--mod-names]");
    return 2;
}
var modNames = args.Contains("--mod-names");
string[] tierNames = { "Bronze", "Silver", "Gold", "Diamond" };

GC.Collect();
var before = GC.GetTotalMemory(true);
var clock = Stopwatch.StartNew();
using var connection = new SqliteConnection(
    new SqliteConnectionStringBuilder
    {
        DataSource = dbPath,
        Mode = SqliteOpenMode.ReadOnly,
        Pooling = false,
    }.ToString()
);
connection.Open();
string Text(object v) =>
    v is byte[] b ? System.Text.Encoding.UTF8.GetString(b) : v.ToString() ?? "";
IEnumerable<object[]> Query(string sql)
{
    using var c = connection.CreateCommand();
    c.CommandText = sql;
    using var r = c.ExecuteReader();
    while (r.Read())
    {
        var row = new object[r.FieldCount];
        r.GetValues(row);
        yield return row;
    }
}
var mode = JObject.Parse(Text(Query("SELECT Data FROM game_modes").First()[0]));
var pool = new MerchantPool(MerchantPool.Child(mode, "StandardPrices"));
foreach (var row in Query("SELECT Id, Data FROM cards"))
    if (Guid.TryParse(Text(row[0]), out var id))
        pool.Add(id, JObject.Parse(Text(row[1])));
foreach (var row in Query("SELECT Id, Data FROM monsters"))
    pool.AddMonster(JObject.Parse(Text(row[1])));
var rows = Query("SELECT SetId, Day, CardIds FROM day_hours")
    .Select(r => new DayHourRow(
        Guid.Parse(Text(r[0])),
        Convert.ToInt32(r[1], System.Globalization.CultureInfo.InvariantCulture),
        JArray.Parse(Text(r[2])).Values<string>().Select(s => Guid.Parse(s!)).ToArray()
    ))
    .ToArray();
var tiers =
    (MerchantPool.Child(mode, "ItemSkillSpawnTierPercantagesByDay") as JObject)
        ?.Properties()
        .ToDictionary(
            p => int.Parse(p.Name, System.Globalization.CultureInfo.InvariantCulture),
            p =>
                (IReadOnlyList<double>)
                    tierNames.Select(t => (double?)MerchantPool.Child(p.Value, t) ?? 0).ToArray()
        )
    ?? new Dictionary<int, IReadOnlyList<double>>();
GC.Collect();
Console.WriteLine(
    $"data: {pool.ItemCount} items, {pool.MerchantCount} merchants, {rows.Length} day rows; load {clock.ElapsedMilliseconds} ms, kept {(GC.GetTotalMemory(true) - before) / 1048576.0:F1} MB"
);

if (shopsMode)
{
    var names = Query("SELECT Id, Data FROM cards")
        .ToDictionary(
            r => Guid.Parse(Text(r[0])),
            r =>
                JObject.Parse(Text(r[1])) is var j
                    ? (string?)
                        MerchantPool.Child(
                            MerchantPool.Child(MerchantPool.Child(j, "Localization"), "Title"),
                            "Text"
                        )
                        ?? (string?)MerchantPool.Child(j, "InternalName")
                        ?? "?"
                    : "?"
        );
    if (args[0] == "skills")
    {
        // Core SkillConditions against tools/skill-fit/skill_fit.py --dump (args[2]): skillsSame kind and items.
        var expected = JObject.Parse(File.ReadAllText(args[2]));
        int skillsSame = 0,
            skillsDiffer = 0;
        foreach (var p in expected.Properties())
        {
            var c = pool.SkillConditions.Of(Guid.Parse(p.Name));
            var kind =
                c == null
                    ? "missing"
                    : c.Kind switch
                    {
                        SkillConditionKind.Condition => "condition",
                        SkillConditionKind.None => "none",
                        _ => "unreadable",
                    };
            var fits =
                c == null
                    ? ""
                    : string.Join(
                        ",",
                        c.Fits.Select(g => g.ToString()).OrderBy(x => x, StringComparer.Ordinal)
                    );
            var want = string.Join(",", p.Value[2]!.Values<string>());
            if (kind == (string?)p.Value[0] && fits == want && (c!.Partial == (bool)p.Value[1]!))
                skillsSame++;
            else
            {
                skillsDiffer++;
                if (skillsDiffer <= 10)
                    Console.WriteLine(
                        $"skillsDiffer {p.Name} {names.GetValueOrDefault(Guid.Parse(p.Name))}: core {kind} partial {c?.Partial} {c?.Fits.Count} items, tool {p.Value[0]} partial {p.Value[1]} {p.Value[2]!.Count()} items"
                    );
            }
        }
        Console.WriteLine($"skills same {skillsSame}, differ {skillsDiffer}");
        // Item pairs for names given after the json (e.g. "Beach Ball" "Coral"), as the first-shop line shows them.
        var byName = names.GroupBy(n => n.Value).ToDictionary(g => g.Key, g => g.First().Key);
        var probe = args.Skip(3).Where(byName.ContainsKey).Select(n => byName[n]).ToArray();
        if (probe.Length > 0)
            Console.WriteLine(
                "pairs: "
                    + string.Join(
                        ", ",
                        pool.SkillConditions.Pairs(probe)
                            .Select(p => names[p.A] + " <-> " + names[p.B])
                    )
            );
        return skillsDiffer == 0 ? 0 : 1;
    }
    if (args[0] == "encounters")
    {
        var descriptions = Query("SELECT Id, Data FROM cards")
            .ToDictionary(
                r => Guid.Parse(Text(r[0])),
                r =>
                    (string?)
                        MerchantPool.Child(
                            MerchantPool.Child(
                                MerchantPool.Child(JObject.Parse(Text(r[1])), "Localization"),
                                "Description"
                            ),
                            "Text"
                        )
            );
        return Encounters.Run(
            args,
            pool,
            rows,
            tiers,
            id => names.GetValueOrDefault(id, id.ToString()),
            id => descriptions.GetValueOrDefault(id)
        );
    }
    return Shops.Run(args, pool, rows, tiers, id => names.GetValueOrDefault(id, id.ToString()));
}
var lib = JObject
    .Parse(File.ReadAllText(args[2]))
    .Properties()
    .ToDictionary(
        p => p.Name,
        p =>
            (IReadOnlyList<IReadOnlyCollection<Guid>>)
                p
                    .Value.Select(b =>
                        (IReadOnlyCollection<Guid>)
                            b.Values<string>().Select(s => Guid.Parse(s!)).ToHashSet()
                    )
                    .ToArray()
    );
int n = 0,
    differ = 0,
    failed = 0,
    save = 0;

// The expected averages (cases.json "nx") were made with the rules before the new score (175c19ce):
// 10% for any card count, median fallback 2, no hero mix. Recompute with those numbers so a
// difference means the calculation changed, not the thresholds. The save count uses the table.
var oldRules = ShopRules
    .Current!.WithBands((0, 99, 10))
    .With("shop_minimum_median_shared", 2)
    .With("hero_mix_weight", 0);
var times = new List<double>();
var saveByHero = new SortedDictionary<string, int>();
foreach (var c in JArray.Parse(File.ReadAllText(args[1])).OfType<JObject>())
{
    var libHero = (string)c["h"]!;
    var hero = modNames ? libHero : (string)c["hero"]!;
    var own = c["own"]!.Values<string>().Select(s => Guid.Parse(s!)).ToArray();
    var skills = c["skills"]!.Values<string>().Select(s => Guid.Parse(s!)).ToArray();
    var day = (int)c["day"]!;
    var input = new NextShopOdds.Input(
        lib[libHero],
        own,
        hero,
        day,
        skills,
        (int)c["money"]!,
        null,
        tiers.Where(t => t.Key == day || t.Key == day + 1).ToDictionary(t => t.Key, t => t.Value)
    );
    clock.Restart();
    NextShopOdds.Result? result = null;
    try
    {
        result = NextShopOdds.Run(pool, rows, input);
    }
    catch (Exception error)
    {
        failed++;
        if (failed <= 3)
            Console.WriteLine(
                $"error {libHero} day {day}: {error.GetType().Name}: {error.Message}"
            );
    }
    times.Add(clock.Elapsed.TotalMilliseconds);
    n++;
    if (
        result is { } r
        && ShopActionAdvisor.WithinShops(r.Average, ShopActionAdvisor.SaveShops)
            >= ShopActionAdvisor.SaveChance
    )
    {
        save++;
        saveByHero[libHero] = saveByHero.GetValueOrDefault(libHero) + 1;
    }
    if (c["nx"] is JToken nx)
    {
        NextShopOdds.Result? old = null;
        try
        {
            old = NextShopOdds.Run(pool, rows, input, oldRules);
        }
        catch (Exception error)
        {
            failed++;
            Console.WriteLine(
                $"error (old rules) {libHero} day {day}: {error.GetType().Name}: {error.Message}"
            );
        }
        double? expected = nx.Type == JTokenType.Null ? null : (double)nx[0]!;
        var same =
            expected is { } a && old?.Average is { } b
                ? Math.Abs(a - b) < 1e-6
                : expected == null && old == null;
        if (!same && ++differ <= 5)
            Console.WriteLine(
                $"differs {libHero} day {day}: expected {expected:F4} got {old?.Average:F4} (old rules)"
            );
    }
}
times.Sort();
Console.WriteLine(
    $"cases {n}, errors {failed}, differ from expected with the old rules {differ}, within {ShopActionAdvisor.SaveShops} shops >= {ShopActionAdvisor.SaveChance} (save gold if nothing fits here): {save}"
);
Console.WriteLine("  by hero: " + string.Join(", ", saveByHero.Select(p => $"{p.Key} {p.Value}")));
if (n > 0)
    Console.WriteLine(
        $"time per case: median {times[n / 2]:F1} ms, 95% {times[(int)(n * 0.95)]:F1} ms, max {times[^1]:F1} ms"
    );
return failed == 0 && differ == 0 ? 0 : 1;
