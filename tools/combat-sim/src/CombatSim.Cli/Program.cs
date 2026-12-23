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
    case "tenwin":
        return RunTenWin(args[1], args[2], args[3], int.Parse(args[4]));
    case "encval":
        return EncVal(args[1], args[2], args[3]);
    case "tenfx":
        return TenFx(args[1], args[2], args[3], args[4], args[5], int.Parse(args[6]), args.Length > 7 ? int.Parse(args[7]) : int.MaxValue);
    case "cardfx":
        return CardFx(args[1], args[2], args[3], int.Parse(args[4]), args.Length > 5 ? args[5] : null);
    case "eventval":
        return EventVal(args[1], args[2], args[3]);
    case "shopcf2":
        return ShopCf2(args[1], args[2], args[3], args.Length > 4 && args[4] == "base");
    case "shopcf":
        return ShopCf(args[1], args[2]);
    case "mergewin":
        return MergeWin(args[1], args[2], args.Length > 3 ? int.Parse(args[3]) : int.MaxValue);
    case "cardwin":
        return CardWin(args[1], args[2], args.Length > 3 ? args[3] : "all");
    case "fightjson":
    {
        // 기록 전투마다 엔진 재현(시드 1) 요약을 JSON으로: 끝난 시각, 양쪽 시작·끝 체력, 받은 피해 종류, 되돌린 체력.
        var list = PowerCli.ReadList(args[1]);
        var rows = new List<object>();
        foreach (var line in list)
        {
            var (bt, actual) = Load(line.Id);
            var got = new Dictionary<string, Dictionary<string, double>> { ["me"] = [], ["foe"] = [] };
            var start = new Dictionary<string, int>();
            var en = new Engine(bt, CardsAt(bt.RecordedAtMs), 1)
            {
                Measured = (pl, kind, amount) => { var d = got[pl.IsPlayer ? "me" : "foe"]; d[kind] = d.GetValueOrDefault(kind) + amount; },
                FrameEnded = e => { if (e.Frame == 0) { start["me"] = e.Player.V[Attr.Health]; start["foe"] = e.Opponent.V[Attr.Health]; } },
            };
            string outcome;
            try { outcome = en.Run().Outcome.ToString(); } catch (Exception e) { outcome = "예외 " + e.Message; }
            rows.Add(new
            {
                line.Id, line.Run, line.Day, won = actual.PlayerWon, outcome, seconds = en.Frame / 20.0,
                me = new { start = start.GetValueOrDefault("me"), end = en.Player.V[Attr.Health], max = en.Player.V[Attr.HealthMax], got = got["me"] },
                foe = new { start = start.GetValueOrDefault("foe"), end = en.Opponent.V[Attr.Health], max = en.Opponent.V[Attr.HealthMax], got = got["foe"] },
            });
        }
        File.WriteAllText(args[2], JsonSerializer.Serialize(new { rows }));
        return 0;
    }
    case "fightsum":
    {
        // 기록 전투 하나를 엔진으로 돌려 양쪽이 받은 피해 종류와, 상대가 내 카드에 건 감속·빙결·파괴를 카드별로 센다.
        var (bt, _) = Load(args[1]);
        if (args.Length > 2)
        {
            // 세 번째 인자: 내 쪽 그 이름의 스킬을 빈 스킬로 바꾼다(기본값 보드 위에서).
            var cardsJson = new PowerMeter(CardsAt(bt.RecordedAtMs)).Cards;
            bt = BaseBoard.From(bt, cardsJson);
            foreach (var c in bt.Cards.Where(c => c.IsPlayer && c.Name == args[2]))
            { c.Template = PowerMeter.BlankSkillTemplate; c.Name = "[blank]"; c.Enchant = null; c.Tags = []; c.HiddenTags = []; c.Attrs = []; }
            var enb = new Engine(bt, cardsJson, 1);
        }
        var cj0 = args.Length > 2 ? new PowerMeter(CardsAt(bt.RecordedAtMs)).Cards : CardsAt(bt.RecordedAtMs);
        var en = new Engine(bt, cj0, 1);
        var got = new Dictionary<string, double>();
        var hit = new Dictionary<string, int>();
        var fired = new Dictionary<string, int>();
        en = new Engine(bt, cj0, 1)
        {
            Measured = (pl, kind, amount) => { var k = (pl.IsPlayer ? "나" : "상대") + " 받음 " + kind; got[k] = got.GetValueOrDefault(k) + amount; },
            Observed = ev =>
            {
                if (ev.Kind is "CardSlowed" or "CardFrozen" or "CardDisabled")
                    foreach (var c in ev.TargetCards ?? []) { var k = ev.Kind + " " + (c.Owner.IsPlayer ? "내 " : "상대 ") + c.Data.Name + " ← " + (ev.Source?.Data.Name ?? "-"); hit[k] = hit.GetValueOrDefault(k) + 1; }
                if (ev.Kind == "CardFired" && ev.Source != null) { var k = (ev.Source.Owner.IsPlayer ? "내 " : "상대 ") + ev.Source.Data.Name; fired[k] = fired.GetValueOrDefault(k) + 1; }
            },
        };
        var res = en.Run();
        Console.WriteLine($"결과 {res.Outcome} {en.Frame / 20.0:0.0}초, 내 체력 {en.Player.V[Attr.Health]}/{en.Player.V[Attr.HealthMax]}, 상대 체력 {en.Opponent.V[Attr.Health]}/{en.Opponent.V[Attr.HealthMax]}");
        foreach (var (k, v) in got.OrderBy(x => x.Key)) Console.WriteLine($"  {k}: {v:0}");
        foreach (var (k, v) in hit.OrderByDescending(x => x.Value)) Console.WriteLine($"  {k}: {v}");
        foreach (var (k, v) in fired.OrderBy(x => x.Key)) Console.WriteLine($"  발동 {k}: {v}");
        return 0;
    }
    case "powerwhy":
        return PowerWhy(args[1], args[2], args[3]);
    case "foestrip":
        return FoeStrip(args[1], args[2], args[3]);
    case "expirecount":
    {
        // 기록 전투 목록(score와 같은 묶음)을 한 번씩 돌려 「N초 동안」이 걸린 수와 되돌린 수를 전투별로 센다.
        foreach (var id in args.Skip(1).SelectMany(a => a is "dev" or "extra" ? Split(a) : [a]))
        {
            var (bt, _) = Load(id);
            var s0 = Engine.ExpireScheduled; var r0 = Engine.ExpireRun;
            try { new Engine(bt, CardsAt(bt.RecordedAtMs), 1).Run(); } catch (Exception e) { Console.WriteLine($"{id[..4]} 예외 {e.Message}"); }
            if (Engine.ExpireScheduled > s0)
                Console.WriteLine($"{id[..4]} 걸림 {Engine.ExpireScheduled - s0} 되돌림 {Engine.ExpireRun - r0}");
        }
        Console.WriteLine($"합계 걸림 {Engine.ExpireScheduled} 되돌림 {Engine.ExpireRun}");
        return 0;
    }
    case "basefrac":
    {
        var (bt, _) = Load(args[1]);
        var cj = CardsAt(bt.RecordedAtMs);
        var en = new Engine(bt, cj, 1);
        foreach (var c in bt.Cards) { var card = en.Find(c.Id); if (card == null) continue;
            foreach (var k in c.Attrs.Keys) { var v = card.Base[Attr.Id(k)]; if (Math.Abs(v - Math.Round(v)) > 1e-6) Console.WriteLine($"{c.Name} {k} {v:0.###}"); } }
        foreach (var (n, pl, d) in new[] { ("me", en.Player, bt.Player), ("foe", en.Opponent, bt.Opponent) })
            foreach (var k in d.Keys) { var v = pl.Base[Attr.Id(k)]; if (Math.Abs(v - Math.Round(v)) > 1e-6) Console.WriteLine($"{n} {k} {v:0.###}"); }
        var eb = new Engine(BaseBoard.From(bt, cj), cj, 1);
        foreach (var c in bt.Cards) { var x = en.Find(c.Id); var y = eb.Find(c.Id); if (x == null || y == null) continue;
            for (var i = 0; i < x.V.Length; i++) if (x.V[i] != y.V[i] || x.Has[i] != y.Has[i]) Console.WriteLine($"시작 값 다름 {c.Name} {Attr.Name(i)} {x.V[i]} → {y.V[i]} (있음 {x.Has[i]} → {y.Has[i]})"); }
        foreach (var (n, x, y) in new[] { ("me", en.Player, eb.Player), ("foe", en.Opponent, eb.Opponent) })
            for (var i = 0; i < x.V.Length; i++) if (x.V[i] != y.V[i]) Console.WriteLine($"시작 값 다름 {n} {Attr.Name(i)} {x.V[i]} → {y.V[i]}");
        return 0;
    }
    case "powertrace":
        return PowerTrace(args[1], args[2]);
    case "power":
        return RunPower(args[1], args[2], args.Length > 3 ? args[3] : "");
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
        // 빼기는 원래 보드에서 구한 기본값 위에서 한다(오라를 두 번 빼지 않게). 「0b」는 바꾼 것 없이 기본값으로만 준 보드: 「0」과 같아야 한다.
        var based = Ablation.ToBase(battle, cards);
        var conditions = new List<(string Name, Func<int, (BattleData B, object? S)> Make, int Seeds)>
        {
        };
        if (sides.Contains('P'))
        {
            conditions.Add(("0", _ => (battle, null), 200));
            conditions.Add(("0b", _ => (based, null), 200));
        }
        // 속성 하나만 되돌리기(영구 증가의 종류별 영향). 환경 변수 ABLATION_ATTRS="DamageAmount,ShieldApplyAmount" 처럼 준다.
        foreach (var attr in (Environment.GetEnvironmentVariable("ABLATION_ATTRS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            foreach (var (side, player) in new[] { ("P", true), ("O", false) }.Where(x => sides.Contains(x.Item1)))
                conditions.Add(($"{side}2:{attr}", _ => { var b = Ablation.Copy(based); return (b, Ablation.RemoveGrowth(b, cards, player, k => k == attr)); }, 200));
        var growthLog = new List<object>();
        foreach (var (side, player) in new[] { ("P", true), ("O", false) })
        {
            var g = new List<object>();
            Ablation.RemoveGrowth(Ablation.Copy(based), cards, player, null, g);
            growthLog.AddRange(g.Select(x => (object)new { battle = parts[0][..8], day = parts.Length > 2 ? parts[2] : "", side, detail = x }));
        }
        File.AppendAllLines(outPath + ".growth.jsonl", growthLog.Select(x => JsonSerializer.Serialize(x)));
        foreach (var (side, player) in new[] { ("P", true), ("O", false) }.Where(x => sides.Contains(x.Item1)))
        {
            conditions.Add(($"{side}1", _ => { var b = Ablation.Copy(based); return (b, Ablation.RemoveEnchant(b, cards, player)); }, 200));
            conditions.Add(($"{side}2", _ => { var b = Ablation.Copy(based); return (b, Ablation.RemoveGrowth(b, cards, player)); }, 200));
            // 스킬 절반: 무작위 20가지 × 시드 10개 = 200번
            conditions.Add(($"{side}3", k => { var b = Ablation.Copy(based); return (b, Ablation.RemoveHalfSkills(b, player, new Random(1000 + k))); }, 20));
            conditions.Add(($"{side}4", k =>
            {
                var b = Ablation.Copy(based);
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


// 내 보드 힘 재기(게임 밖 전용): 끝난 판 전투 목록(줄마다 「전투id 판 날짜」)에서 날짜별 힘과 기준선, 승자 맞히기 자료를 JSON으로 쓴다.
// target 판은 내 쪽 카드마다 기여도 함께 잰다.
int RunPower(string listPath, string outPath, string target)
{
    var lines = PowerCli.ReadList(listPath);
    var meters = new Dictionary<long, PowerMeter>();
    PowerMeter MeterAt(long at)
    {
        CardsAt(at);
        var key = cardVersions.Where(v => v.Key <= at).MaxBy(v => v.Key).Key;
        lock (meters)
            return meters.TryGetValue(key, out var m) ? m : meters[key] = new PowerMeter(CardsAt(at));
    }
    var loaded = lines.Select(l => (Line: l, Battle: Load(l.Id))).ToList();
    foreach (var x in loaded)
        MeterAt(x.Battle.Item1.RecordedAtMs);
    // 1) 기록 상대의 공격 곡선·체력·카드 수·쿨다운(허수아비 세기의 근거).
    var foes = new List<(int Day, int Health, double[] Curve, int Cards, int Cooldown)>();
    var foeRows = new List<object>();
    Parallel.ForEach(loaded, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4") }, x =>
    {
        var (battle, _) = x.Battle;
        var meter = MeterAt(battle.RecordedAtMs);
        var board = PowerMeter.FromBattle(battle, meter.Cards, false);
        var myHealth = battle.Player.GetValueOrDefault("HealthMax", 1000);
        var probe = new PowerPressure(x.Line.Day, myHealth, [.. Enumerable.Range(0, 31).Select(_ => 0.0)], 0, 0, "");
        var r = meter.Measure(board, probe, runs: 20);
        var items = battle.Cards.Where(c => !c.IsPlayer && c.Type == "Item" && c.Section != "Stash" && c.Attrs.GetValueOrDefault("CooldownMax") > 0).ToList();
        var cooldown = items.Count == 0 ? 5000 : items.Select(c => c.Attrs["CooldownMax"]).Order().ElementAt(items.Count / 2);
        lock (foes)
        {
            if (r.Error == null)
                foes.Add((x.Line.Day, battle.Opponent.GetValueOrDefault("HealthMax", 1000), r.Damage, items.Count, cooldown));
            foeRows.Add(new { x.Line.Id, x.Line.Day, health = battle.Opponent.GetValueOrDefault("HealthMax", 1000), cards = items.Count, cooldown, r.Error });
        }
    });
    var days = loaded.Select(x => x.Line.Day).Distinct().Order().ToList();
    var pressures = days.ToDictionary(d => d, d => PowerCli.PressureFor(d, foes));
    // 방어력을 위 25% 세기(기록 상대 누적 피해 곡선의 초별 75% 값)로도 잰다.
    var hard = days.ToDictionary(d => d, d => PowerCli.PressureFor(d, foes, 0.75));
    // 2) 모든 전투 양쪽을 그날 세기로 잰다(내 쪽 값, 상대 기준선, 승자 맞히기).
    var rows = new List<object>();
    Parallel.ForEach(loaded, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4") }, x =>
    {
        var (battle, actual) = x.Battle;
        var meter = MeterAt(battle.RecordedAtMs);
        var p = pressures[x.Line.Day];
        var sides = new Dictionary<string, object>();
        foreach (var (side, mine) in new[] { ("me", true), ("foe", false) })
        {
            var board = PowerMeter.FromBattle(battle, meter.Cards, mine);
            var r = meter.Measure(board, p);
            var rh = meter.Measure(board, hard[x.Line.Day], runs: 15);
            List<object>? contrib = null;
            if (mine && (target == "all" || x.Line.Run == target) && r.Error == null)
                contrib = [.. meter.Contributions(board, p, 30, hard[x.Line.Day]).Select(c => (object)c)];
            sides[side] = new
            {
                hero = board.PlayerHero,
                health = (mine ? battle.Player : battle.Opponent).GetValueOrDefault("HealthMax", 0),
                cards = board.Cards.Where(c => c.Section != "Stash").Select(c => new { c.Id, c.Name, c.Template, c.Type, c.Tier, c.Size, c.Socket, c.Enchant }),
                result = PowerCli.Result(r),
                health30Top = rh.Error == null ? rh.Health30 : double.NaN,
                surviveTop = rh.Error == null ? rh.SurviveSeconds : double.NaN,
                contributions = contrib,
            };
        }
        lock (rows)
            rows.Add(new { x.Line.Id, x.Line.Run, x.Line.Day, won = actual.PlayerWon, sides });
        Console.WriteLine($"{x.Line.Id[..4]} 끝");
    });
    var output = new
    {
        made = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm"),
        target,
        pressures = pressures.Values.Select(p => new { p.Day, p.OpponentHealth, curve = p.PressureCurve, curveTop = hard[p.Day].PressureCurve, p.DummyCards, p.DummyCooldownMs, p.Basis }),
        foes = foeRows,
        battles = rows,
    };
    File.WriteAllText(outPath, JsonSerializer.Serialize(output, new JsonSerializerOptions { WriteIndented = false, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
    return 0;
}


// 10승 빌드 기준선: 영웅마다 고르게 perHero개를 골라 그 빌드의 대표 날(p75 최종 날)의 허수아비 세기로 잰다.
// 자료에 스킬과 영구 증가가 없어 실제 10승 보드보다 낮게 나온다. 체력은 그날 기록 상대 최대 체력 중앙값으로 둔다(가정).
int RunTenWin(string buildsPath, string powerPath, string outPath, int perHero)
{
    using var buildsDoc = JsonDocument.Parse(File.ReadAllBytes(buildsPath));
    using var powerDoc = JsonDocument.Parse(File.ReadAllBytes(powerPath));
    var b = buildsDoc.RootElement;
    var pressures = powerDoc.RootElement.GetProperty("pressures").EnumerateArray().Select(p => new PowerPressure(
        p.GetProperty("Day").GetInt32(), p.GetProperty("OpponentHealth").GetInt32(),
        [.. p.GetProperty("curve").EnumerateArray().Select(x => x.GetDouble())], p.GetProperty("DummyCards").GetInt32(),
        p.GetProperty("DummyCooldownMs").GetInt32(), p.GetProperty("Basis").GetString()!)).ToList();
    var cards = CardsAt(long.MaxValue);
    var meter = new PowerMeter(cards);
    var ids = b.GetProperty("cards").EnumerateArray().Select(x => x.GetString()!).ToList();
    var enchants = b.GetProperty("enchantments").EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Null ? null : x.GetString()).ToList();
    string[] tiers = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"];
    string[] sizes = ["", "Small", "Medium", "Large"];
    var jobs = new List<(string Hero, int Index, int Day, BattleData Board)>();
    foreach (var hero in b.GetProperty("heroes").EnumerateObject())
    {
        var builds = hero.Value.GetProperty("builds").EnumerateArray().ToList();
        var step = Math.Max(1.0, builds.Count / (double)perHero);
        for (var k = 0; k < Math.Min(perHero, builds.Count); k++)
        {
            var build = builds[(int)(k * step)];
            var day = build[2][3].GetInt32();
            var p = pressures.MinBy(x => Math.Abs(x.Day - day))!;
            var board = new BattleData
            {
                Id = $"{hero.Name}-{k}", Day = day, PlayerHero = hero.Name, PlayerAttrsAreBase = true,
                Player = new() { ["Health"] = p.OpponentHealth, ["HealthMax"] = p.OpponentHealth, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 },
            };
            var n = 0;
            foreach (var slot in build[1].EnumerateArray())
            {
                var template = ids[slot[0].GetInt32()];
                if (!cards.TryGetProperty(template, out var def))
                    continue;
                var tier = Math.Clamp(slot[2].GetInt32() - 1, 0, 4);
                var attrs = new Dictionary<string, int>();
                for (var t = 0; t <= tier; t++)
                    if (def.GetProperty("Tiers").TryGetProperty(tiers[t], out var level) && level.TryGetProperty("Attributes", out var a) && a.ValueKind == JsonValueKind.Object)
                        foreach (var x in a.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Number))
                            attrs[x.Name] = (int)x.Value.GetDouble();
                var enchant = enchants[slot[3].GetInt32()];
                if (enchant != null && def.TryGetProperty("Enchantments", out var all) && all.ValueKind == JsonValueKind.Object
                    && all.TryGetProperty(enchant, out var e) && e.TryGetProperty("Attributes", out var ea) && ea.ValueKind == JsonValueKind.Object)
                    foreach (var x in ea.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Number))
                        attrs[x.Name] = attrs.GetValueOrDefault(x.Name) + (int)x.Value.GetDouble();
                if (attrs.TryGetValue("CooldownMax", out var cd)) attrs["Cooldown"] = cd;
                if (attrs.TryGetValue("AmmoMax", out var am)) attrs["Ammo"] = am;
                attrs.TryAdd("Multicast", 1);
                board.Cards.Add(new CardData
                {
                    Id = $"c{n++}", Template = template, Name = def.TryGetProperty("InternalName", out var nm) ? nm.GetString()! : template,
                    Type = def.GetProperty("Type").GetString()!, IsPlayer = true, Section = "Hand", Socket = slot[1].GetInt32(),
                    Size = sizes[Math.Clamp(slot[4].GetInt32(), 1, 3)], Tier = tiers[tier], Enchant = enchant,
                    Tags = def.TryGetProperty("Tags", out var tg) && tg.ValueKind == JsonValueKind.Array ? [.. tg.EnumerateArray().Select(x => x.GetString()!)] : [],
                    HiddenTags = def.TryGetProperty("HiddenTags", out var ht) && ht.ValueKind == JsonValueKind.Array ? [.. ht.EnumerateArray().Select(x => x.GetString()!)] : [],
                    Heroes = def.TryGetProperty("Heroes", out var hs) && hs.ValueKind == JsonValueKind.Array ? [.. hs.EnumerateArray().Select(x => x.GetString()!)] : [],
                    Attrs = attrs, AttrsAreBase = true,
                });
            }
            jobs.Add((hero.Name, k, day, board));
        }
    }
    var rows = new List<object>();
    Parallel.ForEach(jobs, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4") }, j =>
    {
        var p = pressures.MinBy(x => Math.Abs(x.Day - j.Day))!;
        PowerResult r;
        try
        {
            r = meter.Measure(j.Board, p, runs: 10);
        }
        catch (Exception e)
        {
            r = new PowerResult { Error = "엔진 오류: " + e.GetType().Name };
        }
        lock (rows)
            rows.Add(new { hero = j.Hero, j.Index, day = j.Day, pressureDay = p.Day, result = PowerCli.Result(r) });
    });
    File.WriteAllText(outPath, JsonSerializer.Serialize(new
    {
        note = "10승 빌드 자료(7일치)에는 스킬과 영구 증가가 없어 실제 10승 보드보다 낮게 나옵니다. 날짜는 빌드의 p75 최종 날, 체력은 그날 기록 상대 최대 체력 중앙값(가정), 기록 상대가 없는 날은 가장 가까운 날의 허수아비 세기를 씁니다.",
        perHero, rows,
    }));
    return 0;
}


// 힘 재기 확인용: 기록 전투 내 쪽 보드를 허수아비(공격력 계산과 같은 조건)와 20초 싸우게 해 이벤트를 종류·카드별로 센다. 카드 이름을 주면 그 카드를 뺀 보드도 센다.
int PowerTrace(string id, string drop)
{
    var (battle, _) = Load(id);
    var meter = new PowerMeter(CardsAt(battle.RecordedAtMs));
    var board = PowerMeter.FromBattle(battle, meter.Cards, true);
    foreach (var (label, b) in new[] { ("원래", board), ($"{drop} 뺌", new BattleData { Id = board.Id, Day = board.Day, PlayerHero = board.PlayerHero, Player = board.Player, PlayerAttrsAreBase = true, Cards = [.. board.Cards.Where(c => c.Name != drop)] }) })
    {
        var counts = new Dictionary<string, int>();
        var foe = new Dictionary<string, int> { ["Health"] = 3000, ["HealthMax"] = 3000, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 };
        var engine = new Engine(new BattleData { Id = b.Id, Day = b.Day, PlayerHero = b.PlayerHero, Player = b.Player, PlayerAttrsAreBase = true, Opponent = foe, OpponentAttrsAreBase = true, Cards = b.Cards }, meter.Cards, 1)
        {
            OpponentImmortal = true,
            Observed = ev => { var k = ev.Kind + " " + (ev.Source?.Data.Name ?? "-"); counts[k] = counts.GetValueOrDefault(k) + 1; },
            FrameEnded = e => { if (e.Frame >= 400) throw new OperationCanceledException(); },
        };
        string end;
        try { end = engine.Run().Outcome.ToString(); } catch (OperationCanceledException) { end = "20초"; } catch (Exception e) { end = "예외 " + e.Message; }
        Console.WriteLine($"== {label}: {end}, 상대 화상 {engine.Opponent.V[Attr.Burn]}");
        foreach (var (k, v) in counts.Where(x => x.Key.StartsWith("CardFired") || x.Key.Contains("Burn") || x.Key.StartsWith("ItemUsed")).OrderBy(x => x.Key))
            Console.WriteLine($"  {k}: {v}");
    }
    return 0;
}


// 기록 상대 보드에서 스킬·영구 증가를 뺀 값을 원래 값과 비교한다(10승 자료가 낮게 나오는 까닭을 가리려고).
// 허수아비 세기는 power 명령이 만든 JSON의 pressures를 그대로 쓴다. 조건: 원래 / 스킬 뺌 / 영구 증가 뺌 / 둘 다 뺌.
int FoeStrip(string listPath, string powerJson, string outPath)
{
    using var pj = JsonDocument.Parse(File.ReadAllText(powerJson));
    var pressures = pj.RootElement.GetProperty("pressures").EnumerateArray().ToDictionary(
        p => p.GetProperty("Day").GetInt32(),
        p => new PowerPressure(p.GetProperty("Day").GetInt32(), p.GetProperty("OpponentHealth").GetInt32(),
            [.. p.GetProperty("curve").EnumerateArray().Select(x => x.GetDouble())], p.GetProperty("DummyCards").GetInt32(),
            p.GetProperty("DummyCooldownMs").GetInt32(), p.GetProperty("Basis").GetString() ?? ""));
    var rows = new List<object>();
    var list = PowerCli.ReadList(listPath);
    Parallel.ForEach(list, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4") }, line =>
    {
        var (battle, _) = Load(line.Id);
        var cards = CardsAt(battle.RecordedAtMs);
        var meter = new PowerMeter(cards);
        var p = pressures[line.Day];
        var res = new Dictionary<string, object>();
        foreach (var cond in new[] { "full", "noskill", "nogrowth", "both" })
        {
            var board = PowerMeter.FromBattle(battle, cards, false);
            var skills = board.Cards.Count(c => c.Type == "Skill");
            if (cond is "noskill" or "both")
                board.Cards = [.. board.Cards.Where(c => c.Type != "Skill")];
            object? growth = null;
            if (cond is "nogrowth" or "both")
                growth = Ablation.RemoveGrowth(board, cards, true);
            var r = meter.Measure(board, p, runs: 20);
            res[cond] = new { skills, growth, result = PowerCli.Result(r) };
        }
        lock (rows)
            rows.Add(new { line.Id, line.Run, line.Day, res });
        Console.WriteLine($"{line.Id[..4]} 끝");
    });
    File.WriteAllText(outPath, JsonSerializer.Serialize(new { rows }, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
    return 0;
}


// 스킬 하나가 방어를 바꾸는 까닭을 본다: 원래 / 그 스킬을 빈 스킬로 / 맨 왼쪽 두 아이템 자리 바꿈 / 둘 다.
// 시드 30개마다 30초 남은 체력·방어막·회복·재생과 아이템별 발동 수(공격 측정, 20초)를 평균한다.
int PowerWhy(string id, string powerJson, string skillName)
{
    using var pj = JsonDocument.Parse(File.ReadAllText(powerJson));
    var (battle, _) = Load(id);
    var pe = pj.RootElement.GetProperty("pressures").EnumerateArray().First(p => p.GetProperty("Day").GetInt32() == battle.Day);
    var p = new PowerPressure(battle.Day, pe.GetProperty("OpponentHealth").GetInt32(), [.. pe.GetProperty("curve").EnumerateArray().Select(x => x.GetDouble())],
        pe.GetProperty("DummyCards").GetInt32(), pe.GetProperty("DummyCooldownMs").GetInt32(), "");
    var meter = new PowerMeter(CardsAt(battle.RecordedAtMs));
    var board = PowerMeter.FromBattle(battle, meter.Cards, true);
    BattleData Variant(bool blank, bool swap)
    {
        var b = JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(board))!;
        if (blank)
            foreach (var c in b.Cards.Where(c => c.Name == skillName))
            {
                c.Template = PowerMeter.BlankSkillTemplate; c.Name = "[blank]"; c.Enchant = null; c.Tags = []; c.HiddenTags = []; c.Attrs = [];
            }
        if (swap)
        {
            var items = b.Cards.Where(c => c.Type == "Item" && c.Section != "Stash").OrderBy(c => c.Socket).ToList();
            if (items.Count >= 2)
            {
                // 맨 왼쪽 아이템을 오른쪽 끝으로 옮기고 나머지를 그 크기만큼 왼쪽으로 당긴다.
                var first = items[0];
                int W(CardData c) => c.Size switch { "Small" => 1, "Medium" => 2, "Large" => 3, _ => 1 };
                var shift = W(first);
                foreach (var c in items.Skip(1)) c.Socket -= shift;
                first.Socket = items.Skip(1).Max(c => c.Socket + W(c));
            }
        }
        return b;
    }
    Console.WriteLine($"{battle.Day}일, 스킬 {skillName}, 맨 왼쪽 {board.Cards.Where(c => c.Type == "Item" && c.Section != "Stash").OrderBy(c => c.Socket).First().Name}");
    foreach (var (label, blank, swap) in new[] { ("원래", false, false), ("스킬 빈 것", true, false), ("맨 왼쪽 옮김", false, true), ("둘 다", true, true) })
    {
        var b = Variant(blank, swap);
        var rs = Enumerable.Range(1, 30).Select(k => meter.Measure(b, p, 1, seed0: k)).ToList();
        var err = rs.FirstOrDefault(r => r.Error != null)?.Error;
        if (err != null) { Console.WriteLine($"{label}: 계산 불가 {err}"); continue; }
        Console.WriteLine($"{label}: 30초 체력 {rs.Average(r => r.Health30) * 100:0.0}% · 방어막 {rs.Average(r => r.Shielded):0} · 회복 {rs.Average(r => r.Healed):0} · 재생 {rs.Average(r => r.Regenerated):0} · 20초 피해 {rs.Average(r => r.Damage[20]):0} · 쓰러진 시간 {rs.Average(r => r.SurviveSeconds):0.0}초");
    }
    return 0;
}


// 실제 상대와의 기록 전투에서 내 카드를 하나씩 빈 것(스킬은 빈 스킬, 아이템은 뺌)으로 바꿨을 때 이긴 비율(시드 30개, 같은 시드끼리 짝).
// 게임 밖 전용: 끝난 판의 기록만 쓴다.
int CardWin(string listPath, string outPath, string run)
{
    var list = PowerCli.ReadList(listPath).Where(l => run == "all" || l.Run == run).ToList();
    var rows = new List<object>();
    const int seeds = 30;
    Parallel.ForEach(list, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4") }, line =>
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (battle, actual) = Load(line.Id);
        var cards = new PowerMeter(CardsAt(battle.RecordedAtMs)).Cards;
        var based = BaseBoard.From(battle, cards);
        // 시드마다 (승 1 / 패 0 / 오류 -1, 끝날 때 내 남은 체력 비율 − 상대 남은 체력 비율, 상대 남은 체력 비율)
        (int Win, double Margin, double FoeLeft, double Dealt, double Secs)[] Play(BattleData b) => [.. Enumerable.Range(1, seeds).Select(k =>
        {
            try
            {
                double dealt = 0; int foeStart = 0;
                var e = new Engine(b, cards, k)
                {
                    Measured = (pl, kind, amount) => { if (!pl.IsPlayer && kind is "direct" or "burn" or "poison") dealt += amount; },
                    FrameEnded = ev => { if (ev.Frame == 0) foeStart = ev.Opponent.V[Attr.Health]; },
                };
                var won = e.Run().Outcome == Outcome.PlayerWins ? 1 : 0;
                double Left(Player p) => Math.Max(0, p.V[Attr.Health]) / (double)Math.Max(1, p.V[Attr.HealthMax]);
                return (won, Left(e.Player) - Left(e.Opponent), Left(e.Opponent), dealt / Math.Max(1, foeStart), e.Frame / 20.0);
            }
            catch { return (-1, double.NaN, double.NaN, double.NaN, double.NaN); }
        })];
        int[] Wins((int Win, double Margin, double FoeLeft, double Dealt, double Secs)[] r) => [.. r.Select(x => x.Win)];
        var fullPlay = Play(based);
        var full = Wins(fullPlay);
        var per = new List<object>();
        foreach (var card in based.Cards.Where(c => c.IsPlayer && c.Section != "Stash" && c.Type is "Item" or "Skill"))
        {
            var b = JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(based))!;
            var target = b.Cards.First(c => c.Id == card.Id);
            if (card.Type == "Skill")
            { target.Template = PowerMeter.BlankSkillTemplate; target.Name = "[blank]"; target.Enchant = null; target.Tags = []; target.HiddenTags = []; target.Attrs = []; }
            else
                b.Cards.Remove(target);
            var play = Play(b);
            var w = Wins(play);
            var ok = play.Zip(fullPlay).Where(z => z.First.Win >= 0 && z.Second.Win >= 0).ToList();
            var margin = Paired.Of([.. ok.Select(z => z.First.Margin - z.Second.Margin)]);
            per.Add(new { card.Id, card.Name, card.Type, wins = w.Count(x => x == 1), errors = w.Count(x => x < 0), same = w.Zip(full).Count(z => z.First == z.Second),
                margin, secs = Paired.Of([.. ok.Select(z => z.First.Secs - z.Second.Secs)]), secsMean = ok.Count == 0 ? double.NaN : ok.Average(z => z.First.Secs), dealt = Paired.Of([.. ok.Select(z => z.First.Dealt - z.Second.Dealt)]), dealtRatio = ok.Count == 0 ? double.NaN : ok.Average(z => z.First.Dealt), foeLeft = ok.Count == 0 ? double.NaN : ok.Average(z => z.First.FoeLeft) });
        }
        lock (rows)
            rows.Add(new { line.Id, line.Run, line.Day, won = actual.PlayerWon, seeds, fullWins = full.Count(x => x == 1), fullErrors = full.Count(x => x < 0),
                fullSecs = fullPlay.Where(x => x.Win >= 0).Select(x => x.Secs).DefaultIfEmpty(double.NaN).Average(), fullDealt = fullPlay.Where(x => x.Win >= 0).Select(x => x.Dealt).DefaultIfEmpty(double.NaN).Average(), fullFoeLeft = fullPlay.Where(x => x.Win >= 0).Select(x => x.FoeLeft).DefaultIfEmpty(double.NaN).Average(), cards = per, seconds = watch.Elapsed.TotalSeconds });
        Console.WriteLine($"{line.Id[..4]} {watch.Elapsed.TotalSeconds:0}초");
    });
    File.WriteAllText(outPath, JsonSerializer.Serialize(new { rows }, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
    return 0;
}


// 같은 카드 등급 올리기의 값: 올린 뒤 첫 실제 전투에서 그 카드만 올리기 전 등급으로 되돌려(시드 30, 같은 시드끼리 짝),
// 같은 전투에서 최근에 산 다른 카드를 하나씩 뺀 차이와 함께 낸다. 게임 밖 전용: 끝난 판의 기록만 쓴다.
int MergeWin(string specPath, string outPath, int limit)
{
    var spec = JsonDocument.Parse(File.ReadAllText(specPath)).RootElement.EnumerateArray().Take(limit).ToList();
    var rows = new List<object>();
    const int seeds = 30;
    string[] tiers = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"];
    Dictionary<string, double> TierAttrs(JsonElement def, string tier)
    {
        var a = new Dictionary<string, double>();
        foreach (var name in tiers.TakeWhile(t => t != tier).Append(tier))
            if (def.GetProperty("Tiers").TryGetProperty(name, out var step) && step.TryGetProperty("Attributes", out var at))
                foreach (var x in at.EnumerateObject())
                    a[x.Name] = x.Value.GetDouble();
        return a;
    }
    Parallel.ForEach(spec, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4") }, t =>
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var name = t.GetProperty("card").GetString()!; var from = t.GetProperty("from").GetString()!; var to = t.GetProperty("to").GetString()!;
        object Row(string? skip, object? merge = null, object? compare = null) => new
        {
            run = t.GetProperty("run").GetString(), day = t.GetProperty("day").GetInt32(), rule = t.GetProperty("rule").GetString(), card = name, from, to,
            price = t.GetProperty("price").ValueKind == JsonValueKind.Number ? t.GetProperty("price").GetInt32() : (int?)null,
            battle = t.TryGetProperty("battle", out var bb) && bb.ValueKind == JsonValueKind.String ? bb.GetString() : null,
            skip, merge, compare, seconds = watch.Elapsed.TotalSeconds,
        };
        if (t.TryGetProperty("skip", out var sk)) { lock (rows) rows.Add(Row(sk.GetString())); return; }
        var (battle, actual) = Load(t.GetProperty("battle").GetString()!);
        var cards = new PowerMeter(CardsAt(battle.RecordedAtMs)).Cards;
        var based = BaseBoard.From(battle, cards);
        var mine = based.Cards.Where(c => c.IsPlayer && c.Section != "Stash" && c.Name == name).ToList();
        if (mine.Count == 0) { lock (rows) rows.Add(Row("그 전투 보드에 카드가 없음(팔았거나 보관함)")); return; }
        if (mine.Count > 1) { lock (rows) rows.Add(Row("같은 이름 카드가 둘 이상")); return; }
        if (mine[0].Tier != to) { lock (rows) rows.Add(Row($"그 전투에서 등급이 {mine[0].Tier}(올린 뒤 또 바뀜)")); return; }
        (int Win, double Margin, double FoeLeft, double Dealt, double Secs)[] Play(BattleData b) => [.. Enumerable.Range(1, seeds).Select(k =>
        {
            try
            {
                double dealt = 0; int foeStart = 0;
                var e = new Engine(b, cards, k)
                {
                    Measured = (pl, kind, amount) => { if (!pl.IsPlayer && kind is "direct" or "burn" or "poison") dealt += amount; },
                    FrameEnded = ev => { if (ev.Frame == 0) foeStart = ev.Opponent.V[Attr.Health]; },
                };
                var won = e.Run().Outcome == Outcome.PlayerWins ? 1 : 0;
                double Left(Player p) => Math.Max(0, p.V[Attr.Health]) / (double)Math.Max(1, p.V[Attr.HealthMax]);
                return (won, Left(e.Player) - Left(e.Opponent), Left(e.Opponent), dealt / Math.Max(1, foeStart), e.Frame / 20.0);
            }
            catch { return (-1, double.NaN, double.NaN, double.NaN, double.NaN); }
        })];
        var full = Play(based);
        object Diff((int Win, double Margin, double FoeLeft, double Dealt, double Secs)[] p)
        {
            var ok = p.Zip(full).Where(z => z.First.Win >= 0 && z.Second.Win >= 0).ToList();
            return new
            {
                wins = p.Count(x => x.Win == 1), fullWins = full.Count(x => x.Win == 1), errors = p.Count(x => x.Win < 0) + full.Count(x => x.Win < 0),
                same = ok.Count(z => z.First.Win == z.Second.Win), n = ok.Count,
                margin = Paired.Of([.. ok.Select(z => z.First.Margin - z.Second.Margin)]),
                dealt = Paired.Of([.. ok.Select(z => z.First.Dealt - z.Second.Dealt)]),
                secs = Paired.Of([.. ok.Select(z => z.First.Secs - z.Second.Secs)]),
                foeLeft = ok.Count == 0 ? double.NaN : ok.Average(z => z.First.FoeLeft), fullFoeLeft = ok.Count == 0 ? double.NaN : ok.Average(z => z.Second.FoeLeft),
                dealtRatio = ok.Count == 0 ? double.NaN : ok.Average(z => z.First.Dealt), fullDealt = ok.Count == 0 ? double.NaN : ok.Average(z => z.Second.Dealt),
            };
        }
        // 되돌린 보드: 기본값 + (그 등급 값 − 현재 등급 값)
        var down = JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(based))!;
        var target = down.Cards.First(c => c.Id == mine[0].Id);
        var def = cards.GetProperty(target.Template);
        if (!def.GetProperty("Tiers").TryGetProperty(from, out _)) { lock (rows) rows.Add(Row($"GameData에 {from} 등급 없음")); return; }
        var cur = TierAttrs(def, to); var old = TierAttrs(def, from);
        foreach (var k in target.Attrs.Keys.ToList())
            if (cur.TryGetValue(k, out var cv) && old.TryGetValue(k, out var ov))
                target.Attrs[k] = (int)Math.Round(target.Attrs[k] + ov - cv);
        target.Tier = from;
        var merge = Diff(Play(down));
        var compare = new List<object>();
        foreach (var cmp in t.GetProperty("compare").EnumerateArray())
        {
            var cn = cmp.GetProperty("name").GetString()!;
            var have = based.Cards.Where(c => c.IsPlayer && c.Section != "Stash" && c.Name == cn).ToList();
            if (have.Count != 1) continue;
            var b = JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(based))!;
            var x = b.Cards.First(c => c.Id == have[0].Id);
            if (have[0].Type == "Skill") continue;
            b.Cards.Remove(x);
            compare.Add(new { name = cn, price = cmp.GetProperty("price").GetInt32(), result = Diff(Play(b)) });
        }
        lock (rows) rows.Add(Row(null, merge, compare));
        Console.WriteLine($"{name} {t.GetProperty("run").GetString()} {t.GetProperty("day").GetInt32()}일 {watch.Elapsed.TotalSeconds:0}초");
    });
    File.WriteAllText(outPath, JsonSerializer.Serialize(new { rows }, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals, WriteIndented = true }));
    return 0;
}


// 상점 화면마다 「그때 그 카드를 샀더라면」: 다음 실제 전투 보드에 후보 하나를 진열 등급으로 넣고(칸이 모자라면 한 장 또는 이웃 두 장을 빼 봄,
// 자리·뺄 카드는 시드 101~110으로 고르고 재기는 시드 1~30) 원래 보드와 짝지어 비교한다. 산 카드는 반대로 빼서 잰다. 게임 밖 전용.
int ShopCf(string specPath, string outPath)
{
    var spec = JsonDocument.Parse(File.ReadAllText(specPath)).RootElement.EnumerateArray().ToList();
    var rows = new List<object>();
    string[] tiers = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"];
    int W(string size) => size switch { "Large" => 3, "Medium" => 2, _ => 1 };
    var cache = new Dictionary<string, (BattleData based, JsonElement cards)>();
    Parallel.ForEach(spec, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4") }, t =>
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var bid = t.GetProperty("battle").GetString()!;
        BattleData based; JsonElement cards;
        lock (cache)
        {
            if (!cache.TryGetValue(bid, out var c))
            {
                var (battle, _) = Load(bid);
                var cs = new PowerMeter(CardsAt(battle.RecordedAtMs)).Cards;
                c = (BaseBoard.From(battle, cs), cs);
                cache[bid] = c;
            }
            (based, cards) = c;
        }
        (int Win, double Margin)[] Play(BattleData b, IEnumerable<int> seeds) => [.. seeds.Select(k =>
        {
            try
            {
                var e = new Engine(b, cards, k);
                var won = e.Run().Outcome == Outcome.PlayerWins ? 1 : 0;
                double Left(Player p) => Math.Max(0, p.V[Attr.Health]) / (double)Math.Max(1, p.V[Attr.HealthMax]);
                return (won, Left(e.Player) - Left(e.Opponent));
            }
            catch { return (-1, double.NaN); }
        })];
        var measure = Enumerable.Range(1, 30).ToArray(); var pick = Enumerable.Range(101, 10).ToArray();
        var full = Play(based, measure); var fullPick = Play(based, pick);
        double Score((int Win, double Margin)[] r) => r.Where(x => x.Win >= 0).Sum(x => x.Win + 0.001 * x.Margin);
        object Diff((int Win, double Margin)[] r)
        {
            var ok = r.Zip(full).Where(z => z.First.Win >= 0 && z.Second.Win >= 0).ToList();
            return new { wins = r.Count(x => x.Win == 1), fullWins = full.Count(x => x.Win == 1), n = ok.Count, errors = r.Count(x => x.Win < 0),
                same = ok.Count(z => z.First.Win == z.Second.Win), margin = Paired.Of([.. ok.Select(z => z.First.Margin - z.Second.Margin)]) };
        }
        // 아이템만 자리를 차지한다. 소켓 효과와 다른 카드의 자리는 옮기지 않는다.
        List<CardData> Hand(BattleData b) => [.. b.Cards.Where(c => c.IsPlayer && c.Section == "Hand" && c.Type == "Item").OrderBy(c => c.Socket)];
        BattleData With(BattleData src, Func<List<CardData>, List<CardData>> change)
        {
            var b = JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(src))!;
            var hand = Hand(b);
            var next = change([.. hand]);
            b.Cards.RemoveAll(c => hand.Contains(c) && !next.Contains(c)); // 남는 카드는 목록 순서 그대로
            foreach (var c in next.Where(c => !hand.Contains(c))) b.Cards.Add(c);
            return b;
        }
        bool Free(IEnumerable<CardData> items, int start, int w) => start >= 0 && start + w <= 10 && items.All(c => c.Socket + W(c.Size) <= start || start + w <= c.Socket);
        var repack = Play(With(based, h => h), measure);
        var handInfo = string.Join(" ", Hand(based).Select(c => $"{c.Name}@{c.Socket}:{c.Size}:{c.Type}"));
        var cands = new List<object>(); var gold = t.GetProperty("gold").GetInt32();
        var handNow = Hand(based); var used = handNow.Sum(c => W(c.Size));
        int unsolved = 0;
        foreach (var item in t.GetProperty("shop").EnumerateArray())
        {
            var tpl = item.GetProperty("template").GetString()!; var tier = item.GetProperty("tier").GetString()!; var price = item.GetProperty("price").GetInt32();
            var nm = item.GetProperty("name").GetString()!;
            if (price > gold) continue;
            if (!cards.TryGetProperty(tpl, out var def) || def.GetProperty("Type").GetString() != "Item") { cands.Add(new { name = nm, tier, price, skip = "아이템 정의 없음" }); continue; }
            var attrs = new Dictionary<string, int>();
            foreach (var name in tiers.TakeWhile(x => x != tier).Append(tier))
                if (def.GetProperty("Tiers").TryGetProperty(name, out var step) && step.TryGetProperty("Attributes", out var at))
                    foreach (var x in at.EnumerateObject()) attrs[x.Name] = (int)x.Value.GetDouble();
            var size = def.GetProperty("Size").GetString()!;
            var tags = Compiler.Strings(def, "Tags").ToList();
            CardData Make() => new()
            {
                Id = "cf_" + tpl[..8], Template = tpl, Name = def.GetProperty("InternalName").GetString()!, Type = "Item", IsPlayer = true, Section = "Hand",
                Size = size, Tier = tier, Tags = [.. tags], HiddenTags = [.. Compiler.Strings(def, "HiddenTags")], Heroes = [.. Compiler.Strings(def, "Heroes")],
                Attrs = new(attrs), AttrsAreBase = true,
            };
            // 넣는 방법 후보: 빈 칸이 있으면 모든 틈, 없으면 한 장 또는 이웃 두 장을 빼고 그 자리
            var options = new List<(string how, Func<List<CardData>, List<CardData>> f)>();
            for (var st = 0; st + W(size) <= 10; st++)
                if (Free(handNow, st, W(size))) { var at = st; options.Add(($"{at}번 칸에 넣음", h => { var m = Make(); m.Socket = at; h.Add(m); return h; })); }
            if (options.Count == 0)
                for (var i = 0; i < handNow.Count; i++)
                    for (var len = 1; len <= 2 && i + len <= handNow.Count; len++)
                    {
                        var gone = handNow.Skip(i).Take(len).Select(c => c.Id).ToHashSet();
                        var rest = handNow.Where(c => !gone.Contains(c.Id)).ToList();
                        var names = string.Join("+", handNow.Skip(i).Take(len).Select(c => c.Name));
                        for (var st = 0; st + W(size) <= 10; st++)
                            if (Free(rest, st, W(size))) { var at = st; var g = gone; options.Add(($"{names} 빼고 {at}번 칸에 넣음", h => { h.RemoveAll(c => g.Contains(c.Id)); var m = Make(); m.Socket = at; h.Add(m); return h; })); }
                    }
            if (options.Count == 0) { cands.Add(new { name = nm, tier, price, skip = "넣을 칸 없음" }); continue; }
            var best = options.Select(o => (o, s: Score(Play(With(based, o.f), pick)))).MaxBy(x => x.s);
            var res = Play(With(based, best.o.f), measure);
            if (res.All(x => x.Win < 0)) unsolved++;
            cands.Add(new { name = nm, tier, price, how = best.o.how, econ = tags.Any(x => x.Contains("Econ") || x.Contains("Gold") || x.Contains("Income")), result = Diff(res) });
        }
        object? boughtVal = null;
        var bought = t.TryGetProperty("bought", out var bb) && bb.ValueKind == JsonValueKind.String ? bb.GetString() : null;
        if (!string.IsNullOrEmpty(bought))
        {
            var have = Hand(based).Where(c => c.Template == bought).ToList();
            boughtVal = have.Count == 1 ? Diff(Play(With(based, h => { h.RemoveAll(c => c.Id == have[0].Id); return h; }), measure)) : (object)"다음 전투 보드에 없음(보관함·판매·변신)";
        }
        lock (rows) rows.Add(new { run = t.GetProperty("run").GetString(), day = t.GetProperty("day").GetInt32(), hour = t.GetProperty("hour").GetInt32(),
            seq = t.GetProperty("seq").GetInt32(), encounter = t.GetProperty("encounter").GetString(), battle = bid, gold, fullWins = full.Count(x => x.Win == 1),
            candidates = cands, repackWins = repack.Count(x => x.Win == 1), handInfo, bought, boughtValue = boughtVal, unsolved, seconds = watch.Elapsed.TotalSeconds });
        Console.WriteLine($"{t.GetProperty("run").GetString()} {t.GetProperty("day").GetInt32()}일 {t.GetProperty("seq").GetInt32()} 후보 {cands.Count} {watch.Elapsed.TotalSeconds:0}초");
    });
    File.WriteAllText(outPath, JsonSerializer.Serialize(new { rows }, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals, WriteIndented = true }));
    return 0;
}


// 둘째 잣대: 산 카드를 뺀 다음 전투 보드에서 출발해, 후보(산 카드 포함)를 같은 방법으로 넣고
// dev·extra 기록 상대 중 날짜가 하루(모자라면 이틀) 안쪽인 상대 모두와 싸운 평균 이긴 비율을 낸다. 게임 밖 전용.
int ShopCf2(string specPath, string poolPath, string outPath, bool baseOnly)
{
    var spec = JsonDocument.Parse(File.ReadAllText(specPath)).RootElement.EnumerateArray().ToList();
    var pool = FoePool.Read(poolPath).Select(x => (id: x.Id, run: (string?)x.Run, day: x.Day)).ToList();
    var rows = new List<object>();
    string[] tiers = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"];
    int W(string size) => size switch { "Large" => 3, "Medium" => 2, _ => 1 };
    var based = new Dictionary<string, BattleData>();
    var cardSets = new Dictionary<string, JsonElement>();
    BattleData Based(string id)
    {
        lock (based)
        {
            if (based.TryGetValue(id, out var b)) return b;
            var (battle, _) = Load(id);
            var cs = new PowerMeter(CardsAt(battle.RecordedAtMs)).Cards;
            cardSets[id] = cs;
            return based[id] = BaseBoard.From(battle, cs);
        }
    }
    Parallel.ForEach(spec, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4") }, t =>
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var run = t.GetProperty("run").GetString()!; var day = t.GetProperty("day").GetInt32();
        var bid = t.GetProperty("battle").GetString()!;
        var me = Based(bid); JsonElement cards; lock (based) cards = cardSets[bid];
        var foes = pool.Where(f => Math.Abs(f.day - day) <= 1).ToList(); var window = 1;
        if (foes.Count < 5) { foes = pool.Where(f => Math.Abs(f.day - day) <= 2).ToList(); window = 2; }
        object Head(object? extra) => new { run, day, hour = t.GetProperty("hour").GetInt32(), seq = t.GetProperty("seq").GetInt32(), battle = bid, extra };
        if (foes.Count < 5) { lock (rows) rows.Add(new { head = Head(null), skip = $"상대 {foes.Count}명(이틀 안쪽)" }); return; }
        var foeBoards = foes.Select(f => (f, b: Based(f.id))).ToList();
        var per = Math.Max(3, (int)Math.Ceiling(90.0 / foes.Count));
        BattleData Versus(BattleData mine, BattleData foe)
        {
            var b = JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(mine))!;
            b.Cards.RemoveAll(c => !c.IsPlayer);
            foreach (var c in foe.Cards.Where(c => !c.IsPlayer))
            {
                var x = JsonSerializer.Deserialize<CardData>(JsonSerializer.Serialize(c))!; x.Id = "foe_" + x.Id; b.Cards.Add(x);
            }
            b.Opponent = new(foe.Opponent); b.OpponentHero = foe.OpponentHero; b.OpponentAttrsAreBase = foe.OpponentAttrsAreBase;
            return b;
        }
        // (상대 번호, 시드) 목록: 재기는 상대마다 per개, 고르기는 상대를 돌아가며 10개
        var measure = foeBoards.SelectMany((fb, i) => Enumerable.Range(1, per).Select(k => (i, k))).ToList();
        var pick = Enumerable.Range(0, 10).Select(n => (n % foeBoards.Count, 101 + n)).ToList();
        int[] Play(BattleData mine, List<(int i, int k)> plan)
        {
            var vs = new Dictionary<int, BattleData>();
            return [.. plan.Select(p =>
            {
                if (!vs.TryGetValue(p.i, out var b)) vs[p.i] = b = Versus(mine, foeBoards[p.i].b);
                try { return new Engine(b, cards, p.k).Run().Outcome == Outcome.PlayerWins ? 1 : 0; } catch { return -1; }
            })];
        }
        double Rate(int[] r) { var ok = r.Where(x => x >= 0).ToList(); return ok.Count == 0 ? double.NaN : ok.Average(); }
        List<CardData> Hand(BattleData b) => [.. b.Cards.Where(c => c.IsPlayer && c.Section == "Hand" && c.Type == "Item").OrderBy(c => c.Socket)];
        bool Free(IEnumerable<CardData> items, int st, int w) => st >= 0 && st + w <= 10 && items.All(c => c.Socket + W(c.Size) <= st || st + w <= c.Socket);
        // 출발 보드: 산 카드를 모두 뺀다(목록 순서는 그대로)
        var boughtT = t.TryGetProperty("bought", out var bb) && bb.ValueKind == JsonValueKind.String && bb.GetString() is { Length: > 0 } bs ? new[] { bs } : [];
        var start = JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(me))!;
        var removed = start.Cards.Select((c, i) => (c, i)).Where(x => x.c.IsPlayer && x.c.Section == "Hand" && boughtT.Contains(x.c.Template)).ToList();
        start.Cards.RemoveAll(c => removed.Any(r => r.c == c));
        var startRes = Play(start, measure);
        var foeInfo = foes.Select(f => new { f.id, f.day, sameRun = f.run == run }).ToList();
        int? selfCheck = null;
        if (removed.Count > 0)
        {
            // 같은 카드를 같은 자리, 같은 목록 순서로 다시 넣으면 원래 보드와 같아야 한다
            var back = JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(start))!;
            foreach (var (c, i) in removed.OrderBy(r => r.i)) back.Cards.Insert(i, JsonSerializer.Deserialize<CardData>(JsonSerializer.Serialize(c))!);
            var a = Play(back, measure); var o = Play(me, measure);
            selfCheck = a.Zip(o).Count(z => z.First != z.Second);
        }
        if (baseOnly)
        {
            lock (rows) rows.Add(new { head = Head(null), foes = foeInfo, window, per, startRate = Rate(startRes), startAll = startRes.All(x => x == 1) || startRes.All(x => x == 0), selfCheck, boughtRemoved = removed.Count });
            Console.WriteLine($"{run} {day}일 {watch.Elapsed.TotalSeconds:0}초");
            return;
        }
        var gold = t.GetProperty("gold").GetInt32(); var handNow = Hand(start);
        var cands = new List<object>();
        var items = t.GetProperty("shop").EnumerateArray().Select(x => (tpl: x.GetProperty("template").GetString()!, tier: x.GetProperty("tier").GetString()!, price: x.GetProperty("price").GetInt32(), name: x.GetProperty("name").GetString()!, bought: false)).Where(x => x.price <= gold).ToList();
        foreach (var r in removed) if (!items.Any(x => x.tpl == r.c.Template)) items.Add((r.c.Template, r.c.Tier, 0, r.c.Name, true));
        foreach (var it in items)
        {
            if (!cards.TryGetProperty(it.tpl, out var def) || def.GetProperty("Type").GetString() != "Item") { cands.Add(new { it.name, it.tier, it.price, skip = "아이템 정의 없음" }); continue; }
            var rm = removed.FirstOrDefault(r => r.c.Template == it.tpl);
            CardData Make()
            {
                if (rm.c != null) { var x = JsonSerializer.Deserialize<CardData>(JsonSerializer.Serialize(rm.c))!; return x; }
                var attrs = new Dictionary<string, int>();
                foreach (var name in tiers.TakeWhile(x => x != it.tier).Append(it.tier))
                    if (def.GetProperty("Tiers").TryGetProperty(name, out var step) && step.TryGetProperty("Attributes", out var at))
                        foreach (var x in at.EnumerateObject()) attrs[x.Name] = (int)x.Value.GetDouble();
                return new() { Id = "cf_" + it.tpl[..8], Template = it.tpl, Name = def.GetProperty("InternalName").GetString()!, Type = "Item", IsPlayer = true, Section = "Hand",
                    Size = def.GetProperty("Size").GetString()!, Tier = it.tier, Tags = [.. Compiler.Strings(def, "Tags")], HiddenTags = [.. Compiler.Strings(def, "HiddenTags")],
                    Heroes = [.. Compiler.Strings(def, "Heroes")], Attrs = attrs, AttrsAreBase = true };
            }
            var size = def.GetProperty("Size").GetString()!;
            BattleData Place(IEnumerable<string> drop, int st)
            {
                var b = JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(start))!;
                b.Cards.RemoveAll(c => drop.Contains(c.Id));
                var m = Make(); m.Socket = st;
                // 산 카드를 원래 자리에 넣을 때는 원래 목록 순서로
                var idx = rm.c != null && st == rm.c.Socket && !drop.Any() ? Math.Min(rm.i, b.Cards.Count) : b.Cards.Count;
                b.Cards.Insert(idx, m);
                return b;
            }
            var options = new List<(string how, BattleData b)>();
            for (var st = 0; st + W(size) <= 10; st++) if (Free(handNow, st, W(size))) options.Add(($"{st}번 칸", Place([], st)));
            if (options.Count == 0)
                for (var i = 0; i < handNow.Count; i++)
                    for (var len = 1; len <= 2 && i + len <= handNow.Count; len++)
                    {
                        var gone = handNow.Skip(i).Take(len).Select(c => c.Id).ToList();
                        var rest = handNow.Where(c => !gone.Contains(c.Id)).ToList();
                        for (var st = 0; st + W(size) <= 10; st++)
                            if (Free(rest, st, W(size))) options.Add(($"{string.Join("+", handNow.Skip(i).Take(len).Select(c => c.Name))} 빼고 {st}번 칸", Place(gone, st)));
                    }
            if (options.Count == 0) { cands.Add(new { it.name, it.tier, it.price, skip = "넣을 칸 없음" }); continue; }
            var best = options.Count == 1 ? options[0] : options.MaxBy(o => Play(o.b, pick).Where(x => x >= 0).Sum())!;
            var res = Play(best.b, measure);
            cands.Add(new { it.name, it.tier, it.price, template = it.tpl, it.bought, how = best.how, rate = Rate(res), errors = res.Count(x => x < 0),
                paired = Paired.Of([.. res.Zip(startRes).Where(z => z.First >= 0 && z.Second >= 0).Select(z => (double)(z.First - z.Second))]) });
        }
        lock (rows) rows.Add(new { head = Head(null), foes = foeInfo, window, per, startRate = Rate(startRes), startAll = startRes.All(x => x == 1) || startRes.All(x => x == 0), selfCheck,
            bought = boughtT, candidates = cands, seconds = watch.Elapsed.TotalSeconds });
        Console.WriteLine($"{run} {day}일 {t.GetProperty("seq").GetInt32()} 후보 {cands.Count} {watch.Elapsed.TotalSeconds:0}초");
    });
    File.WriteAllText(outPath, JsonSerializer.Serialize(new { rows }, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals, WriteIndented = true }));
    return 0;
}


