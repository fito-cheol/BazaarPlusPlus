using System.Text.Encodings.Web;
using System.Text.Json;
using CombatSim.Cli;
using CombatSim.Core;

var root = FindRoot();
var local = Path.Combine(root, "local");
var game = Environment.GetEnvironmentVariable("BAZAAR_GAME_PATH")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tempo Launcher - Beta", "game");
var cardVersions = new Dictionary<long, JsonElement>();
var json = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

switch (args.FirstOrDefault())
{
    case "extract":
        Extract();
        return 0;
    case "log":
        foreach (var set in new[] { "dev", "test", "extra", "holdout" })
            foreach (var id in Split(set))
            {
                var (battle, actual) = Load(id);
                File.WriteAllLines(Path.Combine(local, set, id + ".log"), ReplayLog.Render(battle, actual));
            }
        return 0;
    case "diverge":
        Diverge(args.Skip(1).FirstOrDefault());
        return 0;
    case "score":
        return Score(args.Skip(1).FirstOrDefault() ?? "dev");
    case "dummy":
        DummyTargets();
        return 0;
    case "coverage":
        Coverage();
        return 0;
    case "fresh":
        return Fresh();
    case "ablation":
        return RunAblation(args[1], args[2], args.Length > 3 ? int.Parse(args[3]) : 200, args.Length > 4 ? args[4] : "PO");
    default:
        Console.Error.WriteLine("사용법: extract | log | diverge [전투 앞글자] | score [dev|test|extra|holdout] | fresh | dummy | coverage");
        return 2;
}

void Extract()
{
    Directory.CreateDirectory(local);
    var data = Path.Combine(local, "GameData.db");
    // 설치본의 StreamingAssets 파일은 출시 때 판이라 카드가 빠져 있다. 게임이 내려받은 최신 캐시를 복사해 쓴다.
    File.Copy(
        Environment.GetEnvironmentVariable("BAZAAR_GAMEDATA_DB")
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                "AppData", "LocalLow", "Tempo Storm", "The Bazaar", "prod", "cache", "GameData.db"),
        data, overwrite: true);
    // 카드 자료는 게임이 받은 시각(파일 수정 시각)으로 이름을 붙여 판마다 보관한다.
    // 전투는 저장된 시각에 쓰이던 판으로 계산한다(가장 오래된 판은 0.json).
    var since = new DateTimeOffset(File.GetLastWriteTimeUtc(data)).ToUnixTimeMilliseconds();
    Directory.CreateDirectory(Path.Combine(local, "cards"));
    var versionPath = Path.Combine(local, "cards", Directory.EnumerateFiles(Path.Combine(local, "cards")).Any() ? $"{since}.json" : "0.json");
    Console.WriteLine($"카드 {Extractor.ExtractCards(data, versionPath)}장 → {Path.GetFileName(versionPath)}");
    foreach (var set in new[] { "dev", "test", "extra" })
        ExtractSet(set);
}

void ExtractSet(string set)
{
    using var db = Extractor.OpenReadOnly(Path.Combine(game, "BazaarPlusPlusV6", "bazaarplusplus.db"));
    Directory.CreateDirectory(Path.Combine(local, set));
    foreach (var id in Split(set))
    {
        var (battle, actual) = Extractor.ReadBattle(
            id, Path.Combine(game, "BazaarPlusPlusV6", "CombatReplays", id + ".payload.mpack.gz"), db, CardsAt);
        File.WriteAllText(Path.Combine(local, set, id + ".battle.json"), JsonSerializer.Serialize(battle, json));
        File.WriteAllText(Path.Combine(local, set, id + ".actual.json"), JsonSerializer.Serialize(actual, json));
    }
    Console.WriteLine($"{set} 전투 {Split(set).Count}건");
}

JsonElement CardsAt(long recordedAtMs)
{
    if (cardVersions.Count == 0)
        foreach (var file in Directory.EnumerateFiles(Path.Combine(local, "cards"), "*.json"))
            cardVersions[long.Parse(Path.GetFileNameWithoutExtension(file))] =
                JsonDocument.Parse(File.ReadAllBytes(file)).RootElement;
    return cardVersions.Where(v => v.Key <= recordedAtMs).MaxBy(v => v.Key).Value;
}

