using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace RunAi;

/// <summary>게임이 내려받은 GameData.db에서 가상 판에 필요한 규칙 자료를 읽는다. 원본은 읽기 전용으로 연다.</summary>
public sealed class GameData
{
    public const string MainDaySet = "1a3f35aa-3d02-4059-a8c0-6175eed8c460";
    public static readonly string[] Tiers = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"];

    /// <summary>엔진에 그대로 넘기는 카드 자료(소문자 id → 카드 정의).</summary>
    public JsonElement Cards { get; }
    public JsonElement Mode { get; }
    public Dictionary<string, JsonElement> Monsters { get; } = [];
    public Dictionary<int, JsonElement> LevelUps { get; } = [];

    /// <summary>날짜 → 그날의 만남 묶음(전투 묶음 1개 + 일반 묶음 여러 개).</summary>
    public Dictionary<int, List<List<string>>> DayRows { get; } = [];
    public List<string> ItemIds { get; } = [];
    public List<string> SkillIds { get; } = [];

    /// <summary>읽은 GameData.db 경로(모드 상점 추천의 다음 상점 확률이 같은 파일을 다시 읽는다).</summary>
    public string DbPath { get; }

    public GameData(string gameDataDb)
    {
        DbPath = gameDataDb;
        using var db = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = gameDataDb, Mode = SqliteOpenMode.ReadOnly }.ToString());
        db.Open();
        var builder = new StringBuilder("{");
        foreach (var (id, data) in Rows(db, "select Id, Data from cards order by Id"))
        {
            if (builder.Length > 1)
                builder.Append(',');
            builder.Append(JsonSerializer.Serialize(id.ToLowerInvariant())).Append(':').Append(data);
        }
        builder.Append('}');
        Cards = JsonDocument.Parse(builder.ToString()).RootElement;
        Mode = JsonDocument.Parse(Rows(db, "select Id, Data from game_modes").First().Data).RootElement;
        foreach (var (id, data) in Rows(db, "select Id, Data from monsters"))
            Monsters[id.ToLowerInvariant()] = JsonDocument.Parse(data).RootElement;
        foreach (var (id, data) in Rows(db, "select Id, Data from level_ups"))
            LevelUps[int.Parse(id)] = JsonDocument.Parse(data).RootElement;
        using (var command = db.CreateCommand())
        {
            command.CommandText = "select Day, CardIds from day_hours where SetId=$s order by Id";
            command.Parameters.AddWithValue("$s", MainDaySet);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var ids = JsonSerializer.Deserialize<List<string>>(reader.GetString(1))!.Select(x => x.ToLowerInvariant()).ToList();
                (DayRows.TryGetValue(reader.GetInt32(0), out var list) ? list : DayRows[reader.GetInt32(0)] = []).Add(ids);
            }
        }
        foreach (var card in Cards.EnumerateObject())
            _index[card.Name] = card.Value;
        foreach (var card in Cards.EnumerateObject())
        {
            var type = Str(card.Value, "Type");
            if (type == "Item")
                ItemIds.Add(card.Name);
            else if (type == "Skill")
                SkillIds.Add(card.Name);
        }
    }

    private static IEnumerable<(string Id, string Data)> Rows(SqliteConnection db, string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<(string, string)>();
        while (reader.Read())
            rows.Add((reader.GetValue(0).ToString()!,
                reader.GetValue(1) is byte[] b ? Encoding.UTF8.GetString(b) : reader.GetString(1)));
        return rows;
    }

    // JsonElement.GetProperty는 속성을 차례로 훑으므로(카드 3,209장) 사전으로 색인한다.
    private readonly Dictionary<string, JsonElement> _index = new(StringComparer.OrdinalIgnoreCase);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (int, int)> _tierRange = new();

    public JsonElement Card(string id) => _index[id];
    public bool HasCard(string id) => _index.ContainsKey(id);

    public static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    public static List<string> Strs(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
            : [];

    public static int SizeOf(string size) => size switch { "Small" => 1, "Medium" => 2, "Large" => 3, _ => 2 };

    /// <summary>카드가 가진 가장 낮은·높은 등급.</summary>
    public (int Low, int High) TierRange(string id) => _tierRange.GetOrAdd(id, ComputeTierRange);

    private (int Low, int High) ComputeTierRange(string id)
    {
        var card = Card(id);
        var low = Array.IndexOf(Tiers, Str(card, "StartingTier"));
        var high = low;
        if (card.TryGetProperty("Tiers", out var tiers) && tiers.ValueKind == JsonValueKind.Object)
            foreach (var t in tiers.EnumerateObject())
                high = Math.Max(high, Array.IndexOf(Tiers, t.Name));
        return (Math.Max(low, 0), Math.Max(high, Math.Max(low, 0)));
    }

    /// <summary>표준 가격표(game_modes.StandardPrices). 근거: 기록의 BuyPrice 257/266건이 이 값과 같음(RESULTS.md).</summary>
    public int Price(string type, int size, int tier, bool buy)
    {
        var prices = Mode.GetProperty("StandardPrices");
        var table = type == "Skill"
            ? prices.GetProperty(buy ? "SkillBuyPrices" : "SkillSellPrices").GetProperty("Medium")
            : prices.GetProperty(buy ? "ItemBuyPrices" : "ItemSellPrices").GetProperty(size switch { 1 => "Small", 3 => "Large", _ => "Medium" });
        return table.TryGetProperty(Tiers[Math.Clamp(tier, 0, 4)], out var v) ? v.GetInt32() : 0;
    }

    /// <summary>카드 한 장의 기본 가격: 카드 정의의 등급별 BuyPrice·SellPrice가 있으면 그 값, 없으면 표준 가격표.</summary>
    public int CardPrice(string template, string type, int size, int tier, bool buy)
    {
        if (HasCard(template) && TierAttributes(template, tier).TryGetValue(buy ? "BuyPrice" : "SellPrice", out var own))
            return own;
        return Price(type, size, tier, buy);
    }

    /// <summary>날짜별 아이템·스킬 등급 확률(ItemSkillSpawnTierPercantagesByDay). 20일 뒤는 20일 값.</summary>
    public double[] TierOdds(int day)
    {
        var table = Mode.GetProperty("ItemSkillSpawnTierPercantagesByDay").GetProperty(Math.Clamp(day, 1, 20).ToString());
        return Tiers.Take(4).Select(t => table.TryGetProperty(t, out var v) ? v.GetDouble() : 0).ToArray();
    }

    /// <summary>엔진용 카드 속성: 시작 등급부터 이 등급까지의 Attributes를 차례로 덮어쓴다(combat-sim Coverage와 같은 방식).</summary>
    public Dictionary<string, int> TierAttributes(string id, int tier)
    {
        var attrs = new Dictionary<string, int>();
        var card = Card(id);
        if (!card.TryGetProperty("Tiers", out var tiers) || tiers.ValueKind != JsonValueKind.Object)
            return attrs;
        for (var t = 0; t <= tier; t++)
            if (tiers.TryGetProperty(Tiers[t], out var level) && level.TryGetProperty("Attributes", out var a) && a.ValueKind == JsonValueKind.Object)
                foreach (var p in a.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.Number)
                        attrs[p.Name] = (int)p.Value.GetDouble();
        if (attrs.TryGetValue("CooldownMax", out var cd))
            attrs["Cooldown"] = cd;
        if (attrs.TryGetValue("AmmoMax", out var ammo))
            attrs["Ammo"] = ammo;
        return attrs;
    }
}
