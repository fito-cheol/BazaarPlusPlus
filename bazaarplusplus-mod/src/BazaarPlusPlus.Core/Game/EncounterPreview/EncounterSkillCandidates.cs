#nullable enable
using System.Globalization;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.EncounterPreview;

/// <summary>One dealable skill template, read from static data by the host.</summary>
public sealed class EncounterSkillCatalogEntry
{
    public EncounterSkillCatalogEntry(
        Guid templateId,
        string name,
        CardTier startingTier,
        IReadOnlyCollection<CardTier> tiers,
        IReadOnlyCollection<CardHero> heroes,
        IReadOnlyCollection<CardTag> tags,
        IReadOnlyCollection<CardHiddenTag> hiddenTags,
        CardSize? size = null
    )
    {
        TemplateId = templateId;
        Name = name ?? string.Empty;
        StartingTier = startingTier;
        Tiers = tiers ?? Array.Empty<CardTier>();
        Heroes = heroes ?? Array.Empty<CardHero>();
        Tags = tags ?? Array.Empty<CardTag>();
        HiddenTags = hiddenTags ?? Array.Empty<CardHiddenTag>();
        Size = size;
    }

    public Guid TemplateId { get; }
    public string Name { get; }
    public CardTier StartingTier { get; }
    public IReadOnlyCollection<CardTier> Tiers { get; }
    public IReadOnlyCollection<CardHero> Heroes { get; }
    public IReadOnlyCollection<CardTag> Tags { get; }
    public IReadOnlyCollection<CardHiddenTag> HiddenTags { get; }
    public CardSize? Size { get; }

    // Same name space as EncounterInventoryCard.TagNames (EffectiveCardTags.EncounterTagNames).
    public IEnumerable<string> TagNames() =>
        Tags.Select(tag => tag.ToString()).Concat(HiddenTags.Select(tag => tag.ToString()));

    public bool CanBe(CardTier tier) =>
        tier >= StartingTier && (Tiers.Count == 0 || Tiers.Contains(tier));
}

public sealed class EncounterSkillCandidate
{
    public EncounterSkillCandidate(
        EncounterSkillCatalogEntry skill,
        double? percent,
        int synergyCards,
        IReadOnlyList<string> sharedTags
    )
    {
        Skill = skill;
        Percent = percent;
        SynergyCards = synergyCards;
        SharedTags = sharedTags;
    }

    public EncounterSkillCatalogEntry Skill { get; }

    /// <summary>Chance that one dealt skill is this one; null when the tier split is unknown.</summary>
    public double? Percent { get; }

    /// <summary>Owned cards sharing at least one tag with the skill.</summary>
    public int SynergyCards { get; }

    public IReadOnlyList<string> SharedTags { get; }
}

/// <summary>
/// The client's static data has no per-card spawn weight (TCardBase), so every skill in the
/// filtered pool is assumed equally likely within its tier. Tiers whose pool is empty are
/// dropped and the rest renormalised.
/// </summary>
public static class EncounterSkillCandidates
{
    private static readonly CardTier[] DealableTiers =
    {
        CardTier.Bronze,
        CardTier.Silver,
        CardTier.Gold,
        CardTier.Diamond,
    };

    public static IReadOnlyList<EncounterSkillCandidate> Compute(
        EncounterRewardFilter filter,
        IReadOnlyList<EncounterSkillCatalogEntry> catalog,
        CardHero? hero,
        EncounterInventory? inventory,
        GameDataDayTierTable? dayTiers
    )
    {
        if (
            filter == null
            || filter.CardType != CardType.Skill
            || catalog == null
            || catalog.Count == 0
        )
            return Array.Empty<EncounterSkillCandidate>();

        var tierWeights = TierWeights(filter, dayTiers);
        var tiersToCheck =
            tierWeights?.Keys.ToArray()
            ?? (filter.Tiers.Count > 0 ? filter.Tiers.ToArray() : DealableTiers);

        var basePool = catalog.Where(skill => MatchesFacets(skill, filter, hero)).ToList();
        var pools = new Dictionary<CardTier, List<EncounterSkillCatalogEntry>>();
        foreach (var tier in tiersToCheck)
        {
            var pool = basePool.Where(skill => skill.CanBe(tier)).ToList();
            if (pool.Count > 0)
                pools[tier] = pool;
        }

        Dictionary<Guid, double>? percents = null;
        if (tierWeights != null)
        {
            var total = pools.Keys.Sum(tier => tierWeights[tier]);
            if (total > 0)
            {
                percents = new Dictionary<Guid, double>();
                foreach (var (tier, pool) in pools)
                {
                    var share = tierWeights[tier] / total * 100.0 / pool.Count;
                    foreach (var skill in pool)
                        percents[skill.TemplateId] = percents.TryGetValue(
                            skill.TemplateId,
                            out var p
                        )
                            ? p + share
                            : share;
                }
            }
        }

        var seen = new HashSet<Guid>();
        var result = new List<EncounterSkillCandidate>();
        foreach (var skill in pools.Values.SelectMany(pool => pool))
        {
            if (!seen.Add(skill.TemplateId))
                continue;
            var (count, shared) = Synergy(skill, inventory);
            result.Add(
                new EncounterSkillCandidate(
                    skill,
                    percents != null && percents.TryGetValue(skill.TemplateId, out var p)
                        ? p
                        : null,
                    count,
                    shared
                )
            );
        }

        return result
            .OrderByDescending(candidate => candidate.SynergyCards)
            .ThenByDescending(candidate => candidate.Percent ?? 0)
            .ThenBy(candidate => candidate.Skill.Name, StringComparer.Ordinal)
            .ToList();
    }