// 모든 아이템·스킬을 등급·인챈트별로 한 장씩 허수아비와 싸우게 해 막히는 이유를 센다.
void Coverage()
{
    var cards = CardsAt(long.MaxValue);
    var total = new Dictionary<string, int>();
    var blocked = new Dictionary<string, List<(string Reason, string Name)>>();
    Dictionary<string, int> Stats() => new() { ["Health"] = 20000, ["HealthMax"] = 20000, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 };
    foreach (var card in cards.EnumerateObject())
    {
        var d = card.Value;
        var type = d.GetProperty("Type").GetString()!;
        if (type is not ("Item" or "Skill"))
            continue;
        var heroes = d.GetProperty("Heroes").EnumerateArray().Select(h => h.GetString()!).ToList();
        var group = heroes.Contains("Jules") ? "Jules" : "그 밖";
        var attributes = new Dictionary<string, int>();
        string? tierName = null;
        foreach (var tier in new[] { "Bronze", "Silver", "Gold", "Diamond", "Legendary" })
            if (d.GetProperty("Tiers").TryGetProperty(tier, out var t))
            {
                tierName = tier;
                foreach (var a in t.GetProperty("Attributes").EnumerateObject())
                    attributes[a.Name] = (int)a.Value.GetDouble();
            }
        if (tierName == null)
            continue;
        if (attributes.TryGetValue("CooldownMax", out var cooldown))
            attributes["Cooldown"] = cooldown;
        if (attributes.TryGetValue("AmmoMax", out var ammo))
            attributes["Ammo"] = ammo;
        var name = d.GetProperty("InternalName").GetString()!;
        List<string> Read(string key) => d.GetProperty(key).EnumerateArray().Select(x => x.GetString()!).ToList();
        CardData Make(string id, bool player, int socket) => new()
        {
            Id = id, Template = card.Name, Name = name, Type = type, IsPlayer = player, Section = "Hand",
            Socket = type == "Item" ? socket : -1, Size = d.GetProperty("Size").GetString()!, Tier = tierName,
            Tags = Read("Tags"), HiddenTags = Read("HiddenTags"), Heroes = heroes, Attrs = new(attributes),
        };
        var battle = new BattleData
        {
            Id = name, Day = 5, PlayerHero = "Jules", OpponentHero = "Jules", Player = Stats(), Opponent = Stats(),
            Cards = [Make("a", true, 0), Make("b", true, 5), Make("c", false, 0)],
        };
        total[group] = total.GetValueOrDefault(group) + 1;
        SimulationResult result;
        try
        {
            result = Engine.Simulate(battle, cards, 1);
        }
        catch (Exception e)
        {
            Console.WriteLine($"오류 {name}: {e.GetType().Name} {e.Message}");
            continue;
        }
        if (result.Outcome == Outcome.Unsupported)
            (blocked.TryGetValue(group, out var list) ? list : blocked[group] = []).Add((result.Reason!, name));
    }
    foreach (var (group, list) in blocked)
    {
        Console.WriteLine($"== {group}: {total[group]}장 중 {list.Count}장에서 막힘");
        foreach (var reason in list.GroupBy(x => x.Reason).OrderByDescending(g => g.Count()))
            Console.WriteLine($"{reason.Count(),4} {reason.Key}  예: {string.Join(", ", reason.Take(3).Select(x => x.Name))}");
    }
}

