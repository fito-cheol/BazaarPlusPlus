using System.Diagnostics;
using System.Text.Json;
using RunAi;

var root = FindRoot();
var local = Path.Combine(root, "local");
// 사용자가 이 PC를 같이 쓴다: 우선순위를 낮추고, 동시에 도는 판 수를 줄인다.
// RUNAI_CORES가 없으면 낮 8, 23시~07시 12. 판 하나를 시작할 때마다 게임이 켜져 있는지 보고, 켜져 있으면 새로 시작하는 판을 4개까지로 묶는다.
try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
static bool GameOn() => Process.GetProcesses().Any(p => { try { return p.ProcessName.Contains("Bazaar", StringComparison.OrdinalIgnoreCase); } catch { return false; } });
static int Cores()
{
    var hour = DateTime.Now.Hour;
    var asked = int.TryParse(Environment.GetEnvironmentVariable("RUNAI_CORES"), out var n) && n > 0 ? n : (hour >= 23 || hour < 7 ? 12 : 8);
    return Math.Max(1, GameOn() ? Math.Min(asked, 4) : asked);
}
var gameDir = Environment.GetEnvironmentVariable("BAZAAR_GAME_PATH")
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tempo Launcher - Beta", "game");
var historyDb = Path.Combine(gameDir, "BazaarPlusPlusV6", "bazaarplusplus.db");
var buildsJson = Path.Combine(gameDir, "BazaarPlusPlusV6", "builds.json");
var json = new JsonSerializerOptions { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

switch (args.FirstOrDefault())
{
    case "prepare":
        Directory.CreateDirectory(local);
        // 게임이 내려받은 최신 카드 자료 캐시를 복사해 쓴다(원본은 그대로).
        File.Copy(Environment.GetEnvironmentVariable("BAZAAR_GAMEDATA_DB")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "Tempo Storm", "The Bazaar", "prod", "cache", "GameData.db"),
            Path.Combine(local, "GameData.db"), overwrite: true);
        Decode.Run(historyDb, local);
        return 0;
    case "smoke":
    {
        var (rules, fighter, _) = Load(test: false);
        var agent = MakeAgent(args.ElementAtOrDefault(1) ?? "random", rules, fighter);
        var sw = Stopwatch.StartNew();
        // smoke는 결정마다 보드 승률 전→후를 함께 적는다(RUNAI_RATE=0이면 끔).
        if (Environment.GetEnvironmentVariable("RUNAI_RATE") != "0")
            Runner.RateWith = fighter;
        var r = Runner.Play(rules, agent, fighter, int.Parse(args.ElementAtOrDefault(2) ?? "1"), args.ElementAtOrDefault(3) ?? "Jules", keepLog: true);
        foreach (var line in r.Log)
            Console.WriteLine(line);
        Console.WriteLine($"{r.Victories}승 {r.Defeats}패 {r.Day}일 {r.Steps}걸음 끝남={r.Finished} 불법={r.Illegal} 전투 {r.Fights}(계산 불가 {r.Uncomputed}) {sw.Elapsed.TotalSeconds:F1}초");
        PrintUnknown();
        return 0;
    }
    case "play":
    {
        // play <agent> <split dev|test> <from> <to>
        var agentName = args[1];
        var test = args[2] == "test";
        var (from, to) = (int.Parse(args[3]), int.Parse(args[4]));
        // 시험용 측정은 코드에 적힌 기본값으로만 한다. 개발용 조정 손잡이(RUNAI_*)가 켜져 있으면 멈춘다.
        if (test && Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(k => k.StartsWith("RUNAI_", StringComparison.Ordinal)))
        {
            Console.Error.WriteLine("시험용 측정에는 RUNAI_* 환경 변수를 쓸 수 없습니다.");
            return 2;
        }
        var (rules, fighter, _) = Load(test);
        var dir = Path.Combine(local, "play");
        Directory.CreateDirectory(dir);
        var fileName = MakeAgent(agentName, rules, fighter).Name;
        var path = Path.Combine(dir, $"{fileName}-{args[2]}-{from}-{to}.jsonl");
        // 지난 결과를 지우지 않는다: 같은 이름이 있으면 멈추고 RUNAI_TAG로 새 이름을 쓰게 한다.
        if (File.Exists(path))
        {
            Console.Error.WriteLine($"이미 있는 결과입니다: {path}. RUNAI_TAG로 다른 이름을 주세요(예: RUNAI_TAG=-v2).");
            return 3;
        }
        using var w = new StreamWriter(path);
        var sw = Stopwatch.StartNew();
        var gate = new object();
        var gameGate = new SemaphoreSlim(4);
        // 판마다 에이전트를 새로 만들고(캐시 분리) 여러 판을 동시에 돌린다. 시드가 같으면 결과도 같다.
        Parallel.For(from, to + 1, new ParallelOptions { MaxDegreeOfParallelism = Cores() }, seed =>
        {
            // 개발용: RUNAI_HERO로 영웅 하나만 돌린다(예: 피그 시작 비교). 시험용은 위에서 RUNAI_*를 막는다.
            var heroes = Environment.GetEnvironmentVariable("RUNAI_HERO") is { Length: > 0 } h ? [h] : Heroes;
            var hero = heroes[seed % heroes.Length];
            var gated = GameOn();
            if (gated)
                gameGate.Wait();
            RunResult r;
            try
            {
                r = Runner.Play(rules, MakeAgent(agentName, rules, fighter), fighter, seed, hero, keepLog: true);
            }
            finally
            {
                if (gated)
                    gameGate.Release();
            }
            lock (gate)
            {
                w.WriteLine(JsonSerializer.Serialize(r, json));
                w.Flush();
                Console.WriteLine($"{agentName} {args[2]} 시드 {seed} {hero}: {r.Victories}승 {r.Defeats}패 {r.Day}일 걸음 {r.Steps} 끝남={r.Finished} 불법={r.Illegal} {(r.Undecided == null ? "판정됨" : "판단 불가: " + r.Undecided)} ({sw.Elapsed.TotalSeconds:F0}초)");
            }
        });
        if (Environment.GetEnvironmentVariable("RUNAI_SHOPLOG") == "1")
        {
            var logDir = Path.Combine(local, "shoplog");
            Directory.CreateDirectory(logDir);
            File.WriteAllLines(Path.Combine(logDir, Path.GetFileName(path)), LookaheadAgent.ShopRecords);
        }
        if (Environment.GetEnvironmentVariable("RUNAI_DIAG") == "1")
        {
            var diagDir = Path.Combine(local, "diag");
            Directory.CreateDirectory(diagDir);
            File.WriteAllLines(Path.Combine(diagDir, Path.GetFileName(path)), LookaheadAgent.DiagRecords);
        }
        if (Environment.GetEnvironmentVariable("RUNAI_FLIPLOG") == "1")
        {
            var flipDir = Path.Combine(local, "fliplog");
            Directory.CreateDirectory(flipDir);
            File.WriteAllLines(Path.Combine(flipDir, Path.GetFileName(path)), LookaheadAgent.FlipRecords);
            Console.WriteLine($"스킬·인챈트를 얻을 수 있던 화면 {LookaheadAgent.FlipScreens}, 얻는 쪽을 고름 {LookaheadAgent.FlipTaken}");
        }
        // 앞보기 평가 전투와 실제 전투를 합친 계산 불가 이유.
        PrintUnknown();
        return 0;
    }
    case "bench":
    {
        var sw = Stopwatch.StartNew();
        var (rules, fighter, _) = Load(test: false);
        Console.WriteLine($"불러오기 {sw.Elapsed.TotalSeconds:F1}초");
        foreach (var seed in Enumerable.Range(1, 5))
        {
            sw.Restart();
            var r = Runner.Play(rules, new RandomAgent(), new CoinFighter(), seed, "Jules");
            Console.WriteLine($"무작위·동전 시드 {seed}: {r.Steps}걸음 {sw.Elapsed.TotalSeconds:F2}초");
        }
        return 0;
    }
    case "score":
        // score <dev|test> ai random tenwin
        return Scoring.Run(Path.Combine(local, "play"), args[1], args.Skip(2).ToArray());
    case "review":
    {
        // 끝난 판 검토: 사용자 선택과 AI 선택. 상대는 앞보기용 연습 상대만 쓴다.
        var (rules, fighter, _) = Load(test: false);
        var agent = (LookaheadAgent)MakeAgent("ai", rules, fighter);
        var dummy = Path.GetFullPath(Path.Combine(local, "..", "..", "combat-sim", "dummy-targets.json"));
        return Review.Run(rules, fighter, agent, Path.Combine(local, Environment.GetEnvironmentVariable("RUNAI_DECISIONS") ?? "decisions"), Path.Combine(local, "review", DateTime.Now.ToString("yyyyMMdd-HHmm")), dummy);
    }
    case "pools":
    {
        // 연습용 실제 전투 상대와 앞보기 상대가 날마다 몇 명인지(어느 판의 몇 일 보드인지).
        var (_, _, all) = Load(test: false);
        foreach (var (name, pool) in new[]
                 {
                     ("연습 전투", all.Where(o => !OpponentPool.TestRuns.Contains(o.SourceRun) && !OpponentPool.LookaheadRuns.Contains(o.SourceRun))),
                     ("앞보기", all.Where(o => OpponentPool.LookaheadRuns.Contains(o.SourceRun))),
                 })
        {
            Console.WriteLine($"## {name} 상대 {pool.All.Count}명");
            Console.WriteLine("| 날짜 | 상대 수 | 출처(판 앞 8자리·영웅) |");
            Console.WriteLine("|---|---|---|");
            foreach (var g in pool.All.GroupBy(o => o.Day).OrderBy(g => g.Key))
                Console.WriteLine($"| {g.Key} | {g.Count()} | {string.Join(", ", g.Select(o => $"{o.SourceRun[..Math.Min(8, o.SourceRun.Length)]} {o.Hero}"))} |");
            Console.WriteLine();
        }
        return 0;
    }
    case "boards":
    {
        // boards <AI play 파일(local 기준)> : 3·5·7일 보드 비교
        var (rules, _, all) = Load(test: false);
        var pool = all.Where(o => !OpponentPool.TestRuns.Contains(o.SourceRun) && !OpponentPool.LookaheadRuns.Contains(o.SourceRun));
        return BoardCompare.Run(rules.Data, pool, new TenWinStats(buildsJson), historyDb, Path.Combine(local, args[1]),
            args.Length > 2 ? args[2].Split(',').Select(int.Parse).ToArray() : [3, 5, 7]);
    }
    case "fitcheck":
    {
        // fitcheck [영웅마다 시험 수] : BuildFit 고치기 전·고친 식 비교(판을 돌리지 않음)
        var (rules, _, _) = Load(test: false);
        var stats = new TenWinStats(buildsJson);
        return FitCheck.Run(rules.Data, stats, ["TheDragons", "Karnok", "Jules", "Vanessa", "Pygmalien", "Dooley", "Mak", "Stelle"], args.Length > 1 ? int.Parse(args[1]) : 100);
    }
    case "encdist":
    {
        var (rules, _, _) = Load(test: false);
        return EncDist.Run(rules, rules.Data, Path.Combine(local, Environment.GetEnvironmentVariable("RUNAI_DECISIONS") ?? "decisions"));
    }
    case "shopdist":
    {
        var (rules, _, _) = Load(test: false);
        return ShopDist.Run(rules, Path.Combine(local, Environment.GetEnvironmentVariable("RUNAI_DECISIONS") ?? "decisions"));
    }
    case "statecheck":
    {
        // 상태 대조: 개발용 6판의 기록 명령을 가상 규칙에 넣고 칸별 어긋남을 원인 열쇠별로 센다.
        var (rules, _, _) = Load(test: false);
        var dir = Path.Combine(local, Environment.GetEnvironmentVariable("RUNAI_DECISIONS") ?? "decisions-v2");
        return StateCheck.Run(rules, new GameData(Path.Combine(local, "GameData.db")), dir, Path.Combine(local, "statecheck-" + DateTime.Now.ToString("HHmm") + ".md"));
    }
    case "replay":
        return ReplayCheck.Run(new GameData(Path.Combine(local, "GameData.db")), Path.Combine(local, Environment.GetEnvironmentVariable("RUNAI_DECISIONS") ?? "decisions"));
    default:
        Console.Error.WriteLine("사용법: prepare | smoke [agent] [seed] [hero] | play <agent> <dev|test> <from> <to> | replay | review | shopdist | score <dev|test> <agents...>");
        return 2;
}

