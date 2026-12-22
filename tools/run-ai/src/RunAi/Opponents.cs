using System.Text.Json;
using CombatSim.Core;
using Microsoft.Data.Sqlite;

namespace RunAi;

/// <summary>전투 상대 하나. 이름·계정 정보는 담지 않는다.</summary>
public sealed class Opponent
{
    public string Label { get; set; } = "";
    public string Hero { get; set; } = "";
    public int Day { get; set; }
    public string SourceRun { get; set; } = "";
    public string BattleId { get; set; } = "";
    public Dictionary<string, int> Attributes { get; set; } = [];

    /// <summary>Attributes(체력 등)가 오라가 더해지지 않은 기본값인지. PvP 상대는 레벨표, 몬스터는 정의 값이라 기본값이다.</summary>
    public bool AttrsAreBase { get; set; } = true;
    public List<CardData> Cards { get; set; } = [];

    /// <summary>몬스터 만남 카드 → monsters 표의 보드. 근거: TCardEncounterCombat.CombatantType.MonsterTemplateId.</summary>
    public static Opponent? FromMonster(GameData data, JsonElement encounter)
    {
        if (!encounter.TryGetProperty("CombatantType", out var ct) || !ct.TryGetProperty("MonsterTemplateId", out var mid))
            return null;
        if (!data.Monsters.TryGetValue(mid.GetString()!.ToLowerInvariant(), out var m))
            return null;
        var player = m.GetProperty("Player");
        var o = new Opponent { Label = GameData.Str(m, "InternalName"), Hero = "Monster" };
        if (player.TryGetProperty("Attributes", out var attrs))
            foreach (var a in attrs.EnumerateObject())
                if (a.Value.ValueKind == JsonValueKind.Number)
                    o.Attributes[a.Name] = (int)a.Value.GetDouble();
        if (o.Attributes.TryGetValue("HealthMax", out var hp))
            o.Attributes["Health"] = hp;
        var n = 0;
        foreach (var (section, type) in new[] { ("Hand", "Item"), ("Skills", "Skill") })
        {
            if (!player.TryGetProperty(section, out var sec))
                continue;
            // 손은 {"Items": [...]}, 스킬은 배열 그대로다(monsters 표). 예전에는 스킬도 객체로 읽어 몬스터 스킬이 모두 빠졌다(180마리 중 163마리가 스킬을 가짐).
            var list = sec.ValueKind == JsonValueKind.Array ? sec
                : sec.ValueKind == JsonValueKind.Object && sec.TryGetProperty(section == "Hand" ? "Items" : "Skills", out var inner) ? inner : default;
            if (list.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var it in list.EnumerateArray())
            {
                var template = GameData.Str(it, "TemplateId").ToLowerInvariant();
                if (!data.HasCard(template))
                    continue;
                var tier = Math.Max(0, Array.IndexOf(GameData.Tiers, GameData.Str(it, "Tier")));
                var socket = GameData.Str(it, "SocketId");
                o.Cards.Add(MakeCard(data, $"m{n++}", template, tier, false, type == "Item" ? "Hand" : "Skill",
                    socket.StartsWith("Socket_") ? int.Parse(socket[7..]) : -1));
            }
        }
        return o;
    }

    public static CardData MakeCard(GameData data, string id, string template, int tier, bool isPlayer, string section, int socket)
    {
        var def = data.Card(template);
        return new CardData
        {
            Id = id, Template = template, Name = GameData.Str(def, "InternalName"), Type = GameData.Str(def, "Type"),
            IsPlayer = isPlayer, Section = section == "Skill" ? "Skills" : section, Socket = section == "Skill" ? -1 : socket,
            Size = GameData.Str(def, "Size"), Tier = GameData.Tiers[tier], Tags = GameData.Strs(def, "Tags"),
            HiddenTags = GameData.Strs(def, "HiddenTags"), Heroes = GameData.Strs(def, "Heroes"),
            Attrs = data.TierAttributes(template, tier),
            // 등급 기본값이라 오라가 더해지지 않았다. 엔진이 거꾸로 구하지 않고 시작 때 오라를 더한다.
            AttrsAreBase = true,
        };
    }
}

