using System.Text.Json;

namespace CombatSim.Core;

/// <summary>가정 조합 하나의 승률.</summary>
public sealed record AssumptionRate(TransformAssumption Assumption, double WinRate, double UnsupportedRate);

/// <summary>
/// 여러 시드의 승률. 변신이 일어난 시드는 모르는 가정 8가지를 같은 시드로 모두 돌린다.
/// 조합끼리 승패(승률 50% 초과 여부)가 갈리면 Decided가 false다.
/// </summary>
public sealed record WinRange(
    int Runs, int TransformedRuns, double WinRate, double MinWinRate, double MaxWinRate, double UnsupportedRate,
    IReadOnlyList<AssumptionRate> Combos, IReadOnlyList<SimulationResult> Results)
{
    /// <summary>「다시 뽑기」 가정이 성립하지 않아 등급 가정 하나(A)로만 계산한 시드 수(조합 중 가장 많은 것).</summary>
    public int SingleTierRuns { get; init; }

    public bool Split => (MinWinRate > 0.5) != (MaxWinRate > 0.5);

    public static WinRange Compute(BattleData battle, JsonElement cards, int runs)
    {
        var results = new SimulationResult[runs];
        Parallel.For(0, runs, seed => results[seed] = Engine.Simulate(battle, cards, seed));
        var transformed = Enumerable.Range(0, runs).Where(i => results[i].Transformed).ToList();
        IReadOnlyList<AssumptionRate> combos = [Rate(TransformAssumption.Default, results)];
        var single = 0;
        if (transformed.Count > 0)
        {
            // 물려받을 등급이 없는 후보가 있고 다른 후보도 있는 시드만 「다시 뽑기」(가정 B)로 한 번 더 돌린다.
            // 그 밖의 시드는 B로 돌려도 결과가 같아 두 번 돌리지 않는다. 후보가 하나로 정해진 시드는 따로 센다.
            var each = TransformAssumption.All.AsParallel().AsOrdered().Select(assumption =>
            {
                var a = (SimulationResult[])results.Clone();
                var b = (SimulationResult[])results.Clone();
                var missing = false;
                var singles = 0;
                foreach (var seed in transformed)
                {
                    a[seed] = b[seed] = Engine.Simulate(battle, cards, seed, assumption);
                    if (a[seed].TierSingle && !a[seed].TierRedraw)
                        singles++;
                    if (!a[seed].TierRedraw)
                        continue;
                    missing = true;
                    b[seed] = Engine.Simulate(battle, cards, seed, assumption with { RedrawMissingTier = true });
                }
                return (A: Rate(assumption, a), B: missing ? Rate(assumption with { RedrawMissingTier = true }, b) : null, singles);
            }).ToList();
            single = each.Max(e => e.singles);
            combos = [.. each.Select(e => e.A), .. each.Where(e => e.B != null).Select(e => e.B!)];
        }
        var main = combos.First(c => c.Assumption == TransformAssumption.Default);
        return new WinRange(
            runs, transformed.Count, main.WinRate, combos.Min(c => c.WinRate), combos.Max(c => c.WinRate),
            combos.Max(c => c.UnsupportedRate), combos, results) { SingleTierRuns = single };
    }

    private static AssumptionRate Rate(TransformAssumption assumption, IReadOnlyList<SimulationResult> results)
    {
        var valid = results.Where(r => r.Outcome != Outcome.Unsupported).ToList();
        var wins = valid.Count(r => r.Outcome == Outcome.PlayerWins);
        return new AssumptionRate(
            assumption, valid.Count == 0 ? 0 : (double)wins / valid.Count, 1 - ((double)valid.Count / results.Count));
    }
}
