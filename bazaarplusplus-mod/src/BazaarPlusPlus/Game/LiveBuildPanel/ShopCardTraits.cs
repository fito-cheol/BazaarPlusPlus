#nullable enable
using BazaarGameShared.Domain.Core.Types;
using BazaarGameShared.Domain.Effect.Actions;
using BazaarGameShared.Domain.Effect.Trigger;
using BazaarGameShared.Domain.Spawning.SpawnFilters;
using BazaarGameShared.Domain.Spawning.SpawnFilters.Constraints;
using BazaarGameShared.Domain.Spawning.SpawningContexts;
using BazaarGameShared.Domain.Values;
using BazaarGameShared.Domain.Values.ReferenceValues;
using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.GameInterop.StaticCards;
using BazaarGameShared.Domain.Cards;
using BazaarGameShared.Domain.Cards.Interfaces;
using BazaarGameShared.Domain.Prerequisites.Conditionals;
using BazaarGameShared.Domain.Targeting;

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

    // One fixed money source at the card's tier, read from the card definition (same rule the
    // economy table was checked with): Spare Change into the wallet at day start, or the card's own
    // sell price rising at day or hour start. Any other money ability makes it formula-only (null).
    internal static EconomyGain? Gain(Guid templateId, string? tierName)
    {
        var manager = BppStaticDataAccess.TryGetReadyManagerObject();
        if (
            BppStaticDataAccess.GetCardTemplate(manager, templateId) is not IHasTierData card
            || !Enum.TryParse<ETier>(tierName, out var tier)
        )
            return null;
        var gains = new List<EconomyGain>();
        Guid? walletItem = null;
        (Guid Id, int Amount)? onSold = null;
        int Amount(TActionCardModifyAttribute modify) =>
            modify.Value switch
            {
                TFixedValue fixedValue => (int)fixedValue.Value,
                TReferenceValueCardAttribute reference => (int)(card.GetAttributeBaseValueAtTier(reference.AttributeType, tier) ?? 0),
                _ => 0,
            };
        foreach (var ability in ((TCardBase)card).Abilities.Values)
        {
            if (ability == null)
                continue;
            var day = Has<TTriggerOnDayStarted>(ability.Trigger);
            var hour = Has<TTriggerOnHourStarted>(ability.Trigger);
            // Items on level-up are left out (the management rule): they are not a daily gain.
            if (ability.Trigger is TTriggerOnPlayerAttributeChanged { AttributeType: EPlayerAttributeType.Level })
                continue;
            // Money Tree: this card's sell price rises when a given item (Spare Change) is sold.
            if (
                ability.Trigger is TTriggerOnCardSold { Subject: TTargetCardTriggerSource { Conditions: TCardConditionalId { IsNot: false, Id: var soldId } } }
                && ability.Action is TActionCardModifyAttribute { AttributeType: ECardAttributeType.SellPrice } soldModify
            )
            {
                if (onSold != null || Amount(soldModify) <= 0)
                    return null;
                onSold = (soldId, Amount(soldModify));
                continue;
            }
            foreach (var action in Flatten(ability.Action))
            {
                switch (action)
                {
                    case TActionCardModifyAttribute { AttributeType: ECardAttributeType.SellPrice } modify when day || hour:
                        var amount = Amount(modify);
                        if (amount <= 0)
                            return null;
                        gains.Add(new EconomyGain(day ? EconomyEarn.SellPerDay : EconomyEarn.SellPerHour, amount));
                        break;
                    case TActionGameSpawnCards spawn when day:
                        if (
                            spawn.SpawnContext is not TSpawnContextQuery { Limit: TFixedValue limit } query
                            || query.Groups.SelectMany(group => group.Filters).OfType<TSpawnFilterIdList>().SelectMany(list => list.Ids).ToArray()
                                is not { Length: 1 } ids
                            || BppStaticDataAccess.GetCardTemplate(manager, ids[0]) is not IHasTierData spawned
                        )
                            return null;
                        // Spare Change sells for its sell price, or its buy price where none is set.
                        var sell = spawned.GetAttributeBaseValueAtTier(ECardAttributeType.SellPrice, tier);
                        var price = (int)(sell > 0 ? sell : spawned.GetAttributeBaseValueAtTier(ECardAttributeType.BuyPrice, tier) ?? 0);
                        if (price <= 0)
                            return null;
                        walletItem = ids[0];
                        gains.Add(new EconomyGain(EconomyEarn.WalletPerDay, (int)limit.Value * price) { Items = (int)limit.Value });
                        break;
                    case TActionGameSpawnCards:
                    case TActionPlayerModifyAttribute { AttributeType: EPlayerAttributeType.Gold or EPlayerAttributeType.Income }:
                        return null; // Another money source: formula only.
                }
            }
        }
        if (gains.Count != 1)
            return null;
        if (onSold is not { } sold)
            return gains[0];
        // The bonus counts only when the items it waits for are the ones this card gives daily.
        return sold.Id == walletItem
            ? gains[0] with { Amount = gains[0].Amount + gains[0].Items * sold.Amount, SellItems = true }
            : null;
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