int Score(string set)
{
    var output = Path.Combine(local, set + "-score.json");
    if (set is "test" or "holdout" && File.Exists(output))
    {
        Console.Error.WriteLine("시험용은 한 번만 잰다. 이미 결과가 있다: " + output);
        return 3;
    }
    if (set == "holdout")
        ExtractSet(set);
    var rows = new List<Prediction>();
    foreach (var id in Split(set))
    {
        var (battle, actual) = Load(id);
        var cards = CardsAt(battle.RecordedAtMs);
        var row = Scorer.Predict(battle, actual, cards);
        rows.Add(row);
        Comparer.Divergence? divergence = null;
        string? compareError = null;
        try
        {
            divergence = new Comparer(battle, actual, cards).FirstDivergence();
        }
        catch (ArgumentOutOfRangeException e)
        {
            // 대조는 참고용이다. 한 전투의 대조가 실패해도 승패 예측 채점은 이어 간다.
            compareError = $"대조 오류({e.GetType().Name}, {e.TargetSite?.DeclaringType?.Name}.{e.TargetSite?.Name})";
            Console.Error.WriteLine($"{id[..4]} {e}");
        }
        Console.WriteLine($"{id[..4]} 실제 {(row.ActualWin ? "승" : "패")} {row.ActualFrames / 20.0:F1}초 | "
            + (row.Computable
                ? $"예측 {(row.PredictedWin ? "승" : "패")} 승률 {row.WinRate:P0} {row.Frames / 20.0:F1}초({row.Low / 20.0:F1}~{row.High / 20.0:F1}) {(row.Correct ? "일치" : "불일치")}"
                : "계산 불가")
            + (row.SingleTierRuns > 0 ? $" | 등급 가정 하나 {row.SingleTierRuns}시드" : "")
            + (row.Reasons.Count > 0 ? $" | 막힌 비율 {row.UnsupportedRate:P0}: {string.Join(", ", row.Reasons)}" : "")
            + " | 기록 대조: " + (compareError ?? (divergence == null ? "끝까지 일치" : $"{divergence.Frame}프레임에서 어긋남")));
        foreach (var line in divergence?.Differences.Take(5).Concat(divergence.Trace.Where(t => t.StartsWith($"@{divergence.Frame} ")).Take(8)) ?? [])
            Console.WriteLine("       " + line);
    }
    var computable = rows.Count(r => r.Computable);
    var correct = rows.Count(r => r.Correct);
    var baseline = rows.Count(r => r.ActualWin);
    Print("계산 가능", computable, rows.Count);
    Print("승패 일치(계산 가능한 것)", correct, computable);
    Print("승패 일치(전체)", correct, rows.Count);
    Print("비교 기준: 항상 승리", baseline, rows.Count);
    File.WriteAllText(output, JsonSerializer.Serialize(rows, json));
    return 0;

    static void Print(string name, int hits, int total)
    {
        var (low, high) = Scorer.Wilson(hits, total);
        Console.WriteLine($"{name}: {hits}/{total} = {(total == 0 ? 0 : (double)hits / total):P1} (95% 구간 {low:P0}~{high:P0})");
    }
}

void Diverge(string? only)
{
    foreach (var id in new[] { "dev", "test", "extra", "holdout" }.SelectMany(Split).Where(x => only == null || x.StartsWith(only)))
    {
        var (battle, actual) = Load(id);
        var d = new Comparer(battle, actual, CardsAt(battle.RecordedAtMs)).FirstDivergence();
        Console.WriteLine($"== {id[..4]} 실제 {(actual.PlayerWon ? "승" : "패")} {actual.FrameCount}프레임: "
            + (d == null ? "끝까지 일치" : $"@{d.Frame} 어긋남, 계산 결과 {d.Result.Outcome} {d.Result.Frames} {d.Result.Reason}"));
        foreach (var line in d?.Differences.Take(only == null ? 4 : 30) ?? [])
            Console.WriteLine("   " + line);
        // 변신이 나온 전투는 모르는 가정 8가지를 기록과 하나씩 대조한다. 맞는 조합이 그 가정의 첫 근거가 된다.
        if (Engine.Simulate(battle, CardsAt(battle.RecordedAtMs), 1).Transformed)
            foreach (var assumption in TransformAssumption.All)
            {
                var t = new Comparer(battle, actual, CardsAt(battle.RecordedAtMs), assumption).FirstDivergence();
                Console.WriteLine($"   변신 가정 [{assumption}]: " + (t == null ? "끝까지 일치" : $"@{t.Frame} 어긋남"));
            }
        if (only != null)
            foreach (var line in d?.Trace ?? [])
                Console.WriteLine("   " + line);
    }
}