    private static Dictionary<CardTier, double>? TierWeights(
        EncounterRewardFilter filter,
        GameDataDayTierTable? dayTiers
    )
    {
        if (filter.Tiers.Count == 1)
            return new Dictionary<CardTier, double> { [filter.Tiers[0]] = 1.0 };
        if (dayTiers == null || !filter.UsesDayTierDistribution)
            return null;

        var weights = new Dictionary<CardTier, double>();
        foreach (var entry in dayTiers.Entries)
            if (entry.Percent > 0 && (filter.Tiers.Count == 0 || filter.Tiers.Contains(entry.Tier)))
                weights[entry.Tier] = (double)entry.Percent;
        return weights.Count == 0 ? null : weights;
    }

    private static bool MatchesFacets(
        EncounterSkillCatalogEntry skill,
        EncounterRewardFilter filter,
        CardHero? hero
    )
    {
        if (!filter.FromAnyHero && hero is { } current && current != CardHero.Common)
        {
            if (!skill.Heroes.Contains(current) && !skill.Heroes.Contains(CardHero.Common))
                return false;
        }
        if (filter.Sizes.Count > 0 && skill.Size is { } size && !filter.Sizes.Contains(size))
            return false;
        foreach (var tag in filter.Tags)
            if (!skill.Tags.Contains(tag))
                return false;
        foreach (var keyword in filter.Keywords)
            if (!skill.HiddenTags.Contains(keyword))
                return false;
        foreach (var tag in filter.ExcludedTags)
            if (skill.Tags.Contains(tag))
                return false;
        foreach (var keyword in filter.ExcludedKeywords)
            if (skill.HiddenTags.Contains(keyword))
                return false;
        return true;
    }

    private static (int Count, IReadOnlyList<string> Shared) Synergy(
        EncounterSkillCatalogEntry skill,
        EncounterInventory? inventory
    )
    {
        if (inventory == null)
            return (0, Array.Empty<string>());
        var names = skill.TagNames().ToHashSet(StringComparer.Ordinal);
        var shared = new SortedSet<string>(StringComparer.Ordinal);
        var count = 0;
        foreach (var card in inventory.Cards)
        {
            var hit = false;
            foreach (var tag in card.TagNames)
                if (names.Contains(tag))
                {
                    shared.Add(tag);
                    hit = true;
                }
            if (hit)
                count++;
        }
        return (count, shared.ToList());
    }
}

public static class EncounterSkillCandidateText
{
    private const string AccentColor = "#FFD37E";
    private const string SynergyColor = "#8FE07A";
    private const string MutedColor = "#B8AE98";

    private static readonly LocalizedTextSet Header = new(
        "Possible skills ({0}, equal odds assumed):",
        "可能的技能（{0} 个，按均等概率估算）：",
        "可能的技能（{0} 個，按均等機率估算）："
    );
    private static readonly LocalizedTextSet More = new("+{0} more", "另有 {0} 个", "另有 {0} 個");
    private static readonly LocalizedTextSet Fits = new(
        "fits {0} owned",
        "契合 {0} 张",
        "契合 {0} 張"
    );

    public static string Build(
        string choiceName,
        IReadOnlyList<EncounterSkillCandidate> candidates,
        int top = 6
    )
    {
        if (candidates == null || candidates.Count == 0)
            return string.Empty;

        var items = new List<TooltipMarkup.ListItem>();
        foreach (var candidate in candidates.Take(top))
        {
            var percent = candidate.Percent is { } p
                ? $"<color={AccentColor}>{p.ToString("0.#", CultureInfo.InvariantCulture)}%</color> "
                : string.Empty;
            var fit =
                candidate.SynergyCards > 0
                    ? $" <color={SynergyColor}>★ {string.Format(CultureInfo.InvariantCulture, L.Resolve(Fits), candidate.SynergyCards)} ({string.Join(", ", candidate.SharedTags.Take(3))})</color>"
                    : string.Empty;
            items.Add(new TooltipMarkup.ListItem($"{percent}{candidate.Skill.Name}{fit}"));
        }
        if (candidates.Count > top)
            items.Add(
                new TooltipMarkup.ListItem(
                    string.Format(
                        CultureInfo.InvariantCulture,
                        L.Resolve(More),
                        candidates.Count - top
                    ),
                    color: MutedColor
                )
            );

        var header = string.Format(
            CultureInfo.InvariantCulture,
            L.Resolve(Header),
            candidates.Count
        );
        if (!string.IsNullOrWhiteSpace(choiceName))
            header = $"<color={AccentColor}>{choiceName}</color> — {header}";
        return TooltipMarkup.Render(
            new TooltipMarkup.Block[]
            {
                new TooltipMarkup.ListBlock(header, items, fontSizePercent: 85),
            }
        );
    }
}

/// <summary>Optional host capability: hosts that can list dealable skill templates implement it.</summary>
public interface IEncounterSkillCatalogReads
{
    IReadOnlyList<EncounterSkillCatalogEntry> ReadSkillCatalog();
}
