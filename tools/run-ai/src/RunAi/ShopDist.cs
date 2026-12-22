using System.Text.Json;

namespace RunAi;

/// <summary>
/// 상점 뽑기 분포 비교: 기록된 상점(첫 결정 시점)마다 같은 상인·날짜·영웅으로 가상 상점을 여러 번 뽑아
/// (나온 등급, 시작 등급) 비율을 기록과 나란히 적는다. 예전 방식(RUNAI_SHOP_OLD=1)과 새 방식을 함께 잰다.
/// </summary>
public static class ShopDist
{
    public static int Run(Rules rules, string decisionsDir, int samples = 20)
    {
        var recorded = new Dictionary<(int, int), double>();
        var fresh = new Dictionary<(int, int), double>();
        var old = new Dictionary<(int, int), double>();
        var shops = 0;
        // 가진 카드 비율: [기록, 고친 방식, 등급 맞춤 끔] × (아이템 수, 가진 카드 수, 가진 카드 중 같은 등급 수)
        var owned = new double[3, 3];
        void Own(int col, RunState st, IEnumerable<Offer> offers, double w)
        {
            foreach (var o in offers.Where(o => o.Kind == "Item"))
            {
                owned[col, 0] += w;
                var mine = st.Items.Where(i => i.Template == o.Template).ToList();
                if (mine.Count == 0)
                    continue;
                owned[col, 1] += w;
                if (mine.Any(i => i.Tier == o.Tier))
                    owned[col, 2] += w;
            }
        }
        foreach (var file in Directory.GetFiles(decisionsDir, "*.jsonl").Order())
        {
            var run = Path.GetFileNameWithoutExtension(file);
            if (OpponentPool.SealedRuns.Contains(run) || OpponentPool.TestRuns.Contains(run))
                continue;
            var lines = File.ReadAllLines(file).Select(l => JsonDocument.Parse(l).RootElement).ToList();
            var hero = lines.Select(l => l.GetProperty("args")).Where(a => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("selectedHero", out _))
                .Select(a => a.GetProperty("selectedHero").GetString()).FirstOrDefault() ?? "";
            var seen = new HashSet<string>();
            foreach (var d in lines)
            {
                var b = d.GetProperty("before");
                if (b.ValueKind != JsonValueKind.Object || GameData.Str(b, "state") != "Encounter")
                    continue;
                var restored = rules.FromSnapshot(b, hero);
                if (restored == null || restored.State.Phase != Phase.Shop || restored.State.Free)
                    continue;
                var s = restored.State;
                var shown = s.Offers.Where(o => o.Kind is "Item" or "Skill").ToList();
                // 상점 한 번 방문의 첫 화면만 센다(같은 화면의 다음 결정은 산 카드가 빠져 있다).
                var key = $"{s.Day}/{s.Hour}/{s.Encounter}/{string.Join(",", shown.Select(o => o.Template))}";
                if (shown.Count < 3 || !seen.Add($"{s.Day}/{s.Hour}/{s.Encounter}"))
                    continue;
                shops++;
                foreach (var o in shown)
                    Add(recorded, (o.Tier, rules.TierRangeOf(o.Template).Low), 1);
                Own(0, s, shown, 1);
                foreach (var (col, off) in new[] { (1, (string?)null), (2, "0") })
                {
                    Environment.SetEnvironmentVariable("RUNAI_OWNED_TIER", off);
                    var orng = new Random(shops * 103);
                    for (var k = 0; k < samples; k++)
                        Own(col, s, rules.SampleShop(s, orng), 1.0 / samples);
                }
                Environment.SetEnvironmentVariable("RUNAI_OWNED_TIER", null);
                foreach (var (dist, oldWay) in new[] { (fresh, false), (old, true) })
                {
                    Environment.SetEnvironmentVariable("RUNAI_SHOP_OLD", oldWay ? "1" : null);
                    var rng = new Random(shops * 101);
                    for (var k = 0; k < samples; k++)
                        foreach (var o in rules.SampleShop(s, rng).Where(o => o.Kind is "Item" or "Skill"))
                            Add(dist, (o.Tier, rules.TierRangeOf(o.Template).Low), 1.0 / samples);
                }
                Environment.SetEnvironmentVariable("RUNAI_SHOP_OLD", null);
            }
        }
        Console.WriteLine($"기록된 상점 {shops}곳(방문마다 첫 화면), 가상 상점은 상점마다 {samples}번 뽑아 평균");
        Console.WriteLine();
        Console.WriteLine("| 나온 등급 | 시작 등급 | 기록 | 새 방식(등급 먼저, 같은 시작 등급 가중치 2) | 예전 방식(카드 먼저) |");
        Console.WriteLine("|---|---|---|---|---|");
        foreach (var k in recorded.Keys.Union(fresh.Keys).Union(old.Keys).OrderBy(k => k.Item1).ThenBy(k => k.Item2))
            Console.WriteLine($"| {GameData.Tiers[k.Item1]} | {GameData.Tiers[k.Item2]} | {recorded.GetValueOrDefault(k):F0} | {fresh.GetValueOrDefault(k):F1} | {old.GetValueOrDefault(k):F1} |");
        Console.WriteLine($"| 합계 | | {recorded.Values.Sum():F0} | {fresh.Values.Sum():F1} | {old.Values.Sum():F1} |");
        Console.WriteLine();
        Console.WriteLine("| 가진 카드 | 기록 | 가상(가진 등급 맞춤) | 가상(맞춤 끔) |");
        Console.WriteLine("|---|---|---|---|");
        Console.WriteLine($"| 상점 아이템 수 | {owned[0, 0]:F0} | {owned[1, 0]:F1} | {owned[2, 0]:F1} |");
        Console.WriteLine($"| 가진 카드가 다시 나옴 | {owned[0, 1]:F0} ({owned[0, 1] / owned[0, 0]:P1}) | {owned[1, 1]:F1} ({owned[1, 1] / owned[1, 0]:P1}) | {owned[2, 1]:F1} ({owned[2, 1] / owned[2, 0]:P1}) |");
        Console.WriteLine($"| 그중 가진 것과 같은 등급 | {owned[0, 2]:F0} | {owned[1, 2]:F1} | {owned[2, 2]:F1} |");
        Console.WriteLine($"가상 등급 맞춤: 고침 {Spawner.OwnedTierSet}, 여러 등급으로 가져 그대로 {Spawner.OwnedTierMulti}, Diamond 이상이라 그대로 {Spawner.OwnedTierHigh}");
        return 0;
    }

    private static void Add(Dictionary<(int, int), double> d, (int, int) k, double v) => d[k] = d.GetValueOrDefault(k) + v;
}
