namespace RunAi;

/// <summary>
/// 골드 가치 표 V(날, 시간, 골드)(data/gold-value.tsv, report/gold_table.py가 연습 시드 201~300의 상점 기록으로 만듦).
/// 표에 없는 날은 가장 가까운 날, 시간이 마지막 시간을 넘으면 그날 상점이 끝난 뒤 값, 골드가 300을 넘으면 300의 값을 쓴다.
/// </summary>
public static class GoldTable
{
    private static readonly Lazy<Dictionary<(int Day, int Hour), double[]>> Rows = new(Load);

    public static string? PathOverride { get; set; }

    /// <summary>표를 만든 판 수(파일의 「#runs」 줄). 판에 쓸 때는 50판 이상으로 만든 표만 받는다(시험용 표로 재는 실수를 막음).</summary>
    public static int Runs { get; private set; }

    public const int MinRuns = 50;

    public static void RequireFull()
    {
        _ = Rows.Value;
        if (Runs < MinRuns)
            throw new InvalidOperationException($"골드 가치 표가 {Runs}판으로 만들어져 있습니다({MinRuns}판 미만). 시드 201~300 기록으로 다시 만드세요.");
    }

    public static double Value(int day, int hour, int gold)
    {
        var rows = Rows.Value;
        var d = rows.Keys.Select(k => k.Day).OrderBy(x => Math.Abs(x - day)).ThenByDescending(x => x).First();
        var hours = rows.Keys.Where(k => k.Day == d).Select(k => k.Hour).ToList();
        var h = Math.Clamp(hour, hours.Min(), hours.Max());
        var v = rows[(d, h)];
        return v[Math.Clamp(gold, 0, v.Length - 1)];
    }

    public static IReadOnlyDictionary<(int Day, int Hour), double[]> All => Rows.Value;

    private static Dictionary<(int, int), double[]> Load()
    {
        var path = PathOverride;
        if (path == null)
        {
            var dir = AppContext.BaseDirectory;
            while (dir != null && !File.Exists(System.IO.Path.Combine(dir, "data", "gold-value.tsv")))
                dir = System.IO.Path.GetDirectoryName(dir);
            path = dir == null ? throw new FileNotFoundException("data/gold-value.tsv를 찾지 못했습니다.") : System.IO.Path.Combine(dir, "data", "gold-value.tsv");
        }
        var rows = new Dictionary<(int, int), double[]>();
        foreach (var line in File.ReadLines(path))
        {
            if (line.StartsWith("#runs\t"))
                Runs = int.Parse(line.Split('\t')[1]);
            if (line.StartsWith('#') || line.StartsWith("day"))
                continue;
            var f = line.Split('\t');
            rows[(int.Parse(f[0]), int.Parse(f[1]))] = f[4].Split(',').Select(x => double.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        }
        return rows;
    }
}
