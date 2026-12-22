using System.Net;
using System.Text;
using System.Text.Json;

namespace RunAi;

/// <summary>
/// 끝난 판 검토: 해독한 기록의 결정 시점마다 사용자가 고른 것과 AI가 고른 것을 나란히 두고,
/// 보드 승률(앞보기용 연습 상대, 계산 불가는 숫자 없음)을 함께 적는다. 사용자 선택을 정답으로 보지 않는다.
/// 진행 중인 판과 Stelle 판은 읽지 않는다.
/// </summary>
public static class Review
{
    public sealed record Row(string Run, int Seq, int Day, int Hour, string Kind, string Gold, string User, string Ai, bool Same,
        string Now, string AfterUser, string AfterAi, string Why);

    private const int Opponents = 6;
    private const int Seeds = 4;

    public static int Run(Rules rules, EngineFighter fighter, LookaheadAgent agent, string decisionsDir, string outDir, string? dummyJson)
    {
        Directory.CreateDirectory(outDir);
        var rows = new List<Row>();
        var heads = new List<string>();
        var memo = new Dictionary<string, string>();
        foreach (var file in Directory.GetFiles(decisionsDir, "*.jsonl").Order())
        {
            var run = Path.GetFileNameWithoutExtension(file);
            if (OpponentPool.SealedRuns.Contains(run))
                continue;
            var lines = File.ReadAllLines(file).Select(l => JsonDocument.Parse(l).RootElement).ToList();
            var hero = lines.Select(l => l.GetProperty("args")).Where(a => a.ValueKind == JsonValueKind.Object && a.TryGetProperty("selectedHero", out _))
                .Select(a => a.GetProperty("selectedHero").GetString()).FirstOrDefault() ?? "";
            if (hero is "" or "Stelle")
                continue;
            var last = lines.Last(l => l.GetProperty("after").ValueKind == JsonValueKind.Object).GetProperty("after");
            heads.Add($"{run}: {hero}, 마지막 기록 {Int(last, "day")}일 {Int(last, "victories")}승 {Int(last, "defeats")}패");
            foreach (var d in lines)
            {
                var row = One(rules, fighter, agent, run, hero, d, memo);
                if (row != null)
                {
                    rows.Add(row);
                    Console.WriteLine($"{run} {row.Seq} D{row.Day}H{row.Hour} {row.Kind}: 사용자 {row.User} / AI {row.Ai}");
                }
            }
        }
        File.WriteAllText(Path.Combine(outDir, "review.json"), JsonSerializer.Serialize(rows, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(outDir, "review.html"), Html(rows, heads, dummyJson));
        var compared = rows.Count(r => r.Kind != "배치" && r.Ai is not ("(비교 안 함)" or "판단 불가"));
        Console.WriteLine($"검토 {rows.Count}줄, 같은 선택 {rows.Count(r => r.Same && r.Kind != "배치")}/{compared}, 판단 불가 {rows.Count(r => r.Ai == "판단 불가")}");
        return 0;
    }

    private static Row? One(Rules rules, EngineFighter fighter, LookaheadAgent agent, string run, string hero, JsonElement d, Dictionary<string, string> memo)
    {
        var command = d.GetProperty("command").GetString()!;
        if (command is not ("SelectItem" or "SelectSkill" or "SelectEncounter" or "SellCard" or "ReRollSelection" or "ExitCurrentState"))
            return null;
        var restored = rules.FromSnapshot(d.GetProperty("before"), hero);
        if (restored == null)
            return null;
        var s = restored.State;
        var args = d.GetProperty("args");
        var seq = d.GetProperty("seq").GetInt32();
        var gold = $"{s.Gold}";
        GameAction? user = command switch
        {
            "SelectItem" or "SelectSkill" or "SelectEncounter" => Index(restored.OfferIds, Str(args, "instanceId") ?? Str(args, "id")) is var i and >= 0
                ? new GameAction(s.Phase switch { Phase.Choice => "Encounter", Phase.Shop => "Buy", _ => "Pick" }, i) : null,
            "SellCard" => s.Items.FindIndex(x => x.Id == Str(args, "cardId")) is var k and >= 0 ? new GameAction("Sell", k) : null,
            "ReRollSelection" => new GameAction("Reroll"),
            "ExitCurrentState" => new GameAction("Exit"),
            _ => null,
        };
        if (user == null)
            return null;
        // 판매는 고르기 단계 밖에서도 한다. 만남 고르기 중 판매는 AI 비교 없이 보드 승률만 적는다.
        var legal = rules.Legal(s);
        if (s.Phase == Phase.Choice && user.Kind == "Encounter")
        {
            if (s.Offers.Any(o => o.Template == "pvp"))
            {
                if (restored.MissingSockets > 0)
                    return new Row(run, seq, s.Day, s.Hour, "배치", gold, "기록된 배치", "판단 불가", false, "판단 불가", "", "판단 불가",
                        $"칸을 모르는 아이템 {restored.MissingSockets}개가 있어 배치·인접 판정에서 뺌");
                var plan = Placement.Improve(s, c => agent.Evaluate(c, agent.Opponents, agent.Seeds).Value);
                var arranged = plan == null ? s : Arranged(s, plan.Plan);
                return new Row(run, seq, s.Day, s.Hour, "배치", gold, "기록된 배치", plan == null ? "그대로 둠" : string.Join(" / ", plan.Moves),
                    plan == null, Rate(fighter, s, memo), "", Rate(fighter, arranged, memo), "PvP 직전 보드. AI 배치는 손 순서·손↔보관함 맞바꾸기를 찾은 결과");
            }
            if (s.Offers.Count < 2)
                return null;
            var (ai, why) = agent.Recommend(s.Clone(), legal, new Random(seq));
            return new Row(run, seq, s.Day, s.Hour, "만남", gold, Runner.Describe(s, user), Runner.Describe(s, ai), ai == user, "", "", "", why);
        }
        if (s.Phase == Phase.Choice)
        {
            var after = After(rules, s, user);
            return new Row(run, seq, s.Day, s.Hour, "판매", gold, Runner.Describe(s, user), "(비교 안 함)", false,
                Rate(fighter, s, memo), after == null ? "적용 불가" : Rate(fighter, after, memo), "", "만남 고르기 중 판매");
        }
        var (aiTake, aiWhy) = legal.Count == 0 ? (LookaheadAgent.Undecided, "합법 행동 없음") : agent.Recommend(s.Clone(), legal, new Random(seq));
        var userLegal = legal.Contains(user);
        var afterUser = userLegal ? After(rules, s, user) : null;
        var userUnsolved = afterUser != null ? Unsolved : null;
        var afterAi = aiTake.Kind == "Undecided" ? null : After(rules, s, aiTake);
        var aiUnsolved = afterAi != null ? Unsolved : null;
        if (userUnsolved != null || aiUnsolved != null)
            return new Row(run, seq, s.Day, s.Hour, s.Phase == Phase.Shop ? "상점" : "보상", gold, Runner.Describe(s, user), "판단 불가", false,
                Rate(fighter, s, memo), "판단 불가", "판단 불가", $"가상 판이 못 푸는 효과가 섞임: {userUnsolved ?? aiUnsolved}");
        return new Row(run, seq, s.Day, s.Hour, s.Phase == Phase.Shop ? "상점" : "보상", gold,
            Runner.Describe(s, user) + (userLegal ? "" : " (가상 판 규칙상 불가)"),
            aiTake.Kind == "Undecided" ? "계산 불가" : Runner.Describe(s, aiTake), aiTake == user,
            Rate(fighter, s, memo), afterUser == null ? "—" : Rate(fighter, afterUser, memo),
            afterAi == null ? "계산 불가" : Rate(fighter, afterAi, memo), aiWhy);
    }

    private static RunState Arranged(RunState s, string plan)
    {
        var c = s.Clone();
        Placement.Apply(c, plan);
        return c;
    }

    /// <summary>행동을 적용한다. 못 푼 효과가 섞이면 Unsolved에 그 효과 이름을 남긴다.</summary>
    [ThreadStatic]
    private static string? Unsolved;

    private static RunState? After(Rules rules, RunState s, GameAction a)
    {
        try
        {
            var c = s.Clone();
            var before = Spawner.ThreadUnsolved;
            rules.Apply(c, a, LookaheadAgent.NoFight.Instance, new Random(1));
            Unsolved = Spawner.ThreadUnsolved > before ? Spawner.ThreadLastUnsolved : null;
            return c;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Rate(EngineFighter fighter, RunState s, Dictionary<string, string> memo)
    {
        var key = string.Join(",", s.Items.Where(i => i.Section == "Hand").OrderBy(i => i.Socket).Select(i => $"{i.Template}{i.Tier}@{i.Socket}"))
            + "|" + string.Join(",", s.Skills.Select(i => $"{i.Template}{i.Tier}").Order()) + $"|{s.HealthMax}|{s.Day}";
        if (!memo.TryGetValue(key, out var text))
        {
            var e = fighter.WinRate(s, LookaheadAgent.Pool.NearDay(s.Day, Opponents), Seeds, 7000 + s.Day);
            text = e.Mean == null ? "계산 불가" : e.ToString();
            memo[key] = text;
        }
        return text;
    }

    private static int Index(List<string> ids, string? id) => id == null ? -1 : ids.IndexOf(id);

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;

    private static string Html(List<Row> rows, List<string> heads, string? dummyJson)
    {
        static string H(string x) => WebUtility.HtmlEncode(x);
        var sb = new StringBuilder();
        sb.Append("""
            <!DOCTYPE html><html lang="ko"><head><meta charset="utf-8"><title>끝난 판 검토: 사용자 선택과 AI 선택</title>
            <style>
            body{font:14px/1.5 system-ui,"Malgun Gothic",sans-serif;margin:24px;color:#1b1b1b;background:#fafafa}
            h1{font-size:20px}h2{font-size:16px;margin-top:28px}
            table{border-collapse:collapse;width:100%;background:#fff}th,td{border:1px solid #ddd;padding:4px 6px;vertical-align:top}
            th{background:#f0f0f0;position:sticky;top:0}tr.diff td{background:#fff7e6}td.blocked{color:#8a8a8a}
            .note{max-width:960px}.why{color:#555;font-size:12px}
            </style></head><body>
            <h1>끝난 판 검토: 사용자 선택과 AI 선택</h1>
            <div class="note">
            <p>결정 시점마다 기록된 사용자 선택과 AI가 같은 상태에서 고른 것을 나란히 둔다. 주황 줄은 둘이 다른 곳이다. 사용자 선택을 정답으로 보지 않는다.</p>
            <p>승률은 그 보드로 앞보기용 연습 상대(그날에 가까운 6개 보드 × 시드 4)와 싸운 가상 전투의 승률이고 괄호는 95% 구간이다. 심판도 같은 전투 엔진인 가상 판 안의 숫자이고, 실제 게임 승률이 아니다. 엔진이 계산하지 못한 보드는 숫자 없이 「계산 불가」로 적는다.</p>
            <p>「판단 불가」는 가상 판이 못 푸는 효과가 섞였거나 칸을 모르는 아이템이 있어 비교하지 않은 결정이다. 이유 칸에 그 효과 이름을 적었다.</p>
            <p>진행 중인 판과 Stelle 판은 넣지 않았다. 「가상 판 규칙상 불가」는 기록의 가격·골드가 가상 판 규칙과 달라 그 선택을 가상 판에서 재현할 수 없는 경우다.</p>
            </div>
            """);
        if (dummyJson != null && File.Exists(dummyJson))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(dummyJson));
            sb.Append("<h2>날짜별 허수아비 목표(전투 엔진 세션의 dummy-targets.json)</h2><p class=\"note\">")
                .Append(H(doc.RootElement.GetProperty("note").GetString() ?? "")).Append("</p><table><tr><th>날</th><th>보드 수</th><th>10초 피해 중앙값</th><th>10초 피해 상위 25%</th><th>10초 방어 중앙값</th><th>20초 피해 중앙값</th><th>20초 방어 중앙값</th></tr>");
            foreach (var day in doc.RootElement.GetProperty("days").EnumerateArray())
            {
                string V(string n) => day.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble().ToString("0") : "—";
                sb.Append($"<tr><td>{V("day")}</td><td>{V("count")}{(day.TryGetProperty("insufficient", out var ins) && ins.ValueKind == JsonValueKind.True ? " (5건 미만)" : "")}</td><td>{V("damage10sMedian")}</td><td>{V("damage10sP75")}</td><td>{V("defense10sMedian")}</td><td>{V("damage20sMedian")}</td><td>{V("defense20sMedian")}</td></tr>");
            }
            sb.Append("</table>");
        }
        foreach (var group in rows.GroupBy(r => r.Run))
        {
            var head = heads.FirstOrDefault(h => h.StartsWith(group.Key)) ?? group.Key;
            var cmp = group.Where(r => r.Kind != "배치" && r.Ai is not ("(비교 안 함)" or "판단 불가")).ToList();
            sb.Append($"<h2>{H(head)} — 같은 선택 {cmp.Count(r => r.Same)}/{cmp.Count}</h2>");
            sb.Append("<table><tr><th>날·시간</th><th>단계</th><th>골드</th><th>사용자 선택</th><th>AI 선택</th><th>지금 보드 승률</th><th>사용자 선택 뒤</th><th>AI 선택 뒤</th><th>AI 이유</th></tr>");
            foreach (var r in group)
            {
                string Cell(string x) => x is "계산 불가" or "판단 불가" ? $"<td class=\"blocked\">{H(x)}</td>" : $"<td>{H(x)}</td>";
                sb.Append($"<tr class=\"{(r.Same ? "" : "diff")}\"><td>{r.Day}일 {r.Hour}시</td><td>{H(r.Kind)}</td><td>{H(r.Gold)}</td><td>{H(r.User)}</td>{Cell(r.Ai)}{Cell(r.Now)}{Cell(r.AfterUser)}{Cell(r.AfterAi)}<td class=\"why\">{H(r.Why)}</td></tr>");
            }
            sb.Append("</table>");
        }
        sb.Append("</body></html>");
        return sb.ToString();
    }
}
