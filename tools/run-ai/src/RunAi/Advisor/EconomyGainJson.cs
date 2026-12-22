using System.Text.Json;
using BazaarPlusPlus.Game.ChoiceGuide;
namespace RunAi;

/// <summary>
/// 모드 ShopCardTraits.Gain(feature/upstream-6.6.1 65f389d0)을 카드 JSON으로 옮긴 것. 게임 객체 대신 GameData.db의 같은 필드를 읽는다.
/// 하루·시간 시작이나 특정 카드 판매 때 자기 판매가를 올리는 효과, 하루 시작 때 정해진 카드 하나를 만드는 효과만 센다.
/// 그 밖의 골드·수입 효과는 Unknown, 다른 카드 만들기는 Ignored로 넘겨 EconomyValue.GainOf가 판정하게 한다.
/// </summary>
public static class EconomyGainJson
{
    /// <summary>모드의 경제 카드 표시(ShopCardTraits.Of): 숨은 태그 Income·Gold·Value 중 하나가 있으면.</summary>
    public static bool IsEconomy(GameData data, string template) =>
        data.HasCard(template) && data.Card(template).TryGetProperty("HiddenTags", out var tags) && tags.ValueKind == JsonValueKind.Array
        && tags.EnumerateArray().Any(t => t.GetString() is "Income" or "Gold" or "Value");

    public static EconomyGain? Gain(GameData data, string template, int tier)
    {
        if (!data.HasCard(template) || tier < 0 || tier > 4)
            return null;
        var card = data.Card(template);
        if (!card.TryGetProperty("Abilities", out var abilities) || abilities.ValueKind != JsonValueKind.Object)
            return null;
        var attrs = data.TierAttributes(template, tier);
        var effects = new List<EconomyEffect>();
        int Amount(JsonElement modify)
        {
            if (!modify.TryGetProperty("Value", out var v) || v.ValueKind != JsonValueKind.Object)
                return 0;
            return Type(v) switch
            {
                "TFixedValue" => v.TryGetProperty("Value", out var n) && n.ValueKind == JsonValueKind.Number ? (int)n.GetDouble() : 0,
                "TReferenceValueCardAttribute" => attrs.TryGetValue(Str(v, "AttributeType") ?? "", out var a) ? a : 0,
                _ => 0,
            };
        }
        static bool OwnRaise(JsonElement modify) =>
            Str(modify, "AttributeType") == "SellPrice" && modify.TryGetProperty("Target", out var t) && Type(t) == "TTargetCardSelf"
            && Str(modify, "Operation") == "Add";
        foreach (var ability in abilities.EnumerateObject().Select(p => p.Value))
        {
            if (ability.ValueKind != JsonValueKind.Object)
                continue;
            var trigger = ability.TryGetProperty("Trigger", out var tr) ? tr : default;
            var day = Has(trigger, "TTriggerOnDayStarted");
            var hour = Has(trigger, "TTriggerOnHourStarted");
            Guid? soldItem = null;
            if (Type(trigger) == "TTriggerOnCardSold" && trigger.TryGetProperty("Subject", out var subj) && Type(subj) == "TTargetCardTriggerSource"
                && subj.TryGetProperty("Conditions", out var cond) && Type(cond) == "TCardConditionalId"
                && !(cond.TryGetProperty("IsNot", out var isNot) && isNot.ValueKind == JsonValueKind.True)
                && Guid.TryParse(Str(cond, "Id"), out var sid))
                soldItem = sid;
            foreach (var action in Flatten(ability.TryGetProperty("Action", out var act) ? act : default))
            {
                var type = Type(action);
                if (type == "TActionCardModifyAttribute" && Str(action, "AttributeType") == "SellPrice" && (day || hour || soldItem != null))
                    effects.Add(!OwnRaise(action) ? new EconomyEffect(EconomyEffectKind.Unknown)
                        : soldItem is { } item ? new EconomyEffect(EconomyEffectKind.SellBonusWhenSold, Amount(action), Item: item)
                        : new EconomyEffect(day ? EconomyEffectKind.SellPriceAtDay : EconomyEffectKind.SellPriceAtHour, Amount(action)));
                else if (type == "TActionGameSpawnCards" && day)
                    effects.Add(DaySpawn(data, action, tier) ?? new EconomyEffect(EconomyEffectKind.Unknown));
                else if (type == "TActionGameSpawnCards" && hour
                    || type == "TActionPlayerModifyAttribute" && Str(action, "AttributeType") is "Gold" or "Income")
                    effects.Add(new EconomyEffect(EconomyEffectKind.Unknown));
                else if (type == "TActionGameSpawnCards")
                    effects.Add(new EconomyEffect(EconomyEffectKind.Ignored));
            }
        }
        return EconomyValue.GainOf(effects);
    }

    private static EconomyEffect? DaySpawn(GameData data, JsonElement spawn, int tier)
    {
        if (!spawn.TryGetProperty("SpawnContext", out var ctx) || Type(ctx) != "TSpawnContextQuery"
            || !ctx.TryGetProperty("Limit", out var limit) || Type(limit) != "TFixedValue"
            || !limit.TryGetProperty("Value", out var lv) || lv.ValueKind != JsonValueKind.Number
            || !ctx.TryGetProperty("Groups", out var groups) || groups.ValueKind != JsonValueKind.Array)
            return null;
        var ids = groups.EnumerateArray()
            .SelectMany(g => g.TryGetProperty("Filters", out var f) && f.ValueKind == JsonValueKind.Array ? f.EnumerateArray() : Enumerable.Empty<JsonElement>())
            .Where(f => Type(f) == "TSpawnFilterIdList" && f.TryGetProperty("Ids", out var i) && i.ValueKind == JsonValueKind.Array)
            .SelectMany(f => f.GetProperty("Ids").EnumerateArray().Select(x => x.GetString()))
            .ToArray();
        if (ids.Length != 1 || ids[0] is not { } id || !data.HasCard(id.ToLowerInvariant()) || !Guid.TryParse(id, out var gid))
            return null;
        var a = data.TierAttributes(id.ToLowerInvariant(), tier);
        var sell = a.TryGetValue("SellPrice", out var sp) ? sp : 0;
        var price = sell > 0 ? sell : a.TryGetValue("BuyPrice", out var bp) ? bp : 0;
        return new EconomyEffect(EconomyEffectKind.ItemsAtDay, price, (int)lv.GetDouble(), gid);
    }

    private static string? Type(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("$type", out var t) ? t.GetString() : null;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool Has(JsonElement trigger, string type) =>
        Type(trigger) == type || Type(trigger) == "TTriggerOr" && trigger.TryGetProperty("Triggers", out var ts) && ts.ValueKind == JsonValueKind.Array
            && ts.EnumerateArray().Any(t => Has(t, type));

    private static IEnumerable<JsonElement> Flatten(JsonElement action) =>
        Type(action) == "TActionAnd" && action.TryGetProperty("Actions", out var all) && all.ValueKind == JsonValueKind.Array
            ? all.EnumerateArray().SelectMany(Flatten)
            : action.ValueKind == JsonValueKind.Object ? [action] : [];
}
