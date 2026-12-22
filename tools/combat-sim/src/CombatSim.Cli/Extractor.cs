using System.Text;
using System.Text.Json;
using BazaarGameShared.Infra.Messages.CombatSimEvents;
using BazaarGameShared.Infra.Messages.GameSimEvents;
using BazaarGameShared.Infra.Messages.Shared;
using CombatSim.Core;
using Microsoft.Data.Sqlite;

namespace CombatSim.Cli;

/// <summary>게임 데이터와 재생 기록을 로컬 산출 폴더로 옮긴다. 원본은 읽기만 한다.</summary>
public static class Extractor
{
    public static SqliteConnection OpenReadOnly(string path)
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly }.ToString()
        );
        connection.Open();
        return connection;
    }

    /// <summary>카드 템플릿 중 전투에 쓰는 부분만 한 파일로 모은다.</summary>
    public static int ExtractCards(string gameDataPath, string outputPath)
    {
        string[] keep =
        [
            "Type", "InternalName", "Size", "Heroes", "Tags", "HiddenTags", "StartingTier", "Tiers",
            "Abilities", "Auras", "Enchantments", "Quests",
        ];
        using var db = OpenReadOnly(gameDataPath);
        using var command = db.CreateCommand();
        command.CommandText = "select Id, Data from cards order by Id";
        using var reader = command.ExecuteReader();
        using var stream = File.Create(outputPath);
        using var json = new Utf8JsonWriter(stream);
        json.WriteStartObject();
        var count = 0;
        while (reader.Read())
        {
            var text = reader.GetValue(1) is byte[] bytes ? Encoding.UTF8.GetString(bytes) : reader.GetString(1);
            using var card = JsonDocument.Parse(text);
            json.WritePropertyName(reader.GetString(0).ToLowerInvariant());
            json.WriteStartObject();
            foreach (var name in keep)
                if (card.RootElement.TryGetProperty(name, out var value))
                {
                    json.WritePropertyName(name);
                    value.WriteTo(json);
                }
            json.WriteEndObject();
            count++;
        }
        json.WriteEndObject();
        return count;
    }

    public static (BattleData Battle, ActualBattle Actual) ReadBattle(
        string id, string replayPath, SqliteConnection db, Func<long, JsonElement> cardsAt)
    {
        var replay = ReplayDecoder.Decode(replayPath);
        var battle = new BattleData { Id = id, Day = (int)replay.Spawn.Run.Day };
        using (var command = db.CreateCommand())
        {
            command.CommandText = "select player_hero, opponent_hero, recorded_at_ms from battles where battle_id=$id";
            command.Parameters.AddWithValue("$id", id);
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                battle.PlayerHero = reader.IsDBNull(0) ? "" : reader.GetString(0);
                battle.OpponentHero = reader.IsDBNull(1) ? "" : reader.GetString(1);
                battle.RecordedAtMs = reader.GetInt64(2);
            }
        }
        var cards = cardsAt(battle.RecordedAtMs);
        AddPlayerCards(battle, id, db, cards);
        foreach (var (key, value) in replay.PlayerAttributes)
            battle.Player[key] = value;
        foreach (var (key, value) in replay.Spawn.Player.Attributes)
            battle.Player[key.ToString()] = value;
        foreach (var (key, value) in replay.Spawn.Opponent.Attributes)
            battle.Opponent[key.ToString()] = value;

        foreach (var spawned in replay.Spawn.Events.OfType<GameSimEventCardSpawned>())
        {
            replay.Spawn.Cards.TryGetValue(spawned.InstanceId, out var update);
            if (battle.Cards.Any(c => c.Id == spawned.InstanceId))
                continue;
            var template = spawned.TemplateId.ToLowerInvariant();
            var card = new CardData
            {
                Id = spawned.InstanceId,
                Template = template,
                Type = spawned.Type.ToString(),
                IsPlayer = spawned.CombatantId.ToString() == "Player",
                Section = update?.Placement?.Section?.ToString() ?? "Hand",
                Socket = update?.Placement?.Socket is { } socket ? (int)socket : -1,
                Tier = update?.Tier?.ToString() ?? "Bronze",
                Enchant = update?.Enchantment is { } enchant && enchant.ToString() != "None" ? enchant.ToString() : null,
            };
            if (cards.TryGetProperty(template, out var definition))
            {
                card.Name = definition.GetProperty("InternalName").GetString() ?? "";
                card.Size = update?.Size?.ToString() ?? definition.GetProperty("Size").GetString() ?? "Small";
                card.Tags = update?.Tags?.Select(t => t.ToString()).ToList() ?? Strings(definition, "Tags");
                // 재생 기록이 숨은 태그를 빈 목록으로 보내는 카드가 있다(예: Microphone, 정의에는 TempoReference).
                // 비어 있으면 카드 정의 값을 쓴다. 근거: 그 태그를 조건으로 하는 Boom Mic 효과가 기록에서 발동함.
                card.HiddenTags = update?.HiddenTags is { Count: > 0 } hidden
                    ? hidden.Select(t => t.ToString()).ToList()
                    : Strings(definition, "HiddenTags");
                card.Heroes = update?.Heroes?.Select(t => t.ToString()).ToList() ?? Strings(definition, "Heroes");
            }
            if (update != null)
                foreach (var (key, value) in update.Attributes)
                    card.Attrs[key.ToString()] = value.Value;
            battle.Cards.Add(card);
        }

        var actual = new ActualBattle
        {
            PlayerWon = replay.Combat.Winner.ToString() == "Player",
            FrameCount = replay.Combat.Frames.Count,
        };
        for (var i = 0; i < replay.Combat.Frames.Count; i++)
        {
            var source = replay.Combat.Frames[i];
            var frame = new ActualFrame { F = i };
            foreach (var candidate in source.Events)
                frame.E.Add(ToEvent(candidate));
            AddPlayer(frame, "P", source.PlayerUpdates);
            AddPlayer(frame, "O", source.OpponentUpdates);
            foreach (var (cardId, update) in source.CardUpdates)
            {
                foreach (var (key, value) in update.Attributes)
                    frame.D[$"{cardId.Value}.{key}"] = [value.PreviousValue, value.CurrentValue];
                if (update.State != null)
                    frame.D[$"{cardId.Value}.State"] = [(int)update.State.PreviousValue, (int)update.State.CurrentValue];
            }
            actual.Frames.Add(frame);
        }
        return (battle, actual);
    }

    /// <summary>재생 파일에는 상대 카드만 있어 내 보드는 전투 시작 때 저장한 DB 스냅샷에서 읽는다.</summary>
    private static void AddPlayerCards(BattleData battle, string id, SqliteConnection db, JsonElement cards)
    {
        using var command = db.CreateCommand();
        command.CommandText = "select player_hand_json, player_skills_json from battle_snapshots where battle_id=$id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new InvalidDataException("전투 스냅샷이 없습니다.");
        for (var column = 0; column < 2; column++)
        {
            using var snapshot = JsonDocument.Parse(reader.GetString(column));
            foreach (var item in snapshot.RootElement.GetProperty("items").EnumerateArray())
            {
                string? Text(string name) =>
                    item.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() != "" ? v.GetString() : null;
                var template = Text("template_id")!.ToLowerInvariant();
                var card = new CardData
                {
                    Id = Text("instance_id")!,
                    Template = template,
                    Name = Text("name") ?? "",
                    Type = Text("type")!,
                    IsPlayer = true,
                    Section = Text("section") ?? "Hand",
                    Socket = Text("socket") is { } socket ? int.Parse(socket["Socket_".Length..]) : -1,
                    Size = Text("size") ?? "Small",
                    Tier = Text("tier") ?? "Bronze",
                    Enchant = Text("enchant"),
                    Tags = Strings(item, "tags"),
                    HiddenTags = Strings(item, "hidden_tags"),
                };
                if (cards.TryGetProperty(template, out var definition))
                {
                    card.Heroes = Strings(definition, "Heroes");
                    card.Name = definition.GetProperty("InternalName").GetString() ?? card.Name;
                    // 내 보드 기록의 숨은 태그도 빈 목록으로 오는 카드가 있다. 비어 있으면 카드 정의 값을 쓴다.
                    if (card.HiddenTags.Count == 0)
                        card.HiddenTags = Strings(definition, "HiddenTags");
                }
                foreach (var attribute in item.GetProperty("attributes").EnumerateObject())
                    card.Attrs[attribute.Name] = attribute.Value.GetInt32();
                battle.Cards.Add(card);
            }
        }
    }

    private static List<string> Strings(JsonElement card, string name) =>
        card.TryGetProperty(name, out var list) && list.ValueKind == JsonValueKind.Array
            ? list.EnumerateArray().Select(e => e.GetString()!).ToList()
            : [];

    private static void AddPlayer(ActualFrame frame, string side, CombatSimPlayerUpdate? update)
    {
        if (update == null)
            return;
        foreach (var (key, value) in update.Attributes)
            frame.D[$"{side}.{key}"] = [value.PreviousValue, value.CurrentValue];
        foreach (var h in update.HealthAdjustments)
            frame.H.Add($"{side} {h.DamageType} {h.AttributeChanged} {h.Amount}{(h.IsCrit ? " crit" : "")}{(h.IsDamageReduced ? " reduced" : "")}");
    }

    private static ActualEvent ToEvent(ICombatSimEvent candidate) =>
        candidate switch
        {
            CombatSimEventEffectExecuted e => new ActualEvent(
                e.ActionType.ToString(), e.EffectId, e.Source?.Value, e.TriggerSource?.Value, Target(e.Target)),
            CombatSimEventEffectTriggered e => new ActualEvent(
                "Triggered", e.EffectId, e.Source?.Value, e.TriggerSource?.Value, e.Targets.SelectMany(Target).ToList()),
            CombatSimEventEffectAuraExecuted e => new ActualEvent(
                "Aura", e.EffectId, e.Source?.Value, e.TriggerSource?.Value,
                (e.AppliedTo ?? []).SelectMany(Target).Select(t => "+" + t)
                    .Concat((e.RemovedFrom ?? []).SelectMany(Target).Select(t => "-" + t)).ToList()),
            CombatSimEventCombatantDied e => new ActualEvent("Died", "", null, null, [e.CombatantId.ToString()]),
            _ => new ActualEvent(candidate.GetType().Name.Replace("CombatSimEvent", ""), "", null, null, []),
        };

    private static List<string> Target(IEffectTarget? target) =>
        target switch
        {
            EffectTargetCard card => [card.Target.Value],
            EffectTargetPlayer player => [player.Target.ToString() == "Player" ? "P" : "O"],
            _ => [],
        };
}