// 허수아비 계산: 저장된 전투의 양쪽 보드를 허수아비와 싸우게 해서 게임 날짜(Day)별 목표를 낸다.
// 결과에는 전투 id 앞 4자리, 날짜, 수치만 넣고 이름·계정은 넣지 않는다.
void DummyTargets()
{
    const int seconds = 30;
    var marks = new[] { 10, 20 };
    var boards = new List<Dictionary<string, object?>>();
    foreach (var id in new[] { "dev", "test", "extra", "holdout" }.SelectMany(Split))
    {
        var (battle, _) = Load(id);
        var cards = CardsAt(battle.RecordedAtMs);
        foreach (var side in new[] { "player", "opponent" })
        {
            var result = Dummy.Measure(Dummy.Board(battle, side == "player"), cards, seconds, runs: 50);
            boards.Add(new()
            {
                ["battle"] = id[..4],
                ["side"] = side,
                ["day"] = battle.Day,
                ["unsupported"] = result.Unsupported,
                ["curve"] = result.Curve,
            });
            Console.WriteLine($"{id[..4]} {side} {battle.Day}일차 "
                + (result.Unsupported ?? $"10초 피해 {result.Curve[9].DamageMean:F0} 방어 {result.Curve[9].DefenseMean:F0}"));
        }
    }
    // 날짜별 목표: 상대 보드만 쓴다(내가 이겨야 할 상대의 힘). 계산 불가는 빼고 건수에 적는다.
    var targets = boards.Where(b => (string)b["side"]! == "opponent").GroupBy(b => (int)b["day"]!).OrderBy(g => g.Key)
        .Select(g =>
        {
            var ok = g.Where(b => b["unsupported"] == null).Select(b => (List<DummySecond>)b["curve"]!).ToList();
            var row = new Dictionary<string, object?>
            {
                ["day"] = g.Key,
                ["count"] = ok.Count,
                ["unsupported"] = g.Count() - ok.Count,
                ["insufficient"] = ok.Count < 5,
            };
            foreach (var m in marks)
                foreach (var (name, pick) in new (string, Func<DummySecond, double>)[] { ("damage", c => c.DamageMean), ("defense", c => c.DefenseMean) })
                {
                    var values = ok.Select(c => (int)Math.Round(pick(c[m - 1]))).Order().ToList();
                    row[$"{name}{m}sMedian"] = Dummy.Percentile(values, 0.5);
                    row[$"{name}{m}sP75"] = Dummy.Percentile(values, 0.75);
                }
            return row;
        }).ToList();
    var camel = new JsonSerializerOptions(json) { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    File.WriteAllText(Path.Combine(local, "dummy-boards.json"), JsonSerializer.Serialize(boards, camel));
    File.WriteAllText(Path.Combine(root, "dummy-targets.json"), JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["note"] = "허수아비(행동 없음, 쓰러지지 않음, 최대 체력은 그 전투의 실제 상대 최대 체력) 상대로 잰 상대 보드의 누적 피해·방어(회복+방어막). 모래폭풍 피해 제외. 상대 방해(감속·빙결·파괴) 미반영. 5건 미만은 insufficient=true.",
        ["seconds"] = seconds,
        ["runs"] = 50,
        ["days"] = targets,
    }, camel));
    foreach (var t in targets)
        Console.WriteLine($"{t["day"]}일차 {t["count"]}건{((bool)t["insufficient"]! ? "(표본 부족)" : "")} 20초 피해 중앙 {t["damage20sMedian"]} 위25% {t["damage20sP75"]} | 방어 중앙 {t["defense20sMedian"]} 위25% {t["defense20sP75"]}");
}

(BattleData, ActualBattle) Load(string id)
{
    var set = new[] { "test", "extra", "holdout" }.FirstOrDefault(x => Split(x).Contains(id)) ?? "dev";
    return (
        JsonSerializer.Deserialize<BattleData>(File.ReadAllText(Path.Combine(local, set, id + ".battle.json")))!,
        JsonSerializer.Deserialize<ActualBattle>(File.ReadAllText(Path.Combine(local, set, id + ".actual.json")))!);
}

