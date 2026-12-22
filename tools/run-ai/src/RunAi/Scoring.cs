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
        Console.WriteLine($"{split}: 모든 에이전트가 끝낸 시드 {seeds.Count}개");
        if (seeds.Count == 0)
        {
            Console.Error.WriteLine("비교할 결과가 없습니다. 먼저 play로 같은 시드를 돌리세요.");
            return 1;
        }
        Console.WriteLine();
        Console.WriteLine("| 에이전트 | 판 | 끝까지 진행 | 불법 선택 | 평균 승수 (95% 구간) | 10승 비율 (95% 구간) | 전투 중 계산 불가 |");
        Console.WriteLine("|---|---|---|---|---|---|---|");
        var summary = new List<object>();
        foreach (var agent in agents)
        {
            var list = seeds.Select(s => runs[agent][s]).ToList();
            var wins = list.Select(r => (double)r.Victories).ToArray();
            var (lo, hi) = Bootstrap(wins, x => x.Average(), 1);
            var ten = list.Count(r => r.Victories >= Rules.VictoriesToWin);
            var (tl, th) = Stats.Wilson(ten, list.Count);
            var fights = list.Sum(r => r.Fights);
            var unc = list.Sum(r => r.Uncomputed);
            summary.Add(new { Agent = agent, Runs = list.Count, Mean = wins.Average(), Low = lo, High = hi });
            Console.WriteLine($"| {agent} | {list.Count} | {list.Count(r => r.Finished)}/{list.Count} | {list.Sum(r => r.Illegal)} | {wins.Average():F2} ({lo:F2}~{hi:F2}) | {(double)ten / list.Count:P1} ({tl:P0}~{th:P0}) | {unc}/{fights} = {(fights == 0 ? 0 : (double)unc / fights):P1} |");
        }
        // 그림(report/chart.py)이 표와 같은 구간 값을 쓰도록 남긴다.
        File.WriteAllText(Path.Combine(playDir, $"score-{split}.json"), JsonSerializer.Serialize(summary));
        Console.WriteLine();
        Console.WriteLine("| 비교(같은 시드) | 평균 승수 차이 (95% 구간) | AI가 더 많이 이긴 판 / 같은 판 / 적게 이긴 판 |");
        Console.WriteLine("|---|---|---|");
        foreach (var baseline in agents.Where(a => a != agents[0]))
        {
            var diff = seeds.Select(s => (double)(runs[agents[0]][s].Victories - runs[baseline][s].Victories)).ToArray();
            var (lo, hi) = Bootstrap(diff, x => x.Average(), 2);
            Console.WriteLine($"| {agents[0]} − {baseline} | {diff.Average():+0.00;-0.00} ({lo:+0.00;-0.00}~{hi:+0.00;-0.00}) | {diff.Count(d => d > 0)} / {diff.Count(d => d == 0)} / {diff.Count(d => d < 0)} |");
        }
        return 0;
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
