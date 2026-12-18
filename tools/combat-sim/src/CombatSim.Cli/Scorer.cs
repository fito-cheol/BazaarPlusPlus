using System.Text.Json;
using CombatSim.Core;

namespace CombatSim.Cli;

/// <summary>시작 보드만 보고 낸 예측. 기록의 무작위 결과는 쓰지 않는다.</summary>
public sealed record Prediction(
    string Id, bool ActualWin, int ActualFrames, double WinRate, int Frames, int Low, int High,
    double UnsupportedRate, List<string> Reasons)
{
    /// <summary>반복 계산의 5%를 넘게 막히면 전투 전체를 「계산 불가」로 본다.</summary>
    public bool Computable => UnsupportedRate <= 0.05;
    public bool PredictedWin => WinRate > 0.5;
    public bool Correct => Computable && PredictedWin == ActualWin;
}

public static class Scorer
{
    public const int Runs = 500;

    public static Prediction Predict(BattleData battle, ActualBattle actual, JsonElement cards)
    {
        var results = new SimulationResult[Runs];
        Parallel.For(0, Runs, seed => results[seed] = Engine.Simulate(battle, cards, seed));
        var valid = results.Where(r => r.Outcome != Outcome.Unsupported).ToList();
        var wins = valid.Count(r => r.Outcome == Outcome.PlayerWins);
        var rate = valid.Count == 0 ? 0 : (double)wins / valid.Count;
        // 시간은 예측한 쪽이 이긴 판들의 중앙값과 10~90% 범위로 낸다.
        var side = rate > 0.5 ? Outcome.PlayerWins : Outcome.OpponentWins;
        var frames = valid.Where(r => r.Outcome == side).Select(r => r.Frames).Order().ToList();
        int At(double q) => frames.Count == 0 ? 0 : frames[(int)(q * (frames.Count - 1))];
        return new Prediction(
            battle.Id, actual.PlayerWon, actual.FrameCount, rate, At(0.5), At(0.1), At(0.9),
            1 - ((double)valid.Count / Runs),
            results.Where(r => r.Outcome == Outcome.Unsupported).GroupBy(r => r.Reason!)
                .OrderByDescending(g => g.Count()).Select(g => g.Key).ToList());
    }

    /// <summary>비율의 95% 신뢰구간(윌슨 방식).</summary>
    public static (double Low, double High) Wilson(int hits, int total)
    {
        if (total == 0)
            return (0, 1);
        const double z = 1.96;
        var p = (double)hits / total;
        var center = p + (z * z / (2 * total));
        var margin = z * Math.Sqrt((p * (1 - p) / total) + (z * z / (4.0 * total * total)));
        var scale = 1 + (z * z / total);
        return ((center - margin) / scale, (center + margin) / scale);
    }
}