// 엔진을 고칠 때 보지 않은 전투(seen-battles.json에 없는 것)만 채점한다. 기록 폴더와 게임 자료는 읽기만 한다.
int Fresh()
{
    using var seenFile = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "seen-battles.json")));
    var seen = seenFile.RootElement.GetProperty("seen").EnumerateArray().Select(e => e.GetString()!).ToHashSet();
    var replays = Path.Combine(game, "BazaarPlusPlusV6", "CombatReplays");
    var ids = new List<string>();
    using (var db = Extractor.OpenReadOnly(Path.Combine(game, "BazaarPlusPlusV6", "bazaarplusplus.db")))
    {
        using var command = db.CreateCommand();
        command.CommandText = "select battle_id from battles order by recorded_at_ms";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            ids.Add(reader.GetString(0));
    }
    var fresh = ids.Where(id => !seen.Contains(id) && File.Exists(Path.Combine(replays, id + ".payload.mpack.gz"))).ToList();
    var commit = Environment.GetEnvironmentVariable("COMBAT_SIM_COMMIT") ?? GitHead();
    Console.WriteLine($"엔진 커밋 {commit} | 기록 전체 {ids.Count}건, 본 전투 {seen.Count}건, 안 본 전투(재생 기록 있음) {fresh.Count}건");
    if (fresh.Count == 0)
        return 0;
    // 게임이 새 카드 자료를 받았으면 그 판을 하나 더 보관한다(게임 캐시는 복사만 한다).
    var cache = Environment.GetEnvironmentVariable("BAZAAR_GAMEDATA_DB")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "Tempo Storm", "The Bazaar", "prod", "cache", "GameData.db");
    var since = new DateTimeOffset(File.GetLastWriteTimeUtc(cache)).ToUnixTimeMilliseconds();
    var versions = Directory.EnumerateFiles(Path.Combine(local, "cards"), "*.json").Select(f => long.Parse(Path.GetFileNameWithoutExtension(f))).ToList();
    if (versions.Max() < since && File.GetLastWriteTimeUtc(cache) > File.GetLastWriteTimeUtc(Path.Combine(local, "GameData.db")))
    {
        File.Copy(cache, Path.Combine(local, "GameData.db"), overwrite: true);
        Console.WriteLine($"새 카드 자료 {Extractor.ExtractCards(Path.Combine(local, "GameData.db"), Path.Combine(local, "cards", $"{since}.json"))}장 → {since}.json");
        cardVersions.Clear();
    }
    Directory.CreateDirectory(Path.Combine(local, "fresh"));
    var rows = new List<(string Id, Prediction Row, string Replay)>();
    using (var db = Extractor.OpenReadOnly(Path.Combine(game, "BazaarPlusPlusV6", "bazaarplusplus.db")))
        foreach (var id in fresh)
        {
            var (battle, actual) = Extractor.ReadBattle(id, Path.Combine(replays, id + ".payload.mpack.gz"), db, CardsAt);
            File.WriteAllText(Path.Combine(local, "fresh", id + ".battle.json"), JsonSerializer.Serialize(battle, json));
            File.WriteAllText(Path.Combine(local, "fresh", id + ".actual.json"), JsonSerializer.Serialize(actual, json));
            var cards = CardsAt(battle.RecordedAtMs);
            var row = Scorer.Predict(battle, actual, cards);
            string replay;
            try
            {
                var d = new Comparer(battle, actual, cards).FirstDivergence();
                replay = d == null ? "끝까지 일치" : $"{d.Frame}프레임에서 어긋남";
            }
            catch (Exception e) when (e is ArgumentOutOfRangeException or UnsupportedEffectException)
            {
                replay = $"대조 오류({e.GetType().Name})";
            }
            rows.Add((id, row, replay));
            Console.WriteLine($"{id[..4]} 실제 {(row.ActualWin ? "승" : "패")} | "
                + (row.Computable
                    ? $"예측 {(row.PredictedWin ? "승" : "패")} 승률 {row.WinRate:P0}(조합 범위 {row.MinWinRate:P0}~{row.MaxWinRate:P0}) {(row.Correct ? "일치" : "불일치")}"
                    : $"판단 불가({string.Join(", ", row.Reasons)})")
                + (row.SingleTierRuns > 0 ? $" | 등급 가정 하나 {row.SingleTierRuns}시드" : "")
                + " | 기록 대조: " + replay);
        }
    var decided = rows.Where(r => r.Row.Computable).ToList();
    Console.WriteLine($"전투 {rows.Count}건 | 판단 불가 {rows.Count - decided.Count}건 | 등급 가정 하나로 판정 {decided.Count(r => r.Row.SingleTierRuns > 0)}건 | 승패 일치 {decided.Count(r => r.Row.Correct)}/{decided.Count}(판단한 것만) | 기록과 끝까지 일치 {rows.Count(r => r.Replay == "끝까지 일치")}/{rows.Count}");
    File.WriteAllText(Path.Combine(local, $"fresh-score-{DateTime.Now:yyyyMMdd-HHmm}.json"), JsonSerializer.Serialize(new
    {
        commit,
        battles = rows.Count,
        undecided = rows.Count - decided.Count,
        singleTier = decided.Count(r => r.Row.SingleTierRuns > 0),
        correct = decided.Count(r => r.Row.Correct),
        decided = decided.Count,
        replayMatched = rows.Count(r => r.Replay == "끝까지 일치"),
        rows = rows.Select(r => new { r.Id, r.Row, r.Replay }),
    }, json));
    return 0;
}

