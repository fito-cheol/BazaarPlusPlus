using System.Text.Json;

namespace CombatSim.Core;

/// <summary>상대 풀(foe-pool.json: 전투 id, run, day) 읽기. 봉인 판이 들어 있으면 멈춘다(봉인 판은 보드·상대 어디에도 쓰지 않는다).</summary>
public static class FoePool
{
    public static readonly string[] SealedRuns = ["795557ca", "8d016806", "c678065a", "81be19e1"];

    public static List<(string Id, string Run, int Day)> Parse(string json)
    {
        var pool = JsonDocument.Parse(json).RootElement.EnumerateArray()
            .Select(x => (x.GetProperty("id").GetString()!, x.GetProperty("run").GetString()!, x.GetProperty("day").GetInt32())).ToList();
        var bad = pool.Where(x => SealedRuns.Contains(x.Item2)).Select(x => x.Item2).Distinct().ToList();
        if (bad.Count > 0)
            throw new InvalidDataException($"상대 풀에 봉인 판 {string.Join(", ", bad)}이 들어 있습니다. 봉인 판을 뺀 풀 파일을 쓰세요.");
        return pool;
    }

    public static List<(string Id, string Run, int Day)> Read(string path) => Parse(File.ReadAllText(path));
}