/// <summary>저장된 PvP 전투의 상대 보드를 날짜별로 모은다. 끝난 판(runs.status가 active가 아님)만 읽는다.</summary>
public sealed class OpponentPool
{
    /// <summary>해독·규칙 대조에서 빼는 판. c678065a는 시험용으로 고정(AI 조정에 쓰지 않음), 81be19e1은 진행 중인 판이라 읽지 않는다.</summary>
    public static readonly HashSet<string> SealedRuns = ["c678065a", "81be19e1"];

    /// <summary>시험용 상대를 낸 판. 이 판의 상대·결정은 AI를 고치는 데 쓰지 않는다(split.json과 같은 값).
    /// 795557ca·8d016806은 1차 측정에서 한 번 쓴 상대다.</summary>
    public static readonly HashSet<string> TestRuns = ["795557ca", "8d016806", "c678065a"];

    /// <summary>연습용 판 중 AI가 앞보기에만 쓰는 상대를 낸 판. 나머지 연습용 판의 상대와는 실제로 싸운다(겹치지 않게).</summary>
    public static readonly HashSet<string> LookaheadRuns = ["b59051c3", "3f9b870a", "e26c46a0"];

    public List<Opponent> All { get; } = [];
    private readonly Dictionary<int, List<Opponent>> _byDay = [];

    public OpponentPool(IEnumerable<Opponent> opponents)
    {
        All.AddRange(opponents);
        foreach (var o in All)
            (_byDay.TryGetValue(o.Day, out var l) ? l : _byDay[o.Day] = []).Add(o);
    }

    public OpponentPool Where(Func<Opponent, bool> keep) => new(All.Where(keep));

    /// <summary>그날 상대가 없으면 가장 가까운 날의 상대를 쓴다.</summary>
    public Opponent ForDay(int day, Random rng)
    {
        var nearest = _byDay.Keys.OrderBy(d => Math.Abs(d - day)).ThenByDescending(d => d).First();
        var list = _byDay[nearest];
        return list[rng.Next(list.Count)];
    }

    /// <summary>상대 넓히기: 그날 ±spread일 상대(없으면 가장 가까운 날) 중 (시드, 날)로 정한 하나. 게임 난수는 쓰지 않는다.</summary>
    public Opponent Spread(int day, int spread, int seed)
    {
        var list = All.Where(o => Math.Abs(o.Day - day) <= spread).OrderBy(o => o.Day).ThenBy(o => o.Label, StringComparer.Ordinal).ToList();
        if (list.Count == 0)
            return ForDay(day, new Random(Mix(seed, day)));
        return list[(int)((uint)Mix(seed, day) % (uint)list.Count)];
    }

    /// <summary>(시드, 날)을 고르게 섞은 수. new Random(가까운 시드)의 첫 값은 시드에 따라 거의 같이 움직여 날마다 같은 상대가 몰린다.</summary>
    private static int Mix(int seed, int day)
    {
        var h = (uint)seed * 0x9E3779B1u ^ (uint)day * 0x85EBCA77u;
        h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
        return (int)(h & 0x7FFFFFFF);
    }

    public IReadOnlyList<Opponent> NearDay(int day, int count)
    {
        var result = new List<Opponent>();
        foreach (var d in _byDay.Keys.OrderBy(d => Math.Abs(d - day)).ThenByDescending(d => d))
        {
            result.AddRange(_byDay[d]);
            if (result.Count >= count)
                break;
        }
        return result.Take(count).ToList();
    }

    /// <summary>
    /// 끝난 판의 PvP 상대 보드. RUNAI_SELF_BOARDS=1이면 사용자 자신의 같은 전투 보드(player_hand_json·player_skills_json,
    /// 체력은 player_level)도 상대로 더한다. 어느 갈래(연습·앞보기·시험)에 드는지는 상대와 같이 그 판(SourceRun)으로 정한다.
    /// </summary>
    public static OpponentPool Load(GameData data, string historyDb)
    {
        var list = Load(data, historyDb, "opponent");
        if (Environment.GetEnvironmentVariable("RUNAI_SELF_BOARDS") == "1")
            list.AddRange(Load(data, historyDb, "player"));
        return new OpponentPool(list);
    }

