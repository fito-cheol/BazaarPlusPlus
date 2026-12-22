#nullable enable

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>A card a merchant group can offer: the tiers it can come at (0 Bronze .. 3 Diamond).</summary>
public sealed record MerchantCard(Guid TemplateId, IReadOnlyCollection<int> Tiers);

/// <summary>One spawn group of a merchant (prerequisites already applied) and its random weight.</summary>
public sealed record MerchantGroup(double Weight, IReadOnlyList<MerchantCard> Cards);

/// <summary>
/// Shop odds from card data only: the chance that a merchant's offer holds at least one wanted
/// card. Model (an assumption, checked against recorded shops): pick a group by weight, a tier by
/// the day's tier table among tiers that group can offer, then a card uniformly within that tier;
/// slots are independent.
/// </summary>
public static class MerchantOdds
{
    /// <summary>Chance that one slot holds a wanted card; null when nothing can be offered.</summary>
    public static double? PerSlot(
        IReadOnlyList<MerchantGroup> groups,
        IReadOnlyList<double> dayTiers,
        IReadOnlyCollection<Guid> wanted
    )
    {
        if (dayTiers.Count != 4)
            return null;
        double total = 0, hit = 0;
        foreach (var group in groups)
        {
            if (group.Weight <= 0)
                continue;
            var byTier = Enumerable
                .Range(0, 4)
                .Select(tier => group.Cards.Where(card => card.Tiers.Contains(tier)).ToArray())
                .ToArray();
            var tierWeight = Enumerable.Range(0, 4).Sum(tier => byTier[tier].Length > 0 ? dayTiers[tier] : 0);
            if (tierWeight <= 0)
                continue;
            total += group.Weight;
            hit += group.Weight
                * Enumerable
                    .Range(0, 4)
                    .Where(tier => byTier[tier].Length > 0)
                    .Sum(tier =>
                        dayTiers[tier] / tierWeight
                        * byTier[tier].Count(card => wanted.Contains(card.TemplateId))
                        / byTier[tier].Length
                    );
        }
        return total > 0 ? hit / total : null;
    }

    /// <summary>Chance of at least one wanted card among <paramref name="slots"/> offers.</summary>
    public static double? AtLeastOne(
        IReadOnlyList<MerchantGroup> groups,
        IReadOnlyList<double> dayTiers,
        IReadOnlyCollection<Guid> wanted,
        int slots
    ) => PerSlot(groups, dayTiers, wanted) is { } p && slots > 0 ? 1 - Math.Pow(1 - p, slots) : null;
}
