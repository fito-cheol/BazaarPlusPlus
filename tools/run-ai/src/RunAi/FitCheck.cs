namespace RunAi;

/// <summary>
/// 돌리기 전 확인(fitcheck): 10승 빌드 B에서 카드 4장을 뽑은 손에 「B의 다른 카드 한 장」과 「같은 영웅 무작위 카드 한 장(B에 없음)」을
/// 더했을 때 BuildFit 값이 얼마나 오르는지 비교한다. 기준 빌드에서 B와 B와 거의 같은 빌드(Jaccard 0.6 이상)는 뺀다. 등급은 모두 Bronze.
/// </summary>
public static class FitCheck
{
    public static int Run(GameData data, TenWinStats stats, IEnumerable<string> heroes, int perHero)
    {
        Console.WriteLine("| 식 | 영웅 | 시험 | 빌드 카드가 더 오름 | 같음 | 무작위가 더 오름 | 빌드 카드 더함 평균 | 무작위 더함 평균 | 무작위 더함 > 0 비율 |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|");
        foreach (var old in new[] { true, false })
            foreach (var hero in heroes)
            {
                var all = stats.HeroBuilds(hero);
                if (all.Count == 0)
                    continue;
                var pool = all.SelectMany(b => b).Distinct().Where(id => data.HasCard(id.ToString())).ToArray();
                var rng = new Random(7);
                int n = 0, more = 0, same = 0, less = 0, randUp = 0;
                double dBuild = 0, dRand = 0;
                foreach (var bi in Enumerable.Range(0, all.Count).OrderBy(_ => rng.Next()).Take(perHero))
                {
                    var b = all[bi].Where(id => data.HasCard(id.ToString())).ToList();
                    if (b.Count < 6)
                        continue;
                    var reference = all.Where((x, i) => i != bi && Jaccard(x, all[bi]) < 0.6).ToList();
                    var shuffled = b.OrderBy(_ => rng.Next()).ToList();
                    var hand = shuffled.Take(4).ToList();
                    var add = shuffled[4];
                    var rand = pool.Where(id => !all[bi].Contains(id)).OrderBy(_ => rng.Next()).First();
                    double V(IEnumerable<Guid> ids) => BuildFit.Score(reference, ids.Select(id => new BuildFit.Held(id, Size(data, id), 0)).ToList(), old);
                    var v0 = V(hand);
                    var vb = V(hand.Append(add)) - v0;
                    var vr = V(hand.Append(rand)) - v0;
                    n++;
                    dBuild += vb;
                    dRand += vr;
                    if (vb > vr + 1e-12) more++;
                    else if (vr > vb + 1e-12) less++;
                    else same++;
                    if (vr > 1e-12) randUp++;
                }
                if (n == 0)
                    continue;
                Console.WriteLine($"| {(old ? "고치기 전" : "고친 식")} | {hero} | {n} | {more / (double)n:P0} | {same / (double)n:P0} | {less / (double)n:P0} | "
                    + $"{dBuild / n:F4} | {dRand / n:F4} | {randUp / (double)n:P0} |");
            }
        Console.WriteLine("값은 BuildFit(0~1) 변화. 판 가치에 더해지는 크기 = 무게 × 이 값.");
        return 0;
    }

    private static int Size(GameData data, Guid id) => GameData.SizeOf(GameData.Str(data.Card(id.ToString()), "Size"));

    private static double Jaccard(IReadOnlyCollection<Guid> a, IReadOnlyCollection<Guid> b)
    {
        var inter = a.Count(b.Contains);
        var union = a.Count + b.Count - inter;
        return union == 0 ? 0 : inter / (double)union;
    }
}