// 이벤트 값 정답지: 개발용 판의 날마다 보드에 ① 최대 체력 +레벨×20 ② 스킬 한 장 한 등급 ③ 아이템 한 장 한 등급을 하나씩 넣고,
// (가) 하루(모자라면 이틀) 안쪽 기록 상대와의 승률·남은 체력 차이 변화 (나) PowerMeter 공격·버티기 변화를 짝으로 잰다. 게임 밖 전용.
int EventVal(string poolPath, string runsCsv, string outPath)
{
    var runs = runsCsv.Split(',');
    var pool = FoePool.Read(poolPath).Select(x => (id: x.Id, run: x.Run, day: x.Day)).ToList();
    var boards = pool.Where(x => runs.Contains(x.run)).ToList();
    string[] tiers = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"];
    var cache = new Dictionary<string, (BattleData b, PowerMeter m, int level)>();
    (BattleData b, PowerMeter m, int level) Based(string id)
    {
        lock (cache)
        {
            if (cache.TryGetValue(id, out var c)) return c;
            var (battle, _) = Load(id);
            var m = new PowerMeter(CardsAt(battle.RecordedAtMs));
            return cache[id] = (BaseBoard.From(battle, m.Cards), m, battle.Player.GetValueOrDefault("Level", 0));
        }
    }
    var threads = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4");
    // 허수아비 세기: 상대 풀 전투의 상대 쪽 공격 곡선(Score와 같은 방법)
    var foeCurves = new List<(int Day, int Health, double[] Curve, int Cards, int Cooldown)>();
    Parallel.ForEach(pool, new ParallelOptions { MaxDegreeOfParallelism = threads }, f =>
    {
        var (battle, _) = Load(f.id);
        var meter = Based(f.id).m;
        var board = PowerMeter.FromBattle(battle, meter.Cards, false);
        var probe = new PowerPressure(f.day, battle.Player.GetValueOrDefault("HealthMax", 1000), [.. Enumerable.Range(0, 31).Select(_ => 0.0)], 0, 0, "");
        var r = meter.Measure(board, probe, runs: 20);
        var items = battle.Cards.Where(c => !c.IsPlayer && c.Type == "Item" && c.Section != "Stash" && c.Attrs.GetValueOrDefault("CooldownMax") > 0).ToList();
        var cooldown = items.Count == 0 ? 5000 : items.Select(c => c.Attrs["CooldownMax"]).Order().ElementAt(items.Count / 2);
        if (r.Error == null) lock (foeCurves) foeCurves.Add((f.day, battle.Opponent.GetValueOrDefault("HealthMax", 1000), r.Damage, items.Count, cooldown));
    });
    var rows = new List<object>();
    Parallel.ForEach(boards, new ParallelOptions { MaxDegreeOfParallelism = threads }, bd =>
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var (me, meter, level) = Based(bd.id); var cards = meter.Cards;
        var foes = pool.Where(f => f.id != bd.id && Math.Abs(f.day - bd.day) <= 1).ToList(); var window = 1;
        if (foes.Count < 5) { foes = pool.Where(f => f.id != bd.id && Math.Abs(f.day - bd.day) <= 2).ToList(); window = 2; }
        object Head() => new { run = bd.run, day = bd.day, battle = bd.id, level, window, foes = foes.Count, sameRun = foes.Count(f => f.run == bd.run) };
        if (foes.Count < 5) { lock (rows) rows.Add(new { head = Head(), skip = $"상대 {foes.Count}명(이틀 안쪽)" }); return; }
        var foeBoards = foes.Select(f => Based(f.id).b).ToList();
        var per = Math.Max(3, (int)Math.Ceiling(90.0 / foes.Count));
        var plan = foeBoards.SelectMany((_, i) => Enumerable.Range(1, per).Select(k => (i, k))).ToList();
        BattleData Copy(BattleData b) => JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(b))!;
        BattleData Versus(BattleData mine, BattleData foe)
        {
            var b = Copy(mine);
            b.Cards.RemoveAll(c => !c.IsPlayer);
            foreach (var c in foe.Cards.Where(c => !c.IsPlayer))
            { var x = JsonSerializer.Deserialize<CardData>(JsonSerializer.Serialize(c))!; x.Id = "foe_" + x.Id; b.Cards.Add(x); }
            b.Opponent = new(foe.Opponent); b.OpponentHero = foe.OpponentHero; b.OpponentAttrsAreBase = foe.OpponentAttrsAreBase;
            return b;
        }
        (int Win, double Margin)[] Play(BattleData mine)
        {
            var vs = new Dictionary<int, BattleData>();
            return [.. plan.Select(p =>
            {
                if (!vs.TryGetValue(p.i, out var b)) vs[p.i] = b = Versus(mine, foeBoards[p.i]);
                try
                {
                    var e = new Engine(b, cards, p.k);
                    var won = e.Run().Outcome == Outcome.PlayerWins ? 1 : 0;
                    double Left(Player pl) => Math.Max(0, pl.V[Attr.Health]) / (double)Math.Max(1, pl.V[Attr.HealthMax]);
                    return (won, Left(e.Player) - Left(e.Opponent));
                }
                catch { return (-1, double.NaN); }
            })];
        }
        var pressure = PowerCli.PressureFor(bd.day, foeCurves);
        BattleData Solo(BattleData b)
        {
            var s = Copy(b); s.Cards.RemoveAll(c => !c.IsPlayer); s.Opponent = []; return s;
        }
        var baseRes = Play(me);
        var baseErr = baseRes.Count(x => x.Win < 0);
        var basePow = meter.Measure(Solo(me), pressure, runs: 20);
        if (baseErr > 0 || basePow.Error != null)
        { lock (rows) rows.Add(new { head = Head(), skip = basePow.Error ?? $"엔진 오류 {baseErr}전투" }); return; }
        var changes = new List<(string kind, string card, string from, string to, BattleData b)>();
        { var b = Copy(me); var add = level * 20; b.Player["HealthMax"] = b.Player.GetValueOrDefault("HealthMax") + add; b.Player["Health"] = b.Player.GetValueOrDefault("Health") + add; changes.Add(("health", $"+{add}", "", "", b)); }
        Dictionary<string, double> TierAttrs(JsonElement def, string tier)
        {
            var a = new Dictionary<string, double>();
            foreach (var name in tiers.TakeWhile(t => t != tier).Append(tier))
                if (def.GetProperty("Tiers").TryGetProperty(name, out var step) && step.TryGetProperty("Attributes", out var at))
                    foreach (var x in at.EnumerateObject()) a[x.Name] = x.Value.GetDouble();
            return a;
        }
        var skipped = new List<object>();
        foreach (var c in me.Cards.Where(c => c.IsPlayer && c.Section != "Stash" && c.Type is "Item" or "Skill"))
        {
            var i = Array.IndexOf(tiers, c.Tier);
            if (i < 0 || i >= 3) continue; // Diamond 이상은 올리지 않음
            var to = tiers[i + 1];
            if (!cards.TryGetProperty(c.Template, out var def) || !def.GetProperty("Tiers").TryGetProperty(to, out _)) { skipped.Add(new { card = c.Name, c.Tier, why = $"GameData에 {to} 등급 없음" }); continue; }
            var b = Copy(me); var x = b.Cards.First(y => y.Id == c.Id);
            var cur = TierAttrs(def, c.Tier); var up = TierAttrs(def, to);
            foreach (var k in up.Keys)
                x.Attrs[k] = (int)Math.Round(x.Attrs.GetValueOrDefault(k, (int)cur.GetValueOrDefault(k)) + up[k] - cur.GetValueOrDefault(k));
            x.Tier = to;
            changes.Add((c.Type == "Skill" ? "skill" : "item", c.Name, c.Tier, to, b));
        }
        var outs = new List<object>();
        double Rate((int Win, double Margin)[] r) => r.Average(x => (double)x.Win);
        foreach (var ch in changes)
        {
            var r = Play(ch.b); var err = r.Count(x => x.Win < 0);
            var pw = meter.Measure(Solo(ch.b), pressure, runs: 20);
            if (err > 0 || pw.Error != null) { outs.Add(new { ch.kind, ch.card, ch.from, ch.to, skip = pw.Error ?? $"엔진 오류 {err}전투" }); continue; }
            var z = r.Zip(baseRes).ToList();
            outs.Add(new
            {
                ch.kind, ch.card, ch.from, ch.to,
                rate = Rate(r), baseRate = Rate(baseRes), flips = z.Count(q => q.First.Win != q.Second.Win),
                margin = Paired.Of([.. z.Select(q => q.First.Margin - q.Second.Margin)]),
                kill = pw.KillSeconds, baseKill = basePow.KillSeconds, survive = pw.SurviveSeconds, baseSurvive = basePow.SurviveSeconds,
                health30 = pw.Health30, baseHealth30 = basePow.Health30,
            });
        }
        lock (rows) rows.Add(new { head = Head(), per, n = plan.Count, approx = basePow.Approximate, changes = outs, skipped, seconds = watch.Elapsed.TotalSeconds });
        Console.WriteLine($"{bd.run} {bd.day}일 변경 {outs.Count} {watch.Elapsed.TotalSeconds:0}초");
    });
    File.WriteAllText(outPath, JsonSerializer.Serialize(new { rows }, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals, WriteIndented = true }));
    return 0;
}


