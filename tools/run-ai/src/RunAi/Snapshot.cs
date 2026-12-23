using System.Text.Json;

namespace RunAi;

/// <summary>해독한 기록의 한 시점(before)을 가상 판 상태로 되살린다. 끝난 판 검토에만 쓴다.</summary>
public sealed partial class Rules
{
    /// <summary>MissingSockets: 칸을 몰라 빼고 되살린 아이템 수(배치·인접 판정에서 이 결정을 뺀다).</summary>
    public sealed record Restored(RunState State, List<string> OfferIds, int MissingSockets = 0);

    public Restored? FromSnapshot(JsonElement b, string hero)
    {
        if (b.ValueKind != JsonValueKind.Object || !b.TryGetProperty("player", out var p))
            return null;
        var s = new RunState
        {
            Hero = hero, Day = Int(b, "day"), Hour = Int(b, "hour"), Victories = Int(b, "victories"), Defeats = Int(b, "defeats"),
            Gold = Int(p, "Gold"), Income = Int(p, "Income"), Xp = Int(p, "Experience"), Level = Math.Max(1, Int(p, "Level")),
            Prestige = Int(p, "Prestige"), HealthMax = Int(p, "HealthMax"),
        };
        foreach (var id in GameData.Strs(data.Mode, "ExclusionSet"))
            s.Excluded.Add(id.ToLowerInvariant());
        var missing = 0;
        // 칸 효과(Piano 음표·화덕·냉장고의 SocketEffect)도 기록 값으로 되살린다(2026-12-23). 전에는 빠져 있어 그 칸의 오라가 가상 전투에 없었다.
        if (b.TryGetProperty("effects", out var effects) && effects.ValueKind == JsonValueKind.Array)
            foreach (var ef in effects.EnumerateArray())
            {
                var et = GameData.Str(ef, "template").ToLowerInvariant();
                if (!data.HasCard(et) || (GameData.Str(ef, "owner") ?? "Player") != "Player" || GameData.Str(ef, "section") != "Hand"
                    || GameData.Str(ef, "socket") is not { Length: > 7 } es || !es.StartsWith("Socket_"))
                    continue;
                var ec = NewCard(s, et, Math.Max(0, Array.IndexOf(GameData.Tiers, GameData.Str(ef, "tier"))), "Hand", int.Parse(es[7..]));
                ec.Id = GameData.Str(ef, "id");
                s.SocketEffects.Add(ec);
            }
        foreach (var (list, isSkill) in new[] { ("items", false), ("skills", true) })
        {
            if (!b.TryGetProperty(list, out var arr) || arr.ValueKind != JsonValueKind.Array)
                continue;
            foreach (var it in arr.EnumerateArray())
            {
                var template = GameData.Str(it, "template").ToLowerInvariant();
                if (!data.HasCard(template))
                    continue;
                var tier = Math.Max(0, Array.IndexOf(GameData.Tiers, GameData.Str(it, "tier")));
                var section = isSkill ? "Skill" : GameData.Str(it, "section");
                if (!isSkill && section is not ("Hand" or "Stash"))
                    continue;
                var socket = GameData.Str(it, "socket") is { Length: > 7 } sk && sk.StartsWith("Socket_") ? int.Parse(sk[7..]) : -1;
                if (!isSkill && socket < 0)
                {
                    missing++;
                    continue;
                }
                var c = NewCard(s, template, tier, section, socket);
                c.Id = GameData.Str(it, "id");
                if (!isSkill && it.TryGetProperty("sell", out var sell) && sell.ValueKind == JsonValueKind.Number)
                    c.ValueBonus = sell.GetInt32() - SellPrice(c);
                // 인챈트·태그는 기록 값을 그대로 쓴다(decisions-v2부터 있음, 2026-12-23). 능력치 영구 증가는 오라와 가릴 수 없어 되살리지 않는다.
                c.Enchant = GameData.Str(it, "enchant") is { Length: > 0 } en ? en : null;
                // 퀘스트 진행값(Quest_n, QuestCompletedCount)은 오라가 건드리지 않으므로 기록 값을 되살린다(2026-12-23).
                if (it.TryGetProperty("attrs", out var at) && at.ValueKind == JsonValueKind.Object)
                    foreach (var qa in at.EnumerateObject())
                        if ((qa.Name.StartsWith("Quest_") || qa.Name == "QuestCompletedCount") && qa.Value.ValueKind == JsonValueKind.Number
                            && qa.Value.GetInt32() - data.TierAttributes(template, tier).GetValueOrDefault(qa.Name) is var qd && qd != 0)
                            c.AttrBonus[qa.Name] = qd;
                if (it.TryGetProperty("tags", out var tg) && tg.ValueKind == JsonValueKind.Array)
                    c.Tags = [.. tg.EnumerateArray().Select(x => x.GetString()!)];
                if (it.TryGetProperty("hidden_tags", out var htg) && htg.ValueKind == JsonValueKind.Array)
                    c.HiddenTags = [.. htg.EnumerateArray().Select(x => x.GetString()!)];
                (isSkill ? s.Skills : s.Items).Add(c);
            }
        }
        var rules = b.TryGetProperty("rules", out var r) && r.ValueKind == JsonValueKind.Object ? r : default;
        var state = GameData.Str(b, "state");
        var ids = new List<string>();
        if (!b.TryGetProperty("selection", out var sel) || sel.ValueKind != JsonValueKind.Array)
            return new Restored(s, ids, missing);
        s.Free = Bool(rules, "free");
        s.Multiple = Bool(rules, "multiple");
        s.CanExit = Bool(rules, "exit");
        s.Encounter = GameData.Str(b, "encounter") is { Length: > 0 } enc ? enc.ToLowerInvariant() : null;
        // 만남 고르기 화면 안이면 그 만남의 경험치는 아직 안 받은 상태다(나갈 때 받음).
        if (state == "Encounter" && s.Encounter != null && data.HasCard(s.Encounter)
            && data.Card(s.Encounter).TryGetProperty("ExperienceAwardUponSelection", out var xpAward) && xpAward.ValueKind == JsonValueKind.Number)
            s.PendingXp = (int)xpAward.GetDouble();
        s.RerollCost = Int(b, "reroll_cost");
        s.RerollsLeft = b.TryGetProperty("rerolls_remaining", out var rl) && rl.ValueKind == JsonValueKind.Number ? rl.GetInt32() : -1;
        if (s.Encounter != null && data.HasCard(s.Encounter) && rules.ValueKind == JsonValueKind.Object
            && rules.TryGetProperty("reroll", out var rr) && rr.ValueKind == JsonValueKind.Object)
            s.RerollQuery = new JsonQuery(s.Encounter, "SelectionContext.SpawnContext");
        foreach (var o in sel.EnumerateArray())
        {
            var template = GameData.Str(o, "template").ToLowerInvariant();
            var type = GameData.Str(o, "type");
            var tier = Math.Max(0, Array.IndexOf(GameData.Tiers, GameData.Str(o, "tier")));
            Offer? offer = type switch
            {
                "PvpEncounter" => new Offer("Encounter", "pvp", "PvP", 0, 0),
                _ when !data.HasCard(template) => null,
                "Item" or "Skill" => new Offer(type, template, GameData.Str(data.Card(template), "InternalName"), tier,
                    s.Free ? 0 : o.TryGetProperty("buy", out var buy) && buy.ValueKind == JsonValueKind.Number ? buy.GetInt32()
                        : data.CardPrice(template, type, type == "Skill" ? 2 : GameData.SizeOf(GameData.Str(o, "size")), tier, buy: true)),
                _ when state == "Choice" => new Offer("Encounter", template, GameData.Str(data.Card(template), "InternalName"), 0, 0),
                // 단계 가격은 기록 화면의 buy 값(예: Apothecary 5, Upgrade (Aldric) 7).
                _ => new Offer("Step", template, GameData.Str(data.Card(template), "InternalName"), tier,
                    o.TryGetProperty("buy", out var stepBuy) && stepBuy.ValueKind == JsonValueKind.Number ? stepBuy.GetInt32() : 0),
            };
            if (offer == null)
                continue;
            // 선택지에 붙어 나온 인챈트도 기록 값을 쓴다(2026-12-23, 예: 81c7a046#42 Bedazzler Shielded).
            if (offer.Kind == "Item" && GameData.Str(o, "enchant") is { Length: > 0 } offerEnchant)
                offer = offer with { Enchant = offerEnchant };
            s.Offers.Add(offer);
            ids.Add(GameData.Str(o, "id"));
        }
        s.Phase = state == "Choice" ? Phase.Choice
            : s.Offers.Any(x => x.Kind is "Item" or "Skill") && !s.Free || s.Multiple ? Phase.Shop : Phase.Pick;
        return new Restored(s, ids, missing);
    }
}

public sealed partial class Rules
{
    /// <summary>기록된 상점과 같은 상인·날짜·영웅으로 가상 상점을 한 번 뽑는다(분포 비교용).</summary>
    public List<Offer> SampleShop(RunState s, Random rng) =>
        s.Encounter != null && data.HasCard(s.Encounter)
            ? BuildOffers(s, new JsonQuery(s.Encounter, "SelectionContext.SpawnContext"), rng, !s.Free && s.RerollQuery != null)
            : [];

    public (int Low, int High) TierRangeOf(string template) => data.TierRange(template);
}