// 실험 1: 전투 목록(줄마다 「전투id 판 날짜」)의 전투마다 조건별 승률을 재어 JSON으로 쓴다.
int RunAblation(string listPath, string outPath, int seeds, string sides)
{
    var rows = new List<object>();
    foreach (var line in File.ReadAllLines(listPath).Where(l => l.Trim() != ""))
    {
        var parts = line.Split(' ');
        var (battle, actual) = Load(parts[0]);
        var cards = CardsAt(battle.RecordedAtMs);
        var conditions = new List<(string Name, Func<int, (BattleData B, object? S)> Make, int Seeds)>
        {
        };
        if (sides.Contains('P'))
            conditions.Add(("0", _ => (battle, null), 200));
        foreach (var (side, player) in new[] { ("P", true), ("O", false) }.Where(x => sides.Contains(x.Item1)))
        {
            conditions.Add(($"{side}1", _ => { var b = Ablation.Copy(battle); return (b, Ablation.RemoveEnchant(b, cards, player)); }, 200));
            conditions.Add(($"{side}2", _ => { var b = Ablation.Copy(battle); return (b, Ablation.RemoveGrowth(b, cards, player)); }, 200));
            // 스킬 절반: 무작위 20가지 × 시드 10개 = 200번
            conditions.Add(($"{side}3", k => { var b = Ablation.Copy(battle); return (b, Ablation.RemoveHalfSkills(b, player, new Random(1000 + k))); }, 20));
            conditions.Add(($"{side}4", k =>
            {
                var b = Ablation.Copy(battle);
                var s1 = Ablation.RemoveEnchant(b, cards, player);
                var s2 = Ablation.RemoveGrowth(b, cards, player);
                var s3 = Ablation.RemoveHalfSkills(b, player, new Random(1000 + k));
                return (b, new { s1, s2, s3 });
            }, 20));
        }
        foreach (var (name, make, variants) in conditions)
        {
            var runs = new List<(int Variant, int Seed)>();
            // 시드 수 seeds. 스킬 절반은 무작위 20가지(seeds가 20보다 작으면 seeds가지)에 나눠 돌린다.
            if (variants == 200)
                runs.AddRange(Enumerable.Range(0, seeds).Select(s => (0, s)));
            else
            {
                var kinds = Math.Min(20, seeds);
                for (var k = 0; k < kinds; k++)
                    runs.AddRange(Enumerable.Range(0, Math.Max(1, seeds / kinds)).Select(s => (k, s)));
            }
            var boards = runs.Select(r => r.Variant).Distinct().ToDictionary(k => k, k => make(k));
            var outcomes = new Outcome[runs.Count];
            Parallel.For(0, runs.Count, i => outcomes[i] = Engine.Simulate(boards[runs[i].Variant].B, cards, runs[i].Seed).Outcome);
            var valid = outcomes.Count(o => o != Outcome.Unsupported);
            var wins = outcomes.Count(o => o == Outcome.PlayerWins);
            rows.Add(new { id = parts[0], run = parts[1], day = int.Parse(parts[2]), actualWin = actual.PlayerWon, cond = name,
                runs = runs.Count, valid, wins, stats = boards[0].S });
        }
        Console.WriteLine($"{parts[0][..4]} 끝");
    }
    File.WriteAllText(outPath, JsonSerializer.Serialize(rows, json));
    return 0;
}

string GitHead()
{
    try
    {
        using var git = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", "rev-parse --short HEAD")
        {
            RedirectStandardOutput = true, WorkingDirectory = root,
        })!;
        var head = git.StandardOutput.ReadToEnd().Trim();
        git.WaitForExit();
        return head;
    }
    catch (System.ComponentModel.Win32Exception)
    {
        return "알 수 없음";
    }
}

List<string> Split(string set)
{
    using var split = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, set is "extra" or "holdout" ? set + ".json" : "split.json")));
    return split.RootElement.GetProperty(set).EnumerateArray().Select(e => e.GetString()!).ToList();
}

static string FindRoot()
{
    // 다른 폴더로 빌드한 실행 파일은 COMBAT_SIM_ROOT로 tools/combat-sim 위치를 받는다.
    if (Environment.GetEnvironmentVariable("COMBAT_SIM_ROOT") is { Length: > 0 } fixedRoot)
        return fixedRoot;
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, "split.json")))
            return dir.FullName;
    throw new DirectoryNotFoundException("split.json이 있는 tools/combat-sim 폴더를 찾지 못했습니다.");
}