// 카드별 효과: 카드(템플릿, 등급)마다 그 영웅이 쓸 수 있는 개발용 보드 K개에서 하루(모자라면 이틀) 안쪽 기록 상대와 짝으로 잰다.
//   add = (그 카드가 있는 보드) − (없는 보드): 가진 카드는 빼서 칸을 비우고, 없는 카드는 빈 칸(스킬은 그냥)에 넣는다.
//   up  = (한 등급 올린 보드) − (그 카드가 있는 보드), Diamond 아래만.
// 대상은 개발용 보드의 카드와 extra 파일([{template, tier}])의 카드. 봉인 판이 풀에 있으면 멈춘다. 게임 밖 전용.
int CardFx(string poolPath, string runsCsv, string outPath, int perCard, string? extraPath)
{
    var runs = runsCsv.Split(',');
    var pool = FoePool.Read(poolPath).Select(x => (id: x.Id, run: x.Run, day: x.Day)).ToList();
    var exclude = (Environment.GetEnvironmentVariable("CARDFX_EXCLUDE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    var boards = pool.Where(x => runs.Contains(x.run) && !exclude.Contains(x.id)).ToList();
    string[] tiers = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"];
    int W(string size) => size switch { "Large" => 3, "Medium" => 2, _ => 1 };
    var cache = new Dictionary<string, (BattleData b, JsonElement cards)>();
    (BattleData b, JsonElement cards) Based(string id)
    {
        lock (cache)
        {
            if (cache.TryGetValue(id, out var c)) return c;
            var (battle, _) = Load(id);
            var cs = new PowerMeter(CardsAt(battle.RecordedAtMs)).Cards;
            return cache[id] = (BaseBoard.From(battle, cs), cs);
        }
    }
    foreach (var bd in pool) Based(bd.id);
    var targets = boards.SelectMany(bd => Based(bd.id).b.Cards.Where(c => c.IsPlayer && c.Section != "Stash" && c.Type is "Item" or "Skill").Select(c => (c.Template, c.Tier)))
        .ToList();
    if (extraPath != null)
        targets.AddRange(JsonDocument.Parse(File.ReadAllText(extraPath)).RootElement.EnumerateArray().Select(x => (x.GetProperty("template").GetString()!, x.GetProperty("tier").GetString()!)));
    targets = [.. targets.Where(t => Array.IndexOf(tiers, t.Item2) >= 0).Distinct()];
    Console.WriteLine($"카드 {targets.Count}개, 보드 {boards.Count}개");
    Dictionary<string, int> TierAttrs(JsonElement def, string tier)
    {
        var a = new Dictionary<string, int>();
        foreach (var name in tiers.TakeWhile(t => t != tier).Append(tier))
            if (def.GetProperty("Tiers").TryGetProperty(name, out var step) && step.TryGetProperty("Attributes", out var at))
                foreach (var x in at.EnumerateObject()) a[x.Name] = (int)x.Value.GetDouble();
        return a;
    }
    BattleData Copy(BattleData b) => JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(b))!;
    BattleData Versus(BattleData mine, BattleData foe)
    {
        var b = Copy(mine);
        b.Cards.RemoveAll(c => !c.IsPlayer);
        foreach (var c in foe.Cards.Where(c => !c.IsPlayer))
        { var x = JsonSerializer.Deserialize<CardData>(JsonSerializer.Serialize(c))!; x.Id = "foe_" + x.Id; b.Cards.Add(x); }
        b.Opponent = new(foe.Opponent); b.OpponentHero = foe.OpponentHero; b.OpponentAttrsAreBase = foe.OpponentAttrsAreBase;
        return b;
    }
    var fightsPerSide = int.Parse(Environment.GetEnvironmentVariable("CARDFX_FIGHTS") ?? "45");
    var rows = new List<object>();
    var watchAll = System.Diagnostics.Stopwatch.StartNew();
    Parallel.ForEach(targets, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4") }, t =>
    {
        var (tpl, tier) = t;
        var ti = Array.IndexOf(tiers, tier);
        var to = ti < 3 ? tiers[ti + 1] : null;
        var samples = new List<object>(); var skipped = new Dictionary<string, int>();
        void Skip(string why) { skipped[why] = skipped.GetValueOrDefault(why) + 1; }
        string type = "", name = "";
        var order = boards.OrderByDescending(bd => Based(bd.id).b.Cards.Any(c => c.IsPlayer && c.Template == tpl && c.Section != "Stash"))
            .ThenBy(bd => bd.run).ThenBy(bd => bd.day).ToList();
        foreach (var bd in order)
        {
            if (samples.Count >= perCard) break;
            var (me, cards) = Based(bd.id);
            if (!cards.TryGetProperty(tpl, out var def) || !def.GetProperty("Tiers").TryGetProperty(tier, out _)) { Skip($"GameData에 {tier} 없음"); continue; }
            type = def.GetProperty("Type").GetString()!; name = def.GetProperty("InternalName").GetString()!;
            if (type is not ("Item" or "Skill")) { Skip("아이템·스킬 아님"); break; }
            var heroes = Compiler.Strings(def, "Heroes").ToList();
            var hero = me.PlayerHero == "TheDragons" ? "Hero8" : me.PlayerHero ?? ""; // 전투 기록은 TheDragons, 카드 자료는 Hero8
            if (heroes.Count > 0 && !heroes.Contains(hero) && !heroes.Contains("Common")) { Skip("다른 영웅 카드"); continue; }
            var with = Copy(me);
            var have = with.Cards.Where(c => c.IsPlayer && c.Section != "Stash" && c.Template == tpl).ToList();
            CardData x; BattleData without; string how;
            if (have.Count == 1 && have[0].Tier == tier)
            {
                x = have[0]; how = "가진 카드";
                without = Copy(me); without.Cards.RemoveAll(c => c.Id == x.Id);
            }
            else if (have.Count > 0) { Skip("같은 카드가 다른 등급이거나 둘 이상"); continue; }
            else
            {
                var size = def.GetProperty("Size").GetString()!;
                x = new() { Id = "fx_" + tpl[..8], Template = tpl, Name = name, Type = type, IsPlayer = true, Section = "Hand", Size = size, Tier = tier,
                    Tags = [.. Compiler.Strings(def, "Tags")], HiddenTags = [.. Compiler.Strings(def, "HiddenTags")], Heroes = heroes, Attrs = TierAttrs(def, tier), AttrsAreBase = true, Socket = -1 };
                if (type == "Item")
                {
                    var hand = with.Cards.Where(c => c.IsPlayer && c.Section == "Hand" && c.Type == "Item").ToList();
                    var st = Enumerable.Range(0, 11 - W(size)).Where(s0 => hand.All(c => c.Socket + W(c.Size) <= s0 || s0 + W(size) <= c.Socket)).DefaultIfEmpty(-1).First();
                    if (st < 0) { Skip("빈 칸 없음"); continue; }
                    x.Socket = st;
                }
                with.Cards.Add(x); how = "넣음"; without = me;
            }
            BattleData? high = null;
            if (to != null && def.GetProperty("Tiers").TryGetProperty(to, out _))
            {
                high = Copy(with); var y = high.Cards.First(c => c.Id == x.Id);
                var cur = TierAttrs(def, tier); var up = TierAttrs(def, to);
                foreach (var k in up.Keys) y.Attrs[k] = y.Attrs.GetValueOrDefault(k, cur.GetValueOrDefault(k)) + up[k] - cur.GetValueOrDefault(k);
                y.Tier = to;
            }
            var foes = pool.Where(f => f.id != bd.id && Math.Abs(f.day - bd.day) <= 1).ToList();
            if (foes.Count < 5) foes = pool.Where(f => f.id != bd.id && Math.Abs(f.day - bd.day) <= 2).ToList();
            if (foes.Count < 5) { Skip("상대 부족"); continue; }
            var per = Math.Max(2, (int)Math.Ceiling((double)fightsPerSide / foes.Count));
            var plan = foes.SelectMany((f, i) => Enumerable.Range(1, per).Select(k => (i, k))).ToList();
            var fb = foes.Select(f => Based(f.id).b).ToList();
            (int Win, double Margin)[] Play(BattleData mine)
            {
                var vs = new Dictionary<int, BattleData>();
                return [.. plan.Select(p =>
                {
                    if (!vs.TryGetValue(p.i, out var b)) vs[p.i] = b = Versus(mine, fb[p.i]);
                    try
                    {
                        var e = new Engine(b, cards, p.k);
                        var won = e.Run().Outcome == Outcome.PlayerWins ? 1 : 0;
                        double Left(Player pl) => Math.Max(0, pl.V[Attr.Health]) / (double)Math.Max(1, pl.V[Attr.HealthMax]);
                        return (won, Left(e.Player) - Left(e.Opponent));
                    }
                    catch { return (-1, double.NaN); }
                })];
            }
            var w = Play(with); var o = Play(without); var h = high == null ? null : Play(high);
            if (w.Any(q => q.Win < 0) || o.Any(q => q.Win < 0) || (h?.Any(q => q.Win < 0) ?? false)) { Skip("엔진 오류"); continue; }
            double M((int Win, double Margin)[] a, (int Win, double Margin)[] b) => a.Zip(b).Average(z => z.First.Margin - z.Second.Margin) * 100;
            double R((int Win, double Margin)[] a, (int Win, double Margin)[] b) => (a.Average(q => (double)q.Win) - b.Average(q => (double)q.Win)) * 100;
            samples.Add(new { run = bd.run, how, n = plan.Count, add = M(w, o), addWin = R(w, o), up = h == null ? (double?)null : M(h, w), upWin = h == null ? (double?)null : R(h, w) });
        }
        lock (rows) rows.Add(new { template = tpl, type, name, tier, to, samples, skipped });
        if (rows.Count % 20 == 0) Console.WriteLine($"{rows.Count}/{targets.Count} {watchAll.Elapsed.TotalSeconds:0}초");
    });
    File.WriteAllText(outPath, JsonSerializer.Serialize(new { rows }, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals, WriteIndented = true }));
    return 0;
}


