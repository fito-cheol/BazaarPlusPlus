using System.Text.Json;
using CombatSim.Core;

/// <summary>
/// 「내 보드 힘 재기」 명령(게임 밖 전용). 끝난 판의 기록 전투에서 날짜별 내 보드 힘을 재고, 기록 상대로 날짜별 기준선과
/// 그날 허수아비 세기를 정하고, 10승 빌드 자료를 영웅별로 잰다. 결과는 JSON 하나로 쓰고 화면은 따로 만든다.
/// </summary>
static class PowerCli
{
    public const int MinSamples = 5;

    public sealed record Line(string Id, string Run, int Day);

    public static List<Line> ReadList(string path) =>
        [.. File.ReadAllLines(path).Where(l => l.Trim() != "").Select(l => l.Split(' ')).Select(p => new Line(p[0], p[1], int.Parse(p[2])))];

    /// <summary>그날 기록 상대에서 허수아비 세기를 정한다. 5건 미만이면 앞뒤 날을 넓혀 5건을 채우고 그렇게 적는다.</summary>
    public static PowerPressure PressureFor(int day, List<(int Day, int Health, double[] Curve, int Cards, int Cooldown)> foes, double q = 0.5)
    {
        var window = 0;
        List<(int Day, int Health, double[] Curve, int Cards, int Cooldown)> pick;
        do
        {
            pick = [.. foes.Where(f => Math.Abs(f.Day - day) <= window)];
            window++;
        }
        while (pick.Count < MinSamples && window < 20);
        double Quant(IEnumerable<double> xs)
        {
            var s = xs.Order().ToList();
            return s.Count == 0 ? 0 : s[Math.Min(s.Count - 1, (int)Math.Floor(s.Count * q))];
        }
        double Median(IEnumerable<double> xs)
        {
            var s = xs.Order().ToList();
            return s.Count == 0 ? 0 : s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
        }
        var n = pick.Count == 0 ? 31 : pick.Min(f => f.Curve.Length);
        var curve = Enumerable.Range(0, n).Select(s => q == 0.5 ? Median(pick.Select(f => f.Curve[s])) : Quant(pick.Select(f => f.Curve[s]))).ToArray();
        var span = window - 1;
        var basis = $"{day}일 기록 상대 {foes.Count(f => f.Day == day)}건"
            + (span > 0 ? $"(5건 미만이라 {day - span}~{day + span}일 {pick.Count}건으로 넓힘, 표본 부족)" : "");
        return new PowerPressure(day, (int)Median(pick.Select(f => (double)f.Health)), curve,
            (int)Math.Round(Median(pick.Select(f => (double)f.Cards))), (int)Math.Round(Median(pick.Select(f => (double)f.Cooldown))), basis);
    }

    public static object Result(PowerResult r) => new
    {
        r.Error, r.Approximate, r.Milliseconds,
        damage = r.Damage, direct = r.Direct, burn = r.Burn, poison = r.Poison,
        kill = r.KillSeconds, survive = r.SurviveSeconds, surviveNoDefense = r.SurviveNoDefense,
        health30 = r.Health30, shielded = r.Shielded, healed = r.Healed, regen = r.Regenerated,
        fireReduction = r.FireReduction, bySlow = r.BySlow, byFreeze = r.ByFreeze, byDestroy = r.ByDestroy, byOther = r.ByOther,
        growth = double.IsFinite(r.Growth) ? r.Growth : 99, edge = r.Error == null ? r.Edge : 0,
    };
}
