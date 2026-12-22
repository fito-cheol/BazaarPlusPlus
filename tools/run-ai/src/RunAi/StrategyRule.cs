using System.Text.Json;

namespace RunAi;

/// <summary>tools/strategy-knowledge/ko.jsonl의 규칙 한 줄 중 판단에 쓰는 부분(영웅·날짜 범위·카드).</summary>
public sealed record StrategyRule(string Id, string Hero, int DayFrom, int DayTo, HashSet<string> Cards)
{
    public bool Applies(RunState s) => (Hero == "" || Hero == s.Hero) && s.Day >= DayFrom && s.Day <= DayTo;

    public static StrategyRule? FromEnv()
    {
        var id = Environment.GetEnvironmentVariable("RUNAI_RULE");
        if (string.IsNullOrEmpty(id))
            return null;
        var dir = AppContext.BaseDirectory;
        while (dir != null && !File.Exists(Path.Combine(dir, "tools", "strategy-knowledge", "ko.jsonl")))
            dir = Path.GetDirectoryName(dir);
        if (dir == null)
            throw new FileNotFoundException("tools/strategy-knowledge/ko.jsonl을 찾지 못했습니다.");
        foreach (var line in File.ReadLines(Path.Combine(dir, "tools", "strategy-knowledge", "ko.jsonl")))
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.GetProperty("id").GetString() != id)
                continue;
            return new StrategyRule(id, r.GetProperty("hero").GetString() ?? "",
                r.GetProperty("day_from").GetInt32(), r.GetProperty("day_to").GetInt32(),
                r.GetProperty("cards").EnumerateArray().Select(c => c.GetString()!.ToLowerInvariant()).ToHashSet());
        }
        throw new ArgumentException("규칙 id 없음: " + id);
    }
}
