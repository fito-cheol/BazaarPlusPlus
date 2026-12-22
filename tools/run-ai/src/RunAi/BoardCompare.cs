using System.Text.RegularExpressions;
using CombatSim.Core;
using Microsoft.Data.Sqlite;

namespace RunAi;

/// <summary>
/// 보드 비교(boards): 사용자 PvP 보드(연습 갈래 기록, 시험 갈래 제외)와 AI PvP 보드(RUNAI_BOARDLOG=1로 남긴 「PvP 보드」 줄)를
/// 같은 날(3·5·7일) 같은 연습 상대와 가상 전투해 나란히 적는다. 판은 돌리지 않고 전투만 계산한다.
/// 전투: 그날에 가까운 연습 상대 8명 × 시드 3개, 엔진 한 번(변신 가정 처리 없음), 계산 불가는 빼고 센다.
/// </summary>
public static class BoardCompare
{
    private sealed record Board(string Source, string Hero, int Day, int Level, int HealthMax, List<CardData> Hand, List<CardData> Skills, string? Result);

    public static int Run(GameData data, OpponentPool fightPool, TenWinStats stats, string historyDb, string aiPlayFile, int[] days)
    {
        var boards = new List<Board>();
        var result = new Dictionary<string, string>();
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = historyDb, Mode = SqliteOpenMode.ReadOnly }.ToString()))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "select battle_id, coalesce(result,''), coalesce(player_level,1) from battles";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                result[r.GetString(0)] = r.GetString(1);
        }
        foreach (var o in OpponentPool.LoadSide(data, historyDb, "player"))
        {
            if (OpponentPool.TestRuns.Contains(o.SourceRun) || OpponentPool.SealedRuns.Contains(o.SourceRun) || !days.Contains(o.Day))
                continue;
            var hand = o.Cards.Where(c => c.Section == "Hand").Select(c => Player(c)).ToList();
            var skills = o.Cards.Where(c => c.Section != "Hand").Select(c => Player(c)).ToList();
            var level = Array.IndexOf(Rules.HealthByLevel, o.Attributes["HealthMax"]);
            boards.Add(new("사용자", o.Hero, o.Day, level, o.Attributes["HealthMax"], hand, skills, result.GetValueOrDefault(o.BattleId)));
        }
        var line = new Regex(@"^D(\d+) PvP 보드 Lv(\d+) 체력(\d+): (.*) \| (.*)$");
        var outcome = new Regex(@"^D(\d+) PvP vs .*: (승|패)");
        foreach (var json in File.ReadLines(aiPlayFile))
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var hero = OpponentPool.GameHero(doc.RootElement.GetProperty("Hero").GetString()!);
            var log = doc.RootElement.GetProperty("Log").EnumerateArray().Select(x => x.GetString()!).ToList();
            for (var i = 0; i < log.Count; i++)
            {
                var m = line.Match(log[i]);
                if (!m.Success || !days.Contains(int.Parse(m.Groups[1].Value)))
                    continue;
                var n = 0;
                List<CardData> Parse(string text, string section) => text.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split(':'))
                    .Select(p => Opponent.MakeCard(data, $"p{n++}", p[0], int.Parse(p[1]), true, section, p.Length > 2 ? int.Parse(p[2]) : -1)).ToList();
                var res = log.Skip(i + 1).Select(x => outcome.Match(x)).FirstOrDefault(x => x.Success);
                boards.Add(new("AI", hero, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value),
                    Parse(m.Groups[4].Value, "Hand"), Parse(m.Groups[5].Value, "Skill"), res == null ? null : res.Groups[2].Value == "승" ? "win" : "loss"));
            }
        }
        Console.WriteLine("| 날 | 보드 | 수 | 실제 승 | 가상 전투 승률 | 준 피해(상대 체력 비율) | 받은 피해(내 체력 비율) | 끝난 시간(초) | 찬 칸 | 손 카드 | 평균 등급 | 산 값 합 | 스킬 | 인챈트 | 최대 체력 | 10승 쌍 비율 |");
        Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var day in days)
            foreach (var src in new[] { "사용자", "AI" })
            {
                var bs = boards.Where(b => b.Day == day && b.Source == src).ToList();
                // 칸 효과(SocketEffect)는 전투에는 넣고 보드 수치에서는 뺀다.
                var items = bs.Select(b => b.Hand.Where(c => c.Type == "Item").ToList()).ToList();
                if (bs.Count == 0)
                {
                    Console.WriteLine($"| {day} | {src} | 0 |");
                    continue;
                }
                var fights = bs.SelectMany(b => Fight(data, b, fightPool)).ToList();
                var ok = fights.Where(f => f.Win != null).ToList();
                double Avg(IEnumerable<double> x) => x.Any() ? x.Average() : double.NaN;
                Console.WriteLine($"| {day} | {src} | {bs.Count} | {bs.Count(b => b.Result == "win")}/{bs.Count(b => b.Result != null)} | "
                    + $"{(ok.Count > 0 ? ok.Count(f => f.Win == true) / (double)ok.Count : double.NaN):P0} ({ok.Count}전, 계산 불가 {fights.Count - ok.Count}) | "
                    + $"{Avg(ok.Select(f => f.Dealt)):F2} | {Avg(ok.Select(f => f.Taken)):F2} | {Avg(ok.Select(f => f.Seconds)):F1} | "
                    + $"{Avg(items.Select(h => (double)h.Sum(c => Sz(c.Size)))):F1} | {Avg(items.Select(h => (double)h.Count)):F1} | "
                    + $"{Avg(items.SelectMany(h => h).Select(c => (double)Tr(c.Tier))):F2} | "
                    + $"{Avg(items.Select(h => (double)h.Sum(c => data.CardPrice(c.Template, "Item", Sz(c.Size), Tr(c.Tier), buy: true)))):F0} | "
                    + $"{Avg(bs.Select(b => (double)b.Skills.Count)):F1} | {Avg(items.Select(h => (double)h.Count(c => c.Enchant != null))):F1} | "
                    + $"{Avg(bs.Select(b => (double)b.HealthMax)):F0} | {Avg(bs.Select(b => Pairs(stats, b))):P0} |");
            }
        Console.WriteLine("가상 전투 승률: 그날에 가까운 연습 상대 8명 × 시드 3, 엔진 한 번. 산 값: 카드 정의의 등급별 구매가(표준표 포함). 등급 0=Bronze.");
        Console.WriteLine("10승 쌍 비율: 손 카드 두 장의 쌍 중 그 영웅 10승 빌드 하나에 함께 들어 있는 쌍의 비율. AI 보드에는 인챈트·버프 속성이 없다(가상 판이 모델링하지 않음).");
        return 0;
    }

    private static int Sz(string size) => size switch { "Medium" => 2, "Large" => 3, _ => 1 };
    private static int Tr(string tier) => Math.Max(0, Array.IndexOf(GameData.Tiers, tier));

    private static CardData Player(CardData c) => new()
    {
        Id = "p" + c.Id, Template = c.Template, Name = c.Name, Type = c.Type, IsPlayer = true, Section = c.Section, Socket = c.Socket,
        Size = c.Size, Tier = c.Tier, Enchant = c.Enchant, Tags = c.Tags, HiddenTags = c.HiddenTags, Heroes = c.Heroes, Attrs = new(c.Attrs),
    };

    private static double Pairs(TenWinStats stats, Board b)
    {
        var builds = stats.HeroBuilds(b.Hero);
        var ids = b.Hand.Where(c => c.Type == "Item").Select(c => Guid.TryParse(c.Template, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();
        int pairs = 0, hit = 0;
        for (var i = 0; i < ids.Count; i++)
            for (var j = i + 1; j < ids.Count; j++)
            {
                pairs++;
                if (builds.Any(x => x.Contains(ids[i]) && x.Contains(ids[j])))
                    hit++;
            }
        return pairs == 0 ? double.NaN : hit / (double)pairs;
    }

    private static IEnumerable<(bool? Win, double Dealt, double Taken, double Seconds)> Fight(GameData data, Board b, OpponentPool pool)
    {
        foreach (var o in pool.NearDay(b.Day, 8))
            for (var seed = 0; seed < 3; seed++)
            {
                var battle = new BattleData
                {
                    Id = "board", Day = b.Day, PlayerHero = b.Hero, OpponentHero = o.Hero,
                    Player = new() { ["Health"] = b.HealthMax, ["HealthMax"] = b.HealthMax, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 },
                    Opponent = new(o.Attributes),
                };
                battle.Cards.AddRange(b.Hand.Concat(b.Skills).Select(Player));
                foreach (var c in o.Cards)
                    battle.Cards.Add(new CardData
                    {
                        Id = c.Id, Template = c.Template, Name = c.Name, Type = c.Type, IsPlayer = false, Section = c.Section, Socket = c.Socket,
                        Size = c.Size, Tier = c.Tier, Enchant = c.Enchant, Tags = c.Tags, HiddenTags = c.HiddenTags, Heroes = c.Heroes, Attrs = new(c.Attrs),
                    });
                (bool? Win, double, double, double) r;
                try
                {
                    var e = new Engine(battle, data.Cards, seed + 1);
                    var res = e.Run();
                    double Frac(Player p) => Math.Clamp(1 - p.V[Attr.Health] / Math.Max(1.0, p.V[Attr.HealthMax]), 0, 1);
                    bool? win = res.Outcome switch { Outcome.PlayerWins => true, Outcome.OpponentWins => false, _ => null };
                    r = (win, Frac(e.Opponent), Frac(e.Player), res.Frames * Engine.FrameMs / 1000.0);
                }
                catch (UnsupportedEffectException)
                {
                    r = (null, 0, 0, 0);
                }
                yield return r;
            }
    }
}
