using System.Text.Json;

namespace RunAi;

/// <summary>
/// 실제 기록의 결정마다 「직전 상태 + 가상 판 규칙」으로 바로 뒤 값을 예측해 실제와 비교한다.
/// 항목별로 맞은 수/잰 수를 낸다. 결정 기록은 decode/decisions.py가 만든다.
/// </summary>
public static class ReplayCheck
{
    public sealed class Tally
    {
        public int Hit, Total;
        public readonly List<string> Misses = [];

        public void Add(bool hit, string? miss = null)
        {
            Total++;
            if (hit)
                Hit++;
            else if (miss != null && Misses.Count < 5)
                Misses.Add(miss);
        }
    }

    public static Dictionary<string, Tally> Measure(GameData data, string decisionsDir)
    {
        var t = new Dictionary<string, Tally>();
        Tally T(string k) => t.TryGetValue(k, out var x) ? x : t[k] = new Tally();
        var rows = DayRowSets(data);
        foreach (var file in Directory.EnumerateFiles(decisionsDir, "*.jsonl").OrderBy(x => x))
        {
            if (OpponentPool.SealedRuns.Contains(Path.GetFileNameWithoutExtension(file)))
                continue;
            foreach (var line in File.ReadLines(file))
            {
                using var doc = JsonDocument.Parse(line);
                var d = doc.RootElement;
                if (d.GetProperty("before").ValueKind != JsonValueKind.Object || !d.TryGetProperty("after", out var a))
                    continue;
                var b = d.GetProperty("before");
                var cmd = d.GetProperty("command").GetString()!;
                var args = d.GetProperty("args");
                var tag = $"{Path.GetFileNameWithoutExtension(file)}#{d.GetProperty("seq").GetInt32()}";
                int G(JsonElement s) => P(s, "Gold");
                var level = P(b, "Level");
                var free = b.GetProperty("rules").TryGetProperty("free", out var f) && f.ValueKind == JsonValueKind.True;
                switch (cmd)
                {
                    case "SelectItem":
                    {
                        var item = Find(b.GetProperty("selection"), args.GetProperty("instanceId").GetString()!);
                        if (item is not { } it || Str(it, "type") is not ("Item" or "Skill"))
                            break;
                        var tier = Array.IndexOf(GameData.Tiers, Str(it, "tier"));
                        var size = GameData.SizeOf(Str(it, "size"));
                        var std = data.CardPrice(Str(it, "template"), Str(it, "type"), size, tier, buy: true);
                        if (!free && b.GetProperty("state").GetString() == "Encounter")
                        {
                            T("가격: 상점 가격이 표준 가격표와 같음").Add(Int(it, "buy") == std, $"{tag} 실제 {Int(it, "buy")} 표 {std}");
                            T("골드: 구매 뒤 골드 = 직전 − 표준 가격").Add(G(a) == G(b) - std, $"{tag} 실제 {G(b)}→{G(a)} 예측 {G(b) - std}");
                            // 할인 규칙(표준가 75% 버림)을 허용하면: 가격이 표준가 또는 할인가.
                            var cut = std * 3 / 4;
                            T("가격: 상점 가격 = 표준가 또는 할인가(75% 버림)").Add(Int(it, "buy") == std || Int(it, "buy") == cut, $"{tag} 실제 {Int(it, "buy")} 표 {std} 할인 {cut}");
                            T("골드: 구매 뒤 골드 = 직전 − 표준가 또는 할인가").Add(G(a) == G(b) - std || G(a) == G(b) - cut, $"{tag} 실제 {G(b)}→{G(a)} 표 {std} 할인 {cut}");
                            // 기록값 기준: 상점에 적힌 가격을 그대로 냈는가(규칙이 아니라 골드 계산만 봄).
                            if (Int(it, "buy") is { } shown)
                                T("골드(기록값 기준): 구매 뒤 골드 = 직전 − 상점에 적힌 가격").Add(G(a) == G(b) - shown, $"{tag} 실제 {G(b)}→{G(a)} 적힌 값 {shown}");
                        }
                        // 합법성: 돈이 되고(무료 제외), 손이나 보관함에 들어갈 칸이 있거나 합칠 수 있음.
                        var afford = free || G(b) >= (Int(it, "buy") ?? std);
                        var fits = Str(it, "type") == "Skill" || HasRoom(b, size, level) || CanFuse(b, it);
                        T("합법: 산 아이템이 규칙상 살 수 있음(돈·칸)").Add(afford && fits, $"{tag} 돈 {afford} 칸 {fits}");
                        break;
                    }
                    case "SellCard":
                    {
                        var item = Find(b.GetProperty("items"), args.GetProperty("cardId").GetString()!);
                        if (item is not { } it)
                            break;
                        var std = data.CardPrice(Str(it, "template"), "Item", GameData.SizeOf(Str(it, "size")), Array.IndexOf(GameData.Tiers, Str(it, "tier")), buy: false);
                        T("골드: 판매 뒤 골드 = 직전 + 표준 판매가").Add(G(a) == G(b) + std, $"{tag} 실제 {G(b)}→{G(a)} 예측 {G(b) + std}");
                        if (Int(it, "sell") is { } shownSell)
                            T("골드(기록값 기준): 판매 뒤 골드 = 직전 + 카드에 적힌 판매가").Add(G(a) == G(b) + shownSell, $"{tag} 실제 {G(b)}→{G(a)} 적힌 값 {shownSell}");
                        T("합법: 판 카드가 보유 아이템임").Add(Str(it, "type") == "Item", tag);
                        break;
                    }
                    case "ReRollSelection":
                    {
                        var rr = b.GetProperty("rules").GetProperty("reroll");
                        var start = rr.ValueKind == JsonValueKind.Object && rr.TryGetProperty("StartingCost", out var sc) ? sc.GetInt32() : -1;
                        T("골드: 새로고침 뒤 골드 = 직전 − 시작 비용").Add(G(a) == G(b) - start, $"{tag} 실제 {G(b)}→{G(a)} 예측 {G(b) - start}");
                        T("합법: 새로고침할 돈이 있음").Add(G(b) >= start, tag);
                        var shownCost = Int(b, "reroll_cost");
                        if (shownCost is { } sc2)
                            T("골드(기록값 기준): 새로고침 뒤 골드 = 직전 − 기록된 지금 비용").Add(G(a) == G(b) - sc2, $"{tag} 실제 {G(b)}→{G(a)} 적힌 값 {sc2}");
                        break;
                    }
                    case "MoveItem":
                    {
                        var section = args.GetProperty("targetSection").GetString();
                        var sockets = args.GetProperty("desiredSockets").EnumerateArray().Select(x => int.Parse(x.GetString()![7..])).ToList();
                        var allowed = section == "Hand" ? Rules.UnlockedSockets(level) : Enumerable.Range(0, Rules.StashSockets).ToArray();
                        T("합법: 옮긴 칸이 레벨별 열린 칸 안").Add(sockets.All(allowed.Contains), $"{tag} Lv{level} {section} {string.Join(",", sockets)}");
                        break;
                    }
                    case "SelectEncounter":
                    {
                        var chosen = Find(b.GetProperty("selection"), args.GetProperty("id").GetString()!);
                        if (b.GetProperty("state").GetString() == "Choice" && chosen is { } c && Str(c, "template") is { Length: > 0 } tpl
                            && data.HasCard(tpl) && GameData.Str(data.Card(tpl), "Type") is "EventEncounter" or "CombatEncounter" or "PedestalEncounter")
                        {
                            var day = Math.Clamp(P(b, "day", top: true), 1, rows.Keys.Max());
                            T("선택지: 고른 만남이 그날 만남 묶음(day_hours)에 있음").Add(rows[day].Contains(tpl.ToLowerInvariant()), $"{tag} D{day} {GameData.Str(data.Card(tpl), "InternalName")}");
                        }
                        // PvP 뒤 날이 바뀌면 수입만큼 골드가 는다.
                        if (P(a, "day", top: true) == P(b, "day", top: true) + 1)
                        {
                            var income = P(b, "Income");
                            T("골드: 다음 날 시작 골드 = 직전 + 수입").Add(G(a) == G(b) + income, $"{tag} 실제 {G(b)}→{G(a)} 수입 {income}");
                            var lost = P(a, "defeats", top: true) > P(b, "defeats", top: true);
                            if (lost)
                            {
                                var predicted = P(b, "Prestige") - P(b, "day", top: true);
                                if (predicted <= 0)
                                    predicted = 1;
                                T("명성: PvP 패배 뒤 명성 = 직전 − 날짜(0 이하면 1)").Add(P(a, "Prestige") == predicted, $"{tag} 실제 {P(b, "Prestige")}→{P(a, "Prestige")} 예측 {predicted}");
                            }
                        }
                        break;
                    }
                    case "ExitCurrentState":
                    {
                        var exit = b.GetProperty("rules").TryGetProperty("exit", out var e) && e.ValueKind == JsonValueKind.True;
                        T("합법: 나가기가 허용된 단계").Add(exit || b.GetProperty("selection").GetArrayLength() == 0, tag);
                        break;
                    }
                }
                // 레벨: 직전 (레벨, 경험치) + 이번에 얻은 경험치 → 레벨업 규칙 예측.
                var gained = 0;
                if (d.TryGetProperty("event_details", out var evs))
                    foreach (var e in evs.EnumerateArray())
                        if (e.GetProperty("t").GetString() == "PlayerExperienceGained")
                            gained += e.GetProperty("Amount").GetInt32();
                if (gained > 0 || P(a, "Level") != level)
                {
                    var (pl, px) = (level, P(b, "Experience") + gained);
                    while (px >= Rules.XpPerLevel)
                    {
                        px -= Rules.XpPerLevel;
                        pl++;
                    }
                    T("레벨: 경험치를 얻은 뒤 레벨").Add(pl == P(a, "Level"), $"{tag} Lv{level} xp{P(b, "Experience")}+{gained} → 실제 Lv{P(a, "Level")} xp{P(a, "Experience")} 예측 Lv{pl} xp{px}");
                    if (P(a, "Level") != level)
                    {
                        var hp = Rules.HealthByLevel[Math.Min(P(a, "Level"), Rules.HealthByLevel.Length - 1)];
                        T("체력: 레벨업 뒤 최대 체력 ≥ 레벨 표 값").Add(P(a, "HealthMax") >= hp, $"{tag} Lv{P(a, "Level")} 실제 {P(a, "HealthMax")} 표 {hp}");
                    }
                }
            }
        }
        return t;
    }