    /// <summary>모드 기록의 영웅 이름을 카드 자료의 이름으로 바꾼다. 시즌 21 새 영웅은 기록에 TheDragons, 카드 자료(Heroes)에 Hero8로 적힌다.
    /// 엔진은 「같은 영웅의 카드」 조건에서 이 이름을 카드의 Heroes와 비교한다.</summary>
    public static string GameHero(string hero) => hero == "TheDragons" ? "Hero8" : hero;

    /// <summary>한쪽(player·opponent) 보드만 읽는다(보드 비교용).</summary>
    public static List<Opponent> LoadSide(GameData data, string historyDb, string side) => Load(data, historyDb, side);

    private static List<Opponent> Load(GameData data, string historyDb, string side)
    {
        using var db = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = historyDb, Mode = SqliteOpenMode.ReadOnly }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = $"""
            select b.battle_id, coalesce(b.run_id,''), coalesce(b.day,0), coalesce(b.{side}_hero,''), coalesce(b.{side}_level,1),
                   s.{side}_hand_json, s.{side}_skills_json
            from battles b join battle_snapshots s on s.battle_id = b.battle_id
            join runs r on r.run_id = b.run_id
            where b.combat_kind = 'PVPCombat' and r.status in ('completed', 'abandoned')
            order by b.recorded_at_ms
            """;
        using var reader = command.ExecuteReader();
        var list = new List<Opponent>();
        while (reader.Read())
        {
            var id = reader.GetString(0);
            var run = reader.GetString(1);
            var level = reader.GetInt32(4);
            var o = new Opponent
            {
                Label = (side == "player" ? "자기" : "") + id[..6], Hero = GameHero(reader.GetString(3)), Day = reader.GetInt32(2), SourceRun = run.Length >= 8 ? run[..8] : run,
                BattleId = id,
            };
            var hp = Rules.HealthByLevel[Math.Clamp(level, 1, Rules.HealthByLevel.Length - 1)];
            o.Attributes = new() { ["Health"] = hp, ["HealthMax"] = hp, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 };
            var n = 0;
            for (var col = 5; col <= 6; col++)
            {
                using var doc = JsonDocument.Parse(reader.GetString(col));
                if (!doc.RootElement.TryGetProperty("items", out var items))
                    continue;
                foreach (var it in items.EnumerateArray())
                {
                    var template = GameData.Str(it, "template_id").ToLowerInvariant();
                    if (!data.HasCard(template))
                        continue;
                    var tier = Math.Max(0, Array.IndexOf(GameData.Tiers, GameData.Str(it, "tier")));
                    var type = GameData.Str(it, "type");
                    var socket = GameData.Str(it, "socket");
                    var card = Opponent.MakeCard(data, $"o{n++}", template, tier, false, type == "Skill" ? "Skill" : GameData.Str(it, "section") is "" ? "Hand" : GameData.Str(it, "section"),
                        socket.StartsWith("Socket_") ? int.Parse(socket[7..]) : -1);
                    // 저장된 실제 속성값(인챈트·버프 반영)이 있으면 그것을 쓴다.
                    if (it.TryGetProperty("attributes", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
                        foreach (var a in attrs.EnumerateObject())
                            if (a.Value.ValueKind == JsonValueKind.Number)
                            {
                                card.Attrs[a.Name] = a.Value.GetInt32();
                                // 기록 값(오라 포함)이 들어갔으면 엔진이 기본값을 거꾸로 구한다.
                                card.AttrsAreBase = false;
                            }
                    card.Enchant = GameData.Str(it, "enchant") is { Length: > 0 } e ? e : null;
                    if (card.Section is "Hand" or "Skills")
                        o.Cards.Add(card);
                }
            }
            list.Add(o);
        }
        return list;
    }
}
