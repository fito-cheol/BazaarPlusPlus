using System.Text.Json;

namespace RunAi;

/// <summary>play 결과(local/play/*.jsonl)를 에이전트별·같은 시드끼리 비교한다.</summary>
public static class Scoring
{
    public static int Run(string playDir, string split, string[] agents)
    {
        var runs = new Dictionary<string, Dictionary<int, RunResult>>();
        foreach (var agent in agents)
        {
            runs[agent] = [];
            foreach (var file in Directory.EnumerateFiles(playDir, $"{agent}-{split}-*.jsonl"))
                foreach (var line in File.ReadLines(file))
                {
                    var r = JsonSerializer.Deserialize<RunResult>(line)!;
                    runs[agent][r.Seed] = r;
                }
        }
        var seeds = runs.Values.Select(x => x.Keys.ToHashSet()).Aggregate((a, b) => { a.IntersectWith(b); return a; }).Order().ToList();
        Console.WriteLine($"{split}: 모든 에이전트가 돌린 시드 {seeds.Count}개");
        if (seeds.Count == 0)
        {
            Console.Error.WriteLine("비교할 결과가 없습니다. 먼저 play로 같은 시드를 돌리세요.");
            return 1;
        }
        // 판단 불가 판(계산할 수 없는 전투나 선택이 나와 승패를 정하지 않은 판)을 맨 앞에 적는다.
        Console.WriteLine();
        Console.WriteLine("| 에이전트 | 판 | 판단 불가 판 | 영웅별 판단 불가 | 불법 선택 | 판정된 판의 평균 승수 (95% 구간) | 판정된 판의 10승 비율 (95% 구간) | 판단 불가 판을 넣은 평균 승수 범위(그때까지 승수 ~ 10승) |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|");
        var summary = new List<object>();
        foreach (var agent in agents)
        {
            var list = seeds.Select(s => runs[agent][s]).ToList();
            var decided = list.Where(r => r.Decided).ToList();
            var undecided = list.Count - decided.Count;
            var byHero = string.Join(", ", list.GroupBy(r => r.Hero).OrderBy(g => g.Key)
                .Select(g => $"{g.Key} {g.Count(r => !r.Decided)}/{g.Count()}"));
            var wins = decided.Select(r => (double)r.Victories).ToArray();
            var (lo, hi) = Bootstrap(wins, x => x.Average(), 1);
            var ten = decided.Count(r => r.Victories >= Rules.VictoriesToWin);
            var (tl, th) = Stats.Wilson(ten, Math.Max(1, decided.Count));
            var mean = wins.Length == 0 ? double.NaN : wins.Average();
            summary.Add(new { Agent = agent, Runs = decided.Count, Mean = wins.Length == 0 ? 0 : mean, Low = lo, High = hi, Undecided = undecided });
            Console.WriteLine($"| {agent} | {list.Count} | {undecided} ({(double)undecided / list.Count:P1}) | {byHero} | {list.Sum(r => r.Illegal)} | " +
                (wins.Length == 0 ? "판정된 판 없음 | - |" : $"{mean:F2} ({lo:F2}~{hi:F2}) | {(double)ten / decided.Count:P1} ({tl:P0}~{th:P0}) |")
                + $" {list.Average(r => Low(r)):F2} ~ {list.Average(r => High(r)):F2} |");
        }
        // 그림(report/chart.py)이 표와 같은 구간 값을 쓰도록 남긴다.
        File.WriteAllText(Path.Combine(playDir, $"score-{split}.json"), JsonSerializer.Serialize(summary));
        Console.WriteLine();
        Console.WriteLine("| 비교(같은 시드, 두 에이전트 모두 판정된 판만) | 쓴 판 | 뺀 판(영웅별) | 평균 승수 차이 (95% 구간) | 앞이 더 많이 이긴 판 / 같은 판 / 적게 이긴 판 | 판단 불가 판을 앞쪽에 가장 불리하게 넣은 차이 ~ 가장 유리하게 넣은 차이(전체 시드) |");
        Console.WriteLine("|---|---|---|---|---|---|");
        foreach (var baseline in agents.Where(a => a != agents[0]))
        {
            var both = seeds.Where(s => runs[agents[0]][s].Decided && runs[baseline][s].Decided).ToList();
            var dropped = seeds.Except(both).GroupBy(s => runs[agents[0]][s].Hero).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}");
            var diff = both.Select(s => (double)(runs[agents[0]][s].Victories - runs[baseline][s].Victories)).ToArray();
            var (lo, hi) = Bootstrap(diff, x => x.Average(), 2);
            var mean = diff.Length == 0 ? 0 : diff.Average();
            Console.WriteLine($"| {agents[0]} − {baseline} | {both.Count} | {seeds.Count - both.Count} ({string.Join(", ", dropped)}) | {mean:+0.00;-0.00} ({lo:+0.00;-0.00}~{hi:+0.00;-0.00}) | {diff.Count(d => d > 0)} / {diff.Count(d => d == 0)} / {diff.Count(d => d < 0)} | " +
                $"{seeds.Average(sd => Low(runs[agents[0]][sd]) - High(runs[baseline][sd])):+0.00;-0.00} ~ {seeds.Average(sd => High(runs[agents[0]][sd]) - Low(runs[baseline][sd])):+0.00;-0.00} |");
        }
        // 판단 불가 판의 이유(막은 효과)별 판 수.
        Console.WriteLine();
        Console.WriteLine("| 판단 불가 이유 | " + string.Join(" | ", agents) + " |");
        Console.WriteLine("|---|" + string.Concat(agents.Select(_ => "---|")));
        var reasons = agents.SelectMany(a => seeds.Select(s => runs[a][s].Undecided)).Where(x => x != null).Select(Short).Distinct()
            .OrderByDescending(r => agents.Sum(a => seeds.Count(s => Short(runs[a][s].Undecided) == r))).Take(20);
        foreach (var r in reasons)
            Console.WriteLine($"| {r} | " + string.Join(" | ", agents.Select(a => seeds.Count(s => Short(runs[a][s].Undecided) == r))) + " |");
        return 0;
    }

    /// <summary>판단 불가 판의 승수 범위: 아래는 그때까지의 승수, 위는 10승. 판정된 판은 실제 승수.</summary>
    private static double Low(RunResult r) => r.Victories;
    private static double High(RunResult r) => r.Decided ? r.Victories : Rules.VictoriesToWin;

    /// <summary>판단 불가 이유에서 막은 효과 이름만 남긴다(선택 단계의 긴 설명은 첫 괄호 안 효과로 줄임).</summary>
    public static string? Short(string? reason)
    {
        if (reason == null)
            return null;
        var open = reason.IndexOf('(');
        if (reason.StartsWith("선택:", StringComparison.Ordinal) && open >= 0)
        {
            var close = reason.IndexOf(')', open);
            return close > open ? reason[(open + 1)..close] : reason;
        }
        return reason;
    }

    /// <summary>판 단위 재표본 부트스트랩 95% 구간(1만 번, 고정 시드).</summary>
    public static (double Low, double High) Bootstrap(double[] values, Func<double[], double> stat, int seed)
    {
        if (values.Length == 0)
            return (0, 0);
        var rng = new Random(seed);
        var stats = new double[10000];
        var sample = new double[values.Length];
        for (var b = 0; b < stats.Length; b++)
        {
            for (var i = 0; i < sample.Length; i++)
                sample[i] = values[rng.Next(values.Length)];
            stats[b] = stat(sample);
        }
        Array.Sort(stats);
        return (stats[249], stats[9749]);
    }
}