    public static int Run(GameData data, string decisionsDir)
    {
        var t = Measure(data, decisionsDir);
        Console.WriteLine("| 항목 | 맞음 | 잰 수 | 비율 | 95% 구간 |");
        Console.WriteLine("|---|---|---|---|---|");
        foreach (var (k, v) in t.OrderBy(x => x.Key))
        {
            var (lo, hi) = Stats.Wilson(v.Hit, v.Total);
            Console.WriteLine($"| {k} | {v.Hit} | {v.Total} | {(double)v.Hit / v.Total:P1} | {lo:P0}~{hi:P0} |");
        }
        Console.WriteLine();
        foreach (var (k, v) in t.Where(x => x.Value.Misses.Count > 0).OrderBy(x => x.Key))
            Console.WriteLine($"- {k}: " + string.Join(" / ", v.Misses.Take(3)));
        return 0;
    }

    private static Dictionary<int, HashSet<string>> DayRowSets(GameData data) =>
        data.DayRows.ToDictionary(x => x.Key, x => x.Value.SelectMany(r => r).ToHashSet());

    private static int P(JsonElement s, string key, bool top = false)
    {
        var holder = top ? s : s.GetProperty("player");
        var k = top ? key : key;
        return holder.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
    }

    private static JsonElement? Find(JsonElement list, string id)
    {
        foreach (var x in list.EnumerateArray())
            if (Str(x, "id") == id)
                return x;
        return null;
    }

