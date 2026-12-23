using System.Text.Json;
using CombatSim.Core;

/// <summary>
/// 실험 1: 기록된 전투에서 인챈트·영구 증가·스킬을 빼고 승률이 얼마나 바뀌는지 잰다. 엔진은 바꾸지 않는다.
/// 기록 값은 오라가 이미 더해진 값이다(Engine.InferBases). 그래서 먼저 원래 보드에서 엔진이 구한 기본값(오라를 뺀 값)을 꺼내
/// <see cref="ToBase"/>로 「기본값으로 준 보드」(AttrsAreBase)를 만든 뒤 빼기를 한다. 오라는 엔진이 남은 카드로 다시 건다.
/// 영구 증가 = 기본값 − (등급까지 쌓은 기본값 + 인챈트 속성).
/// (2026-12-23 08:55 정정: 처음 판은 기록 값을 기본값으로 보고 빼서 오라가 두 번 빠졌다. 그 결과는 무효.) 정의에 없는 속성(쿨다운 남은 시간, Custom, 퀘스트 진행)은 건드리지 않는다.
/// </summary>
static class Ablation
{
    private static readonly string[] TierOrder = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"];

    public sealed record Stats(int Cards, int Changed, int Unknown);

    public static BattleData Copy(BattleData b) =>
        JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(b))!;

    public static BattleData ToBase(BattleData battle, JsonElement cards) => BaseBoard.From(battle, cards);

    private static bool Side(CardData c, bool player) => c.IsPlayer == player;

    private static Dictionary<string, double> EnchantAttrs(JsonElement def, string? name)
    {
        var result = new Dictionary<string, double>();
        if (name != null && def.TryGetProperty("Enchantments", out var all) && all.ValueKind == JsonValueKind.Object
            && all.TryGetProperty(name, out var e) && e.TryGetProperty("Attributes", out var a))
            foreach (var p in a.EnumerateObject())
                result[p.Name] = p.Value.GetDouble();
        return result;
    }

    private static List<string> EnchantStrings(JsonElement def, string? name, string key)
    {
        if (name != null && def.TryGetProperty("Enchantments", out var all) && all.ValueKind == JsonValueKind.Object
            && all.TryGetProperty(name, out var e) && e.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array)
            return [.. a.EnumerateArray().Select(x => x.GetString()!)];
        return [];
    }

    /// <summary>① 인챈트와 인챈트가 준 속성·태그를 뺀다.</summary>
    public static Stats RemoveEnchant(BattleData b, JsonElement cards, bool player)
    {
        int n = 0, changed = 0;
        foreach (var c in b.Cards.Where(c => Side(c, player) && c.Type == "Item"))
        {
            n++;
            if (c.Enchant == null || !cards.TryGetProperty(c.Template, out var def))
                continue;
            foreach (var (k, v) in EnchantAttrs(def, c.Enchant))
                if (c.Attrs.TryGetValue(k, out var cur))
                    Set(c, k, (int)Math.Round(cur - v));
            var tags = EnchantStrings(def, c.Enchant, "Tags");
            var hidden = EnchantStrings(def, c.Enchant, "HiddenTags");
            c.Tags = [.. c.Tags.Where(t => !tags.Contains(t))];
            c.HiddenTags = [.. c.HiddenTags.Where(t => !hidden.Contains(t))];
            c.Enchant = null;
            changed++;
        }
        return new Stats(n, changed, 0);
    }

    /// <summary>② 아이템 속성을 등급 기본값 + 인챈트 속성으로 되돌린다. 등급 정의가 없는 카드는 모름으로 센다.</summary>
    public static Stats RemoveGrowth(BattleData b, JsonElement cards, bool player, Func<string, bool>? only = null, List<object>? log = null)
    {
        int n = 0, changed = 0, unknown = 0;
        foreach (var c in b.Cards.Where(c => Side(c, player) && c.Type == "Item"))
        {
            n++;
            if (!cards.TryGetProperty(c.Template, out var def) || !def.GetProperty("Tiers").TryGetProperty(c.Tier, out _))
            {
                unknown++;
                continue;
            }
            var basis = new Dictionary<string, double>();
            foreach (var t in TierOrder.TakeWhile(t => t != c.Tier).Append(c.Tier))
                if (def.GetProperty("Tiers").TryGetProperty(t, out var step))
                    foreach (var a in step.GetProperty("Attributes").EnumerateObject())
                        basis[a.Name] = a.Value.GetDouble();
            foreach (var (k, v) in EnchantAttrs(def, c.Enchant))
                basis[k] = basis.GetValueOrDefault(k) + v;
            var any = false;
            foreach (var (k, v) in basis)
            {
                if (k is "Cooldown" or "Ammo" || k.StartsWith("Custom_") || k.StartsWith("Quest"))
                    continue;
                if (only != null && !only(k))
                    continue;
                if (c.Attrs.TryGetValue(k, out var cur) && cur != (int)Math.Round(v))
                {
                    log?.Add(new { card = c.Name, template = c.Template, tier = c.Tier, attr = k, tierBase = (int)Math.Round(v), recordedBase = cur });
                    Set(c, k, (int)Math.Round(v));
                    any = true;
                }
            }
            if (any)
                changed++;
        }
        return new Stats(n, changed, unknown);
    }

    /// <summary>③ 스킬을 절반(내림) 뺀다.</summary>
    public static Stats RemoveHalfSkills(BattleData b, bool player, Random rng)
    {
        var skills = b.Cards.Where(c => Side(c, player) && c.Type == "Skill").ToList();
        var drop = skills.OrderBy(_ => rng.Next()).Take(skills.Count / 2).ToHashSet();
        b.Cards = [.. b.Cards.Where(c => !drop.Contains(c))];
        return new Stats(skills.Count, drop.Count, 0);
    }

    private static void Set(CardData c, string key, int value)
    {
        var old = c.Attrs[key];
        c.Attrs[key] = value;
        // 시작 때 남은 시간·탄약이 최대값과 같았으면 함께 맞춘다.
        if (key == "CooldownMax" && c.Attrs.TryGetValue("Cooldown", out var cd) && cd == old)
            c.Attrs["Cooldown"] = value;
        if (key == "AmmoMax" && c.Attrs.TryGetValue("Ammo", out var am) && am == old)
            c.Attrs["Ammo"] = value;
    }
}