(Rules, EngineFighter, OpponentPool) Load(bool test)
{
    var data = new GameData(Path.Combine(local, "GameData.db"));
    var all = OpponentPool.Load(data, historyDb);
    // 실제 전투 상대: 연습용은 앞보기에 쓰지 않는 연습용 상대, 시험용은 시험용 상대.
    var fightPool = test
        ? all.Where(o => OpponentPool.TestRuns.Contains(o.SourceRun))
        : all.Where(o => !OpponentPool.TestRuns.Contains(o.SourceRun) && !OpponentPool.LookaheadRuns.Contains(o.SourceRun));
    var fighter = new EngineFighter(data);
    // AI가 앞보기에 쓰는 상대는 언제나 앞보기용 연습 상대뿐이다(실제 상대와 겹치지 않음).
    LookaheadAgent.Pool = all.Where(o => OpponentPool.LookaheadRuns.Contains(o.SourceRun));
    return (new Rules(data, fightPool), fighter, all);
}

IAgent MakeAgent(string name, Rules rules, EngineFighter fighter) => name switch
{
    "random" => new RandomAgent(),
    "tenwin" => new TenWinAgent(new TenWinStats(buildsJson)),
    "ai" => new LookaheadAgent(rules, fighter, new TenWinStats(buildsJson)),
    _ => throw new ArgumentException("agent: random | tenwin | ai"),
};