// 10승 덱 보드로 카드 효과: 영웅의 10승 덱(카드·자리·등급·인챈트)을 보드로 쓰고, 자주 나온 (카드, 등급)부터 그 카드가 든 덱 K개에서
//   add = (그 카드가 있는 덱) − (그 카드를 뺀 덱), up = 한 등급 올린 덱 − 원래 덱 을 같은 시드 짝으로 잰다.
// 상대(mode): tenwin = 다른 영웅들의 10승 덱(고정 15개), records = 봉인 판을 뺀 기록 상대 중 날짜가 가장 가까운 15개.
// 10승 자료에는 스킬·레벨·영구 증가가 없어 절대 세기는 실제와 다르다. 같은 덱 안의 차이만 쓴다. 게임 밖 전용.
int TenFx(string buildsPath, string poolPath, string heroName, string mode, string outPath, int perCard, int limit)
{
    using var buildsDoc = JsonDocument.Parse(File.ReadAllBytes(buildsPath));
    var bj = buildsDoc.RootElement;
    var pool = FoePool.Read(poolPath);
    var cards = CardsAt(long.MaxValue);
    var ids = bj.GetProperty("cards").EnumerateArray().Select(x => x.GetString()!).ToList();
    var enchants = bj.GetProperty("enchantments").EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Null ? null : x.GetString()).ToList();
    string[] tiers = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"];
    string[] sizes = ["", "Small", "Medium", "Large"];
    // 날짜별 체력: 기록 전투의 최대 체력 가운데 값(가정)
    var recs = pool.Select(f => (f, b: Load(f.Id).Item1)).ToList();
    int HealthAt(int day) { var v = recs.Select(r => (d: Math.Abs(r.f.Day - day), h: r.b.Player.GetValueOrDefault("HealthMax", 1000))).OrderBy(x => x.d).Take(9).Select(x => x.h).Order().ToList(); return v[v.Count / 2]; }
    Dictionary<string, int> TierAttrs(JsonElement def, int tier)
    {
        var a = new Dictionary<string, int>();
        for (var t = 0; t <= tier; t++)
            if (def.GetProperty("Tiers").TryGetProperty(tiers[t], out var level) && level.TryGetProperty("Attributes", out var at) && at.ValueKind == JsonValueKind.Object)
                foreach (var x in at.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Number)) a[x.Name] = (int)x.Value.GetDouble();
        return a;
    }
    List<CardData> Cards(JsonElement build, bool player)
    {
        var list = new List<CardData>(); var n = 0;
        foreach (var slot in build[1].EnumerateArray())
        {
            var template = ids[slot[0].GetInt32()];
            if (!cards.TryGetProperty(template, out var def)) continue;
            var tier = Math.Clamp(slot[2].GetInt32() - 1, 0, 4);
            var attrs = TierAttrs(def, tier);
            var enchant = enchants[slot[3].GetInt32()];
            if (enchant != null && def.TryGetProperty("Enchantments", out var all) && all.ValueKind == JsonValueKind.Object
                && all.TryGetProperty(enchant, out var e) && e.TryGetProperty("Attributes", out var ea) && ea.ValueKind == JsonValueKind.Object)
                foreach (var x in ea.EnumerateObject().Where(x => x.Value.ValueKind == JsonValueKind.Number)) attrs[x.Name] = attrs.GetValueOrDefault(x.Name) + (int)x.Value.GetDouble();
            list.Add(new CardData
            {
                Id = (player ? "c" : "foe_c") + n++, Template = template, Name = def.TryGetProperty("InternalName", out var nm) ? nm.GetString()! : template,
                Type = def.GetProperty("Type").GetString()!, IsPlayer = player, Section = "Hand", Socket = slot[1].GetInt32(),
                Size = sizes[Math.Clamp(slot[4].GetInt32(), 1, 3)], Tier = tiers[tier], Enchant = enchant,
                Tags = [.. Compiler.Strings(def, "Tags")], HiddenTags = [.. Compiler.Strings(def, "HiddenTags")], Heroes = [.. Compiler.Strings(def, "Heroes")],
                Attrs = attrs, AttrsAreBase = true,
            });
        }
        return list;
    }
    Dictionary<string, int> Stats(int h) => new() { ["Health"] = h, ["HealthMax"] = h, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 };
    var heroes = bj.GetProperty("heroes");
    var mine = heroes.GetProperty(heroName).GetProperty("builds").EnumerateArray().ToList();
    // 상대 15개: tenwin은 다른 영웅 덱을 고르게, records는 날짜를 맞춰 덱마다 고른다
    var rng = new Random(20261223);
    var otherBuilds = heroes.EnumerateObject().Where(h => h.Name != heroName).SelectMany(h => h.Value.GetProperty("builds").EnumerateArray().Select(b => (hero: h.Name, b))).ToList();
    var tenFoes = Enumerable.Range(0, 15).Select(_ => otherBuilds[rng.Next(otherBuilds.Count)]).ToList();
    List<(Dictionary<string, int> stats, string hero, List<CardData> cards, bool baseAttrs)> FoesFor(int day)
    {
        if (mode == "tenwin")
            return [.. tenFoes.Select(f => (Stats(HealthAt(f.b[2][3].GetInt32())), f.hero, Cards(f.b, false), true))];
        return [.. recs.OrderBy(r => Math.Abs(r.f.Day - day)).ThenBy(r => r.f.Id).Take(15).Select(r =>
        {
            var bb = BaseBoard.From(r.b, new PowerMeter(CardsAt(r.b.RecordedAtMs)).Cards);
            return (new Dictionary<string, int>(bb.Opponent), bb.OpponentHero ?? "", bb.Cards.Where(c => !c.IsPlayer).Select(c => { var x = JsonSerializer.Deserialize<CardData>(JsonSerializer.Serialize(c))!; x.Id = "foe_" + x.Id; return x; }).ToList(), bb.OpponentAttrsAreBase);
        })];
    }
    var foeCache = new Dictionary<int, List<(Dictionary<string, int> stats, string hero, List<CardData> cards, bool baseAttrs)>>();
    List<(Dictionary<string, int> stats, string hero, List<CardData> cards, bool baseAttrs)> Foes(int day) { lock (foeCache) return foeCache.TryGetValue(day, out var f) ? f : foeCache[day] = FoesFor(day); }
    var seeds = int.Parse(Environment.GetEnvironmentVariable("TENFX_SEEDS") ?? "4");
    (int Win, double Margin)[] Play(List<CardData> my, int day)
    {
        var foes = Foes(day); var h = HealthAt(day);
        return [.. foes.SelectMany(f => Enumerable.Range(1, seeds).Select(k =>
        {
            var b = new BattleData { Id = "tenfx", Day = day, PlayerHero = heroName, Player = Stats(h), PlayerAttrsAreBase = true, Opponent = new(f.stats), OpponentHero = f.hero, OpponentAttrsAreBase = f.baseAttrs,
                Cards = [.. my.Select(c => JsonSerializer.Deserialize<CardData>(JsonSerializer.Serialize(c))!), .. f.cards.Select(c => JsonSerializer.Deserialize<CardData>(JsonSerializer.Serialize(c))!)] };
            try
            {
                var e = new Engine(b, cards, k);
                var won = e.Run().Outcome == Outcome.PlayerWins ? 1 : 0;
                double Left(Player pl) => Math.Max(0, pl.V[Attr.Health]) / (double)Math.Max(1, pl.V[Attr.HealthMax]);
                return (won, Left(e.Player) - Left(e.Opponent));
            }
            catch { return (-1, double.NaN); }
        }))];
    }
    var onlyPath = Environment.GetEnvironmentVariable("TENFX_ONLY"); // 「template|tier」 줄 목록이면 그 카드만
    var only = onlyPath == null ? null : File.ReadAllLines(onlyPath).ToHashSet();
    var decks = mine.Select((b, i) => (i, day: b[2][3].GetInt32(), cards: Cards(b, true))).ToList();
    var perDeck = int.Parse(Environment.GetEnvironmentVariable("TENFX_PERDECK") ?? "0");
    if (perDeck > 0)
    {
        // 덱마다 아이템을 하나씩 뺀 값(있는 덱 − 뺀 덱)을 (덱, 카드)별로 남긴다. 덱은 목록에서 같은 간격으로 perDeck개.
        var stepD = Math.Max(1.0, decks.Count / (double)perDeck);
        var chosen = Enumerable.Range(0, Math.Min(perDeck, decks.Count)).Select(k => decks[(int)(k * stepD)]).ToList();
        var drows = new List<object>(); var dinfo = new Dictionary<string, object>(); var wd = System.Diagnostics.Stopwatch.StartNew();
        Parallel.ForEach(chosen, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4") }, d =>
        {
            var id = $"{heroName}-{d.i}";
            var w = Play(d.cards, d.day); var list = new List<object>();
            if (w.Any(q => q.Win < 0)) return;
            foreach (var c in d.cards.Where(c => c.Type == "Item"))
            {
                var o = Play([.. d.cards.Where(x => x != c)], d.day);
                if (o.Any(q => q.Win < 0)) continue;
                list.Add(new { deck = id, template = c.Template, kind = "insert", from = (string?)null, to = c.Tier, n = Foes(d.day).Count,
                    margin_pp = w.Zip(o).Average(z => z.First.Margin - z.Second.Margin) * 100 });
            }
            lock (drows) { drows.AddRange(list); dinfo[id] = new { hero = heroName == "TheDragons" ? "Hero8" : heroName, cards = d.cards.Select(c => c.Template).ToList() }; if (dinfo.Count % 50 == 0) Console.WriteLine($"{dinfo.Count}/{chosen.Count} {wd.Elapsed.TotalSeconds:0}초"); }
        });
        File.WriteAllText(outPath, JsonSerializer.Serialize(new { decks = dinfo, rows = drows }, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals }));
        return 0;
    }
    var freq = decks.SelectMany(d => d.cards.Where(c => c.Type == "Item").Select(c => (c.Template, c.Tier)).Distinct().Select(k => (k, d.i)))
        .GroupBy(x => x.k).OrderByDescending(g => g.Count())
        .Where(g => only == null || only.Contains(g.Key.Template + "|" + g.Key.Tier)).Take(limit).ToList();
    Console.WriteLine($"{heroName} 덱 {decks.Count}개, 카드 {freq.Count}개, 상대 {mode}");
    var rows = new List<object>(); var watch = System.Diagnostics.Stopwatch.StartNew();
    Parallel.ForEach(freq, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4") }, g =>
    {
        var (tpl, tier) = g.Key; var ti = Array.IndexOf(tiers, tier);
        var have = g.Select(x => x.i).ToList(); var step = Math.Max(1.0, have.Count / (double)perCard);
        var pick = Enumerable.Range(0, Math.Min(perCard, have.Count)).Select(k => have[(int)(k * step)]).Distinct().ToList();
        var def = cards.GetProperty(tpl);
        var canUp = ti < 3 && def.GetProperty("Tiers").TryGetProperty(tiers[ti + 1], out _);
        var samples = new List<object>(); var errors = 0;
        foreach (var di in pick)
        {
            var d = decks[di];
            var card = d.cards.First(c => c.Template == tpl && c.Tier == tier);
            var without = d.cards.Where(c => c != card).ToList();
            List<CardData>? up = null;
            if (canUp)
            {
                up = d.cards.Select(c => JsonSerializer.Deserialize<CardData>(JsonSerializer.Serialize(c))!).ToList();
                var y = up.First(c => c.Id == card.Id);
                var cur = TierAttrs(def, ti); var nx = TierAttrs(def, ti + 1);
                foreach (var k in nx.Keys) y.Attrs[k] = y.Attrs.GetValueOrDefault(k, cur.GetValueOrDefault(k)) + nx[k] - cur.GetValueOrDefault(k);
                y.Tier = tiers[ti + 1];
            }
            var w = Play(d.cards, d.day); var o = Play(without, d.day); var u = up == null ? null : Play(up, d.day);
            if (w.Any(q => q.Win < 0) || o.Any(q => q.Win < 0) || (u?.Any(q => q.Win < 0) ?? false)) { errors++; continue; }
            double M((int Win, double Margin)[] a, (int Win, double Margin)[] b) => a.Zip(b).Average(z => z.First.Margin - z.Second.Margin) * 100;
            double R((int Win, double Margin)[] a, (int Win, double Margin)[] b) => (a.Average(q => (double)q.Win) - b.Average(q => (double)q.Win)) * 100;
            samples.Add(new { baseWin = w.Average(q => (double)q.Win) * 100, add = M(w, o), addWin = R(w, o), up = u == null ? (double?)null : M(u, w), upWin = u == null ? (double?)null : R(u, w) });
        }
        lock (rows) rows.Add(new { template = tpl, tier, to = canUp ? tiers[ti + 1] : null, decks = have.Count, samples, errors });
        if (rows.Count % 25 == 0) Console.WriteLine($"{rows.Count}/{freq.Count} {watch.Elapsed.TotalSeconds:0}초");
    });
    File.WriteAllText(outPath, JsonSerializer.Serialize(new { hero = heroName, mode, perCard, seeds, rows }, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals, WriteIndented = true }));
    return 0;
}


