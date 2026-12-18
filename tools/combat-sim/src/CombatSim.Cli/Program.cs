using System.Text.Encodings.Web;
using System.Text.Json;
using CombatSim.Cli;
using CombatSim.Core;

var root = FindRoot();
var local = Path.Combine(root, "local");
var game = Environment.GetEnvironmentVariable("BAZAAR_GAME_PATH")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tempo Launcher - Beta", "game");
var json = new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

switch (args.FirstOrDefault())
{
    case "extract":
        Extract();
        return 0;
    case "log":
        foreach (var id in Split("dev"))
        {
            var (battle, actual) = Load(id);
            File.WriteAllLines(Path.Combine(local, "dev", id + ".log"), ReplayLog.Render(battle, actual));
        }
        return 0;
    case "diverge":
        Diverge(args.Skip(1).FirstOrDefault());
        return 0;
    case "score":
        return Score(args.Skip(1).FirstOrDefault() ?? "dev");
    case "coverage":
        Coverage();
        return 0;
    default:
        Console.Error.WriteLine("사용법: extract | log | diverge [전투 앞글자] | score [dev|test|extra] | coverage");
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
    var cardsPath = Path.Combine(local, "cards.json");
    Console.WriteLine($"카드 {Extractor.ExtractCards(data, cardsPath)}장");
    using var cards = JsonDocument.Parse(File.ReadAllBytes(cardsPath));
    using var db = Extractor.OpenReadOnly(Path.Combine(game, "BazaarPlusPlusV6", "bazaarplusplus.db"));
    foreach (var set in new[] { "dev", "test", "extra" })
    {
        Directory.CreateDirectory(Path.Combine(local, set));
        foreach (var id in Split(set))
        {
            var (battle, actual) = Extractor.ReadBattle(
                id, Path.Combine(game, "BazaarPlusPlusV6", "CombatReplays", id + ".payload.mpack.gz"), db, cards.RootElement);
            File.WriteAllText(Path.Combine(local, set, id + ".battle.json"), JsonSerializer.Serialize(battle, json));
            File.WriteAllText(Path.Combine(local, set, id + ".actual.json"), JsonSerializer.Serialize(actual, json));
        }
        Console.WriteLine($"{set} 전투 {Split(set).Count}건");
    }
}

// 모든 아이템·스킬을 등급·인챈트별로 한 장씩 허수아비와 싸우게 해 막히는 이유를 센다.
void Coverage()
{
    using var cards = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(local, "cards.json")));
    var total = new Dictionary<string, int>();
    var blocked = new Dictionary<string, List<(string Reason, string Name)>>();
    Dictionary<string, int> Stats() => new() { ["Health"] = 20000, ["HealthMax"] = 20000, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 };
    foreach (var card in cards.RootElement.EnumerateObject())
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
            result = Engine.Simulate(battle, cards.RootElement, 1);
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
    if (set == "test" && File.Exists(output))
    {
        Console.Error.WriteLine("시험용은 한 번만 잰다. 이미 결과가 있다: " + output);
        return 3;
    }
    using var cards = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(local, "cards.json")));
    var rows = new List<Prediction>();
    foreach (var id in Split(set))
    {
        var (battle, actual) = Load(id);
        var row = Scorer.Predict(battle, actual, cards.RootElement);
        rows.Add(row);
        Comparer.Divergence? divergence = null;
        string? compareError = null;
        try
        {
            divergence = new Comparer(battle, actual, cards.RootElement).FirstDivergence();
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
    using var cards = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(local, "cards.json")));
    foreach (var id in Split("dev").Where(x => only == null || x.StartsWith(only)))
    {
        var (battle, actual) = Load(id);
        var d = new Comparer(battle, actual, cards.RootElement).FirstDivergence();
        Console.WriteLine($"== {id[..4]} 실제 {(actual.PlayerWon ? "승" : "패")} {actual.FrameCount}프레임: "
            + (d == null ? "끝까지 일치" : $"@{d.Frame} 어긋남, 계산 결과 {d.Result.Outcome} {d.Result.Frames} {d.Result.Reason}"));
        foreach (var line in d?.Differences.Take(only == null ? 4 : 30) ?? [])
            Console.WriteLine("   " + line);
        if (only != null)
            foreach (var line in d?.Trace ?? [])
                Console.WriteLine("   " + line);
    }
}

(BattleData, ActualBattle) Load(string id)
{
    var set = new[] { "test", "extra" }.FirstOrDefault(x => Split(x).Contains(id)) ?? "dev";
    return (
        JsonSerializer.Deserialize<BattleData>(File.ReadAllText(Path.Combine(local, set, id + ".battle.json")))!,
        JsonSerializer.Deserialize<ActualBattle>(File.ReadAllText(Path.Combine(local, set, id + ".actual.json")))!);
}

List<string> Split(string set)
{
    using var split = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, set == "extra" ? "extra.json" : "split.json")));
    return split.RootElement.GetProperty(set).EnumerateArray().Select(e => e.GetString()!).ToList();
}

static string FindRoot()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, "split.json")))
            return dir.FullName;
    throw new DirectoryNotFoundException("split.json이 있는 tools/combat-sim 폴더를 찾지 못했습니다.");
}