void PrintUnknown()
{
    foreach (var (k, v) in LookaheadAgent.TieKinds.OrderBy(x => x.Key))
        Console.WriteLine($"  값 같은 화면 {k} {v}");
    foreach (var (k, v) in LookaheadAgent.TieCandKinds.OrderByDescending(x => x.Value))
        Console.WriteLine($"  보드 같은 동률 후보 종류 {k} {v}");
    foreach (var (k, v) in LookaheadAgent.TieScreenKinds.OrderByDescending(x => x.Value))
        Console.WriteLine($"  보드 같은 동률 화면 모양 {k} {v}");
    foreach (var (k, v) in LookaheadAgent.TieRules.OrderByDescending(x => x.Value))
        Console.WriteLine($"  보드 같은 동률 고르는 법 {k} {v}");
    foreach (var (k, v) in LookaheadAgent.TieCandNames.OrderByDescending(x => x.Value).Take(30))
        Console.WriteLine($"  보드 같은 동률 후보 {k} {v}");
    Console.WriteLine($"  동률 가르기: 가름 {LookaheadAgent.TieBroken}, 가를 수 없음 {LookaheadAgent.TieUnbroken}");
    Console.WriteLine($"  「N초 동안」 효과 카드가 든 실제 전투 {EngineFighter.TimedFights}");
    Console.WriteLine($"  단계·만남 후보 화면 {LookaheadAgent.StepScreens}, 뒤 화면을 잰 화면 {LookaheadAgent.StepScreensNested}, 1등 값 같음: 고른 직후 {LookaheadAgent.StepTiesFlat} / 뒤 화면까지 {LookaheadAgent.StepTiesDeep}");
    foreach (var (k, v) in Spawner.Unknown.OrderByDescending(x => x.Value).Take(40))
        Console.WriteLine($"  해석 못 함 {v,5} {k}");
    foreach (var (k, v) in EngineFighter.FightReasons.OrderByDescending(x => x.Value).Take(20))
        Console.WriteLine($"  실제 전투 계산 불가 {v,5} {k}");
    foreach (var (k, v) in EngineFighter.Reasons.OrderByDescending(x => x.Value).Take(20))
        Console.WriteLine($"  계산 불가(앞보기 포함) {v,5} {k}");
    foreach (var (k, v) in EngineFighter.BlockingCards.OrderByDescending(x => x.Value).Take(20))
        Console.WriteLine($"  실제 전투를 막은 카드 {v,5} {k}");
    if (LookaheadAgent.AdvisorShopDecisions + LookaheadAgent.AiShopDecisions > 0)
    {
        Console.WriteLine($"  상점 결정: 추천이 정함 {LookaheadAgent.AdvisorShopDecisions}, 지금 AI가 정함 {LookaheadAgent.AiShopDecisions}");
        foreach (var (k, v) in LookaheadAgent.AdvisorRules.OrderByDescending(x => x.Value))
            Console.WriteLine($"  추천 규칙 {v,5} {k}");
    }
    foreach (var (k, v) in EngineFighter.SingleTierFights)
        Console.WriteLine($"  변신 {k}로 판정한 계산(앞보기 포함) {v,5}");
}

static string FindRoot()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, "split.json")) && Directory.Exists(Path.Combine(dir.FullName, "decode")))
            return dir.FullName;
    throw new DirectoryNotFoundException("tools/run-ai 폴더를 찾지 못했습니다.");
}

sealed class CoinFighter : IFighter
{
    public FightOutcome Fight(RunState run, Opponent opponent, Random rng) => new(rng.NextDouble() < 0.5);
}

partial class Program
{
    /// <summary>가상 판 영웅. 기록과 10승 통계가 모두 있는 영웅만 쓴다.</summary>
    public static readonly string[] Heroes = ["Jules", "Karnok"];
}
