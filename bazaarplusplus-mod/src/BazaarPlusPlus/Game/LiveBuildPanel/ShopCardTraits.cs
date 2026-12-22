#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Effect.Actions;
using BazaarGameShared.Domain.Effect.Trigger;
using BazaarGameShared.Domain.Spawning.SpawnFilters;
using BazaarGameShared.Domain.Spawning.SpawnFilters.Constraints;
using BazaarGameShared.Domain.Spawning.SpawningContexts;
using BazaarGameShared.Domain.Values;
using BazaarGameShared.Domain.Values.ReferenceValues;
using BazaarPlusPlus.GameInterop.StaticCards;

namespace BazaarPlusPlus.Game.LiveBuildPanel;

// Fixed card data only: which cards hand out items or gold at day start (economy) and what items
// arrive tomorrow. Skills need no slot and are skipped. A count read from a card attribute
// (Pitchfork: Custom_1) is resolved from the live card; a size that the spawn data does not pin
// down is reported as unknown.
internal static class ShopCardTraits
{
    /// <summary>Count: fixed number, or null with CountAttribute naming the live attribute. Slots: null when unknown.</summary>
    internal sealed record DaySpawn(int? Count, string? CountAttribute, int? Slots);

    internal sealed record Traits(bool Economy, IReadOnlyList<DaySpawn> DaySpawns, bool HourSpawn);

    private static readonly Traits Empty = new(false, Array.Empty<DaySpawn>(), false);
    private static readonly Dictionary<Guid, Traits> Cache = new();

    internal static Traits Of(Guid templateId)
    {
        if (Cache.TryGetValue(templateId, out var known))
            return known;
        var manager = BppStaticDataAccess.TryGetReadyManagerObject();
        var template = BppStaticDataAccess.GetCardTemplate(manager, templateId);
        if (template == null)
            return Empty; // Not cached: static data may still be loading.
        var economy = template.HiddenTags.Contains(EHiddenTag.Income)
            || template.HiddenTags.Contains(EHiddenTag.Gold)
            || template.HiddenTags.Contains(EHiddenTag.Value);
        var spawns = new List<DaySpawn>();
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
                    if (spawnCards.SpawnContext is not TSpawnContextQuery query)
                    {
                        spawns.Add(new DaySpawn(null, null, null));
                        continue;
                    }
                    if (OnlySkills(query))
                        continue; // Skills take no slot.
                    spawns.Add(
                        query.Limit switch
                        {
                            TFixedValue fixedCount => new DaySpawn((int)fixedCount.Value, null, Slots(query, manager)),
                            TReferenceValueCardAttribute attribute => new DaySpawn(null, attribute.AttributeType.ToString(), Slots(query, manager)),
                            _ => new DaySpawn(null, null, Slots(query, manager)),
                        }
                    );
                }
                else if (
                    day
                    && action is TActionPlayerModifyAttribute modify
                    && modify.AttributeType is EPlayerAttributeType.Gold or EPlayerAttributeType.Income
                )
                    economy = true;
            }
        }
        var traits = new Traits(economy, spawns, hourly);
        Cache[templateId] = traits;
        return traits;
    }

    private static IEnumerable<object> Constraints(TSpawnContextQuery query) =>
        query.Groups.SelectMany(group => group.Filters).OfType<TSpawnFilterQuery>().SelectMany(filter => FlattenConstraint(filter.Constraints));

    private static IEnumerable<object> FlattenConstraint(object? constraint) =>
        constraint switch
        {
            ConstraintAnd all => all.Constraints.SelectMany(FlattenConstraint),
            null => Array.Empty<object>(),
            _ => new[] { constraint },
        };

    private static bool OnlySkills(TSpawnContextQuery query) =>
        Constraints(query).OfType<ConstraintCardType>().Any(type =>
            !type.IsNot && type.Types.All(kind => kind.ToString() == "Skill"));

    // Slots per spawned card: from the listed card ids, or a single allowed size; else unknown.
    private static int? Slots(TSpawnContextQuery query, object? manager)
    {
        var filters = query.Groups.SelectMany(group => group.Filters).ToArray();
        if (filters.Length > 0 && filters.All(filter => filter is TSpawnFilterIdList))
        {
            var sizes = filters
                .Cast<TSpawnFilterIdList>()
                .SelectMany(list => list.Ids)
                .Select(id => BppStaticDataAccess.GetCardTemplate(manager, id)?.Size.ToString())
                .Select(SlotsOf)
                .ToArray();
            return sizes.Length > 0 && sizes.All(size => size != null) ? sizes.Max() : null;
        }
        var allowed = Constraints(query).OfType<ConstraintSize>().Where(size => !size.IsNot).ToArray();
        return allowed.Length == 1 && allowed[0].Sizes.Count() == 1
            ? SlotsOf(allowed[0].Sizes.First().ToString())
            : null;
    }

    private static int? SlotsOf(string? size) =>
        size switch
        {
            "Small" => 1,
            "Medium" => 2,
            "Large" => 3,
            _ => null,
        };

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
