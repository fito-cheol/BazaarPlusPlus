#nullable enable

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>A card a merchant group can offer: the tiers it can come at (0 Bronze .. 3 Diamond).</summary>
public sealed record MerchantCard(Guid TemplateId, IReadOnlyCollection<int> Tiers)
{
    /// <summary>The card's starting tier (-1: unknown, no extra weight).</summary>
    public int StartTier { get; init; } = -1;
}

/// <summary>One spawn group of a merchant (prerequisites already applied) and its random weight.</summary>
public sealed record MerchantGroup(double Weight, IReadOnlyList<MerchantCard> Cards);

/// <summary>
/// Shop odds from card data only: the chance that a merchant's offer holds at least one wanted
/// card. Model (an assumption, checked against recorded shops): pick a group by weight, a tier by
/// the day's tier table among tiers that group can offer, then a card within that tier, a card whose
/// starting tier is that tier weighing <see cref="StartTierWeight"/>; slots are independent.
/// </summary>
public static class MerchantOdds
{
    /// <summary>
    /// Weight of a card offered at its own starting tier. Measured on 8 recorded runs (gold offers:
    /// 111 of 206 were gold-start cards, 40 expected if uniform); the game's actual rule is unconfirmed.
    /// </summary>
    public const double StartTierWeight = 2;

    private static double Weight(MerchantCard card, int tier) => card.StartTier == tier ? StartTierWeight : 1;

    /// <summary>Chance per slot with a wanted test that can depend on the tier (e.g. price).</summary>
    public static double? PerSlot(
        IReadOnlyList<MerchantGroup> groups,
        IReadOnlyList<double> dayTiers,
        Func<Guid, int, bool> wanted
    )
    {
        if (dayTiers.Count != 4)
            return null;
        double total = 0, hit = 0;
        var any = false;
        foreach (var group in groups)
        {
            if (group.Weight <= 0)
                continue;
            // A group with nothing to offer still takes its share of picks (it is not renormalised away).
            total += group.Weight;
            var byTier = Enumerable.Range(0, 4).Select(tier => group.Cards.Where(card => card.Tiers.Contains(tier)).ToArray()).ToArray();
            var tierWeight = Enumerable.Range(0, 4).Sum(tier => byTier[tier].Length > 0 ? dayTiers[tier] : 0);
            if (tierWeight <= 0)
                continue;
            any = true;
            hit += group.Weight
                * Enumerable
                    .Range(0, 4)
                    .Where(tier => byTier[tier].Length > 0)
                    .Sum(tier =>
                        dayTiers[tier] / tierWeight
                        * byTier[tier].Where(card => wanted(card.TemplateId, tier)).Sum(card => Weight(card, tier))
                        / byTier[tier].Sum(card => Weight(card, tier))
                    );
        }
        return any && total > 0 ? hit / total : null;
    }

    /// <summary>Chance that one slot holds a wanted card; null when nothing can be offered.</summary>
    public static double? PerSlot(
        IReadOnlyList<MerchantGroup> groups,
        IReadOnlyList<double> dayTiers,
        IReadOnlyCollection<Guid> wanted
    ) => PerSlot(groups, dayTiers, (id, _) => wanted.Contains(id));

    /// <summary>Chance of at least one wanted card among <paramref name="slots"/> offers.</summary>
    public static double? AtLeastOne(
        IReadOnlyList<MerchantGroup> groups,
        IReadOnlyList<double> dayTiers,
        IReadOnlyCollection<Guid> wanted,
        int slots
    ) => PerSlot(groups, dayTiers, wanted) is { } p && slots > 0 ? 1 - Math.Pow(1 - p, slots) : null;

    public static double? AtLeastOne(
        IReadOnlyList<MerchantGroup> groups,
        IReadOnlyList<double> dayTiers,
        Func<Guid, int, bool> wanted,
        int slots
    ) => PerSlot(groups, dayTiers, wanted) is { } p && slots > 0 ? 1 - Math.Pow(1 - p, slots) : null;
}
