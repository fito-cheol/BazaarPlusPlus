using System.Text.Json;

namespace RunAi;

/// <summary>
/// 만남 후보 분포 비교(encdist): 기록된 만남 고르기(0·1·3·4시, 후보 2개 이상)마다 같은 영웅·날·시간으로 가상 후보를 여러 번 뽑아
/// 상점 후보 비율, 칸별 종류(상인/Always/GuidOnly/받침대), 첫 칸 상인 종류(영웅 전용/공용)를 기록과 나란히 적는다.
/// </summary>
public static class EncDist
{
    public static int Run(Rules rules, GameData data, string decisionsDir, int samples = 20)
    {
        var rec = new Dictionary<string, double>();
        var sim = new Dictionary<string, double>();
        void Add(Dictionary<string, double> d, string k, double w) => d[k] = d.GetValueOrDefault(k) + w;
        string Kind(string id)
        {
            if (!data.HasCard(id))
                return "자료 없음";
            var c = data.Card(id);
            if (GameData.Strs(c, "Tags").Contains("Merchant"))
                return "상인";
            if (GameData.Str(c, "Type") == "PedestalEncounter")
                return "받침대";
            return GameData.Str(c, "SpawningEligibility") == "GuidOnly" ? "GuidOnly" : "Always";
        }
        bool Shop(string id) => rules.IsShop(id);
        string HeroShop(string id) => GameData.Strs(data.Card(id), "Heroes") is var h && (h.Count == 0 || h.Contains("Common")) ? "공용" : "영웅 전용";
        void Tally(Dictionary<string, double> d, List<string> ids, double w)
        {
            Add(d, "고르기", w);
            if (ids.Any(Shop))
                Add(d, "상점 후보 있음", w);
            Add(d, $"상점 수 {ids.Count(Shop)}", w);
            Add(d, $"후보 수 {ids.Count}", w);
            for (var i = 0; i < Math.Min(3, ids.Count); i++)
                Add(d, $"칸{i + 1} {Kind(ids[i])}", w);
            if (ids.Count > 0 && Kind(ids[0]) == "상인")
                Add(d, $"첫 칸 상인 {HeroShop(ids[0])}", w);
        }
        var rng = new Random(1);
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
                if (b.ValueKind != JsonValueKind.Object || GameData.Str(b, "state") != "Choice" || !b.TryGetProperty("selection", out var sel))
                    continue;
                var day = b.GetProperty("day").GetInt32();
                var hour = b.GetProperty("hour").GetInt32();
                var ids = sel.EnumerateArray().Where(o => (GameData.Str(o, "type") ?? "").EndsWith("Encounter"))
                    .Select(o => GameData.Str(o, "template")!.ToLowerInvariant()).ToList();
                if (hour == 2 || ids.Count < 2 || !seen.Add($"{day}/{hour}/{string.Join(",", ids)}"))
                    continue;
                Tally(rec, ids, 1);
                var s = rules.NewRun(OpponentPool.GameHero(hero), new Random(1));
                s.Day = day;
                s.Hour = hour;
                for (var k = 0; k < samples; k++)
                    Tally(sim, rules.SampleChoice(s, rng).Select(o => o.Template).ToList(), 1.0 / samples);
            }
        }
        Console.WriteLine("| 항목 | 기록 | 가상 |");
        Console.WriteLine("|---|---|---|");
        var n = rec.GetValueOrDefault("고르기");
        foreach (var k in rec.Keys.Union(sim.Keys).OrderBy(k => k))
            Console.WriteLine($"| {k} | {rec.GetValueOrDefault(k):F0} ({rec.GetValueOrDefault(k) / n:P0}) | {sim.GetValueOrDefault(k):F1} ({sim.GetValueOrDefault(k) / n:P0}) |");
        return 0;
    }
}
