#nullable enable
using BazaarGameShared.Domain.Spawning.SpawningContexts;
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Effect.Actions;
using BazaarGameShared.Domain.Effect.Trigger;
using BazaarGameShared.Domain.Values;
using BazaarPlusPlus.GameInterop.StaticCards;

namespace BazaarPlusPlus.Game.LiveBuildPanel;

// Fixed card data only: which cards hand out items or gold at day start (economy) and how many
// items arrive tomorrow. A spawn count that is not a fixed number is reported as unknown.
internal static class ShopCardTraits
{
    internal readonly record struct Traits(bool Economy, int DaySpawn, bool DaySpawnUnknown, bool HourSpawn);

    private static readonly Dictionary<Guid, Traits> Cache = new();

    internal static Traits Of(Guid templateId)
    {
        if (Cache.TryGetValue(templateId, out var known))
            return known;
        var template = BppStaticDataAccess.GetCardTemplate(
            BppStaticDataAccess.TryGetReadyManagerObject(),
            templateId
        );
        if (template == null)
            return default; // Not cached: static data may still be loading.
        var economy = template.HiddenTags.Contains(EHiddenTag.Income)
            || template.HiddenTags.Contains(EHiddenTag.Gold)
            || template.HiddenTags.Contains(EHiddenTag.Value);
        var spawn = 0;
        var unknown = false;
        var hourly = false;
        foreach (var ability in template.Abilities.Values)
        {
            if (ability == null)
                continue;
            var day = Has<TTriggerOnDayStarted>(ability.Trigger);
            var hour = Has<TTriggerOnHourStarted>(ability.Trigger);
            if (!day && !hour)
                continue;
            foreach (var action in Flatten(ability.Action))
            {
                if (action is TActionGameSpawnCards spawnCards)
                {
                    if (hour)
                    {
                        hourly = true;
                        continue;
                    }
                    economy = true;
                    if (spawnCards.SpawnContext is TSpawnContextQuery { Limit: TFixedValue limit })
                        spawn += (int)limit.Value;
                    else
                        unknown = true;
                }
                else if (
                    day
                    && action is TActionPlayerModifyAttribute modify
                    && modify.AttributeType is EPlayerAttributeType.Gold or EPlayerAttributeType.Income
                )
                    economy = true;
            }
        }
        var traits = new Traits(economy, spawn, unknown, hourly);
        Cache[templateId] = traits;
        return traits;
    }

    private static bool Has<T>(TTriggerBase? trigger)
        where T : TTriggerBase =>
        trigger is T || (trigger is TTriggerOr any && any.Triggers.Any(Has<T>));

    private static IEnumerable<ITAction> Flatten(ITAction? action)
    {
        if (action is TActionAnd all)
            return all.Actions.SelectMany(Flatten);
        return action == null ? Array.Empty<ITAction>() : new[] { action };
    }
}