// 갈 곳 시험 정답: 보드(다음 전투)마다 행동(add 아이템, health 최대 체력, skillup 가진 스킬 한 등급)을 하나씩 해 보고
// 하루(모자라면 이틀) 안쪽 기록 상대와 같은 시드로 짝지어 남은 체력 차이·승률 변화를 잰다. 봉인 판이 풀에 있으면 멈춘다. 게임 밖 전용.
int EncVal(string specPath, string poolPath, string outPath)
{
    var pool = FoePool.Read(poolPath);
    var spec = JsonDocument.Parse(File.ReadAllText(specPath)).RootElement.EnumerateArray().ToList();
    string[] tiers = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"];
    int W(string size) => size switch { "Large" => 3, "Medium" => 2, _ => 1 };
    var cache = new Dictionary<string, (BattleData b, JsonElement cards)>();
    (BattleData b, JsonElement cards) Based(string id)
    {
        lock (cache)
        {
            if (cache.TryGetValue(id, out var c)) return c;
            var (battle, _) = Load(id);
            var cs = new PowerMeter(CardsAt(battle.RecordedAtMs)).Cards;
            return cache[id] = (BaseBoard.From(battle, cs), cs);
        }
    }
    Dictionary<string, int> TierAttrs(JsonElement def, string tier)
    {
        var a = new Dictionary<string, int>();
        foreach (var name in tiers.TakeWhile(t => t != tier).Append(tier))
            if (def.GetProperty("Tiers").TryGetProperty(name, out var step) && step.TryGetProperty("Attributes", out var at))
                foreach (var x in at.EnumerateObject()) a[x.Name] = (int)x.Value.GetDouble();
        return a;
    }
    BattleData Copy(BattleData b) => JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(b))!;
    var fights = int.Parse(Environment.GetEnvironmentVariable("ENCVAL_FIGHTS") ?? "90");
    var rows = new List<object>(); var watch = System.Diagnostics.Stopwatch.StartNew();
    Parallel.ForEach(spec, new ParallelOptions { MaxDegreeOfParallelism = int.Parse(Environment.GetEnvironmentVariable("POWER_THREADS") ?? "4") }, sp =>
    {
        var bid = sp.GetProperty("battle").GetString()!;
        var (me, cards) = Based(bid); var day = me.Day;
        var foes = pool.Where(f => f.Id != bid && Math.Abs(f.Day - day) <= 1).ToList();
        if (foes.Count < 5) foes = pool.Where(f => f.Id != bid && Math.Abs(f.Day - day) <= 2).ToList();
        if (foes.Count < 5) { lock (rows) rows.Add(new { battle = bid, skip = "상대 부족" }); return; }
        var per = Math.Max(2, (int)Math.Ceiling((double)fights / foes.Count));
        var plan = foes.SelectMany((f, i) => Enumerable.Range(1, per).Select(k => (i, k))).ToList();
        var fb = foes.Select(f => Based(f.Id).b).ToList();
        (int Win, double Margin)[] Play(BattleData mine, int seedAdd = 0)
        {
            var vs = new Dictionary<int, BattleData>();
            return [.. plan.Select(p =>
            {
                if (!vs.TryGetValue(p.i, out var b))
                {
                    b = Copy(mine); b.Cards.RemoveAll(c => !c.IsPlayer);
                    foreach (var c in fb[p.i].Cards.Where(c => !c.IsPlayer)) { var x = JsonSerializer.Deserialize<CardData>(JsonSerializer.Serialize(c))!; x.Id = "foe_" + x.Id; b.Cards.Add(x); }
                    b.Opponent = new(fb[p.i].Opponent); b.OpponentHero = fb[p.i].OpponentHero; b.OpponentAttrsAreBase = fb[p.i].OpponentAttrsAreBase;
                    vs[p.i] = b;
                }
                try
                {
                    var e = new Engine(b, cards, p.k + seedAdd);
                    var won = e.Run().Outcome == Outcome.PlayerWins ? 1 : 0;
                    double Left(Player pl) => Math.Max(0, pl.V[Attr.Health]) / (double)Math.Max(1, pl.V[Attr.HealthMax]);
                    return (won, Left(e.Player) - Left(e.Opponent));
                }
                catch { return (-1, double.NaN); }
            })];
        }
        var baseRes = Play(me);
        if (baseRes.Any(q => q.Win < 0)) { lock (rows) rows.Add(new { battle = bid, skip = "엔진 오류(원래 보드)" }); return; }
        // 뺄 카드 순서: 보드 아이템을 하나씩 뺐을 때 효과(다른 시드 1000+)가 작은 순. 재는 시드와 겹치지 않게 한다.
        var baseAlt = Play(me, 1000);
        var weak = me.Cards.Where(c => c.IsPlayer && c.Section == "Hand" && c.Type == "Item").Select(c =>
        {
            var b0 = Copy(me); b0.Cards.RemoveAll(x => x.Id == c.Id);
            var r0 = Play(b0, 1000);
            return (c.Id, loss: r0.Any(q => q.Win < 0) ? double.MaxValue : baseAlt.Zip(r0).Average(z => z.First.Margin - z.Second.Margin));
        }).OrderBy(x => x.loss).ThenBy(x => x.Id).Select(x => x.Id).ToList();
        var outs = new List<object>();
        foreach (var a in sp.GetProperty("actions").EnumerateArray())
        {
            var id = a.GetProperty("id").GetString()!; var kind = a.GetProperty("kind").GetString()!;
            var b = Copy(me); string? why = null; var removedCount = 0;
            if (kind == "remove")
            {
                var tplR = a.GetProperty("template").GetString()!;
                var x = b.Cards.FirstOrDefault(c => c.IsPlayer && c.Section == "Hand" && c.Type == "Item" && c.Template == tplR);
                if (x == null) why = "보드에 없음"; else b.Cards.Remove(x);
            }
            else if (kind == "health")
            {
                var add = a.GetProperty("amount").GetInt32();
                b.Player["HealthMax"] = b.Player.GetValueOrDefault("HealthMax") + add; b.Player["Health"] = b.Player.GetValueOrDefault("Health") + add;
            }
            else
            {
                var tpl = a.GetProperty("template").GetString()!;
                if (!cards.TryGetProperty(tpl, out var def)) why = "카드 정의 없음";
                else if (kind == "skillup")
                {
                    var x = b.Cards.FirstOrDefault(c => c.IsPlayer && c.Type == "Skill" && c.Template == tpl);
                    var ti = x == null ? -1 : Array.IndexOf(tiers, x.Tier);
                    if (x == null || ti < 0 || ti >= 4 || !def.GetProperty("Tiers").TryGetProperty(tiers[ti + 1], out _)) why = "올릴 스킬 없음";
                    else
                    {
                        var cur = TierAttrs(def, x.Tier); var up = TierAttrs(def, tiers[ti + 1]);
                        foreach (var k in up.Keys) x.Attrs[k] = x.Attrs.GetValueOrDefault(k, cur.GetValueOrDefault(k)) + up[k] - cur.GetValueOrDefault(k);
                        x.Tier = tiers[ti + 1];
                    }
                }
                else
                {
                    var tier = a.GetProperty("tier").GetString()!; var type = def.GetProperty("Type").GetString()!; var size = def.GetProperty("Size").GetString()!;
                    if (!def.GetProperty("Tiers").TryGetProperty(tier, out _)) why = $"GameData에 {tier} 없음";
                    else
                    {
                        var x = new CardData { Id = "ev_" + tpl[..8], Template = tpl, Name = def.GetProperty("InternalName").GetString()!, Type = type, IsPlayer = true, Section = "Hand", Size = size, Tier = tier,
                            Tags = [.. Compiler.Strings(def, "Tags")], HiddenTags = [.. Compiler.Strings(def, "HiddenTags")], Heroes = [.. Compiler.Strings(def, "Heroes")], Attrs = TierAttrs(def, tier), AttrsAreBase = true, Socket = -1 };
                        if (type == "Item")
                        {
                            // 빈 칸이 없으면 약한 카드부터 자리가 날 때까지 뺀다
                            int Fit() { var hand = b.Cards.Where(c => c.IsPlayer && c.Section == "Hand" && c.Type == "Item").ToList();
                                return Enumerable.Range(0, 11 - W(size)).Where(s0 => hand.All(c => c.Socket + W(c.Size) <= s0 || s0 + W(size) <= c.Socket)).DefaultIfEmpty(-1).First(); }
                            var st = Fit(); var gone = 0;
                            while (st < 0 && gone < weak.Count) { var wid = weak[gone++]; b.Cards.RemoveAll(c => c.Id == wid); st = Fit(); }
                            if (st < 0) why = "빈 칸 없음"; else { x.Socket = st; removedCount = gone; }
                        }
                        else if (type != "Skill") why = "아이템·스킬 아님";
                        if (why == null) b.Cards.Add(x);
                    }
                }
            }
            if (why != null) { outs.Add(new { id, skip = why }); continue; }
            var r = Play(b);
            if (r.Any(q => q.Win < 0)) { outs.Add(new { id, skip = "엔진 오류" }); continue; }
            var z = r.Zip(baseRes).ToList();
            outs.Add(new { id, removed = removedCount, margin = Paired.Of([.. z.Select(q => (q.First.Margin - q.Second.Margin) * 100)]), win = (r.Average(q => (double)q.Win) - baseRes.Average(q => (double)q.Win)) * 100 });
        }
        lock (rows) rows.Add(new { battle = bid, n = plan.Count, actions = outs });
        Console.WriteLine($"{rows.Count}/{spec.Count} {watch.Elapsed.TotalSeconds:0}초");
    });
    File.WriteAllText(outPath, JsonSerializer.Serialize(new { rows }, new JsonSerializerOptions { NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals, WriteIndented = true }));
    return 0;
}