    private static string Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static int? Int(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static bool HasRoom(JsonElement b, int size, int level)
    {
        foreach (var (section, sockets) in new[] { ("Hand", Rules.UnlockedSockets(level)), ("Stash", Enumerable.Range(0, Rules.StashSockets).ToArray()) })
        {
            var used = new HashSet<int>();
            foreach (var it in b.GetProperty("items").EnumerateArray())
                if (Str(it, "section") == section && Str(it, "socket").StartsWith("Socket_"))
                {
                    var start = int.Parse(Str(it, "socket")[7..]);
                    for (var k = 0; k < GameData.SizeOf(Str(it, "size")); k++)
                        used.Add(start + k);
                }
            if (sockets.Any(st => Enumerable.Range(st, size).All(x => sockets.Contains(x) && !used.Contains(x))))
                return true;
        }
        return false;
    }

    private static bool CanFuse(JsonElement b, JsonElement it) =>
        b.GetProperty("items").EnumerateArray().Any(x => Str(x, "template") == Str(it, "template") && Str(x, "tier") == Str(it, "tier"));
}

public static class Stats
{
    /// <summary>윌슨 점수 95% 구간.</summary>
    public static (double Low, double High) Wilson(int hits, int n)
    {
        if (n == 0)
            return (0, 1);
        const double z = 1.959964;
        var p = (double)hits / n;
        var denom = 1 + z * z / n;
        var center = (p + z * z / (2 * n)) / denom;
        var half = z * Math.Sqrt(p * (1 - p) / n + z * z / (4.0 * n * n)) / denom;
        return (Math.Max(0, center - half), Math.Min(1, center + half));
    }
}
