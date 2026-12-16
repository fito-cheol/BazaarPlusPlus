#nullable enable
using BazaarPlusPlus.Core.Cards;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>One ten-win library build reduced to what the axis classifier needs.</summary>
public sealed class LibraryBuild
{
    public LibraryBuild(
        int buildId,
        IReadOnlyList<Guid> templateIds,
        int completedRunCount,
        int tenWinRunCount,
        int? tenWinRateBps,
        object? source = null
    )
    {
        BuildId = buildId;
        TemplateIds = templateIds;
        CompletedRunCount = completedRunCount;
        TenWinRunCount = tenWinRunCount;
        TenWinRateBps = tenWinRateBps;
        Source = source;
    }

    public int BuildId { get; }
    public IReadOnlyList<Guid> TemplateIds { get; }
    public int CompletedRunCount { get; }
    public int TenWinRunCount { get; }
    public int? TenWinRateBps { get; }

    /// <summary>Host object (the corpus build) for projecting a native board.</summary>
    public object? Source { get; }
}

/// <summary>An archetype axis built from the ten-win library for one hero.</summary>
public sealed class LibraryAxis
{
    public LibraryAxis(
        string name,
        IReadOnlyList<string> tags,
        IReadOnlyList<LibraryBuild> builds,
        IReadOnlyCollection<Guid> sharedItems,
        IReadOnlyCollection<Guid> coreItems,
        IReadOnlyCollection<Guid> ownedItems,
        int bestBuildOverlap
    )
    {
        Name = name;
        Tags = tags;
        Builds = builds;
        SharedItems = sharedItems;
        CoreItems = coreItems;
        OwnedItems = ownedItems;
        BestBuildOverlap = bestBuildOverlap;
    }

    public string Name { get; }
    public IReadOnlyList<string> Tags { get; }

    /// <summary>Best first: ten-win run count, then ten-win rate, then completed runs.</summary>
    public IReadOnlyList<LibraryBuild> Builds { get; }

    /// <summary>Items in at least two of the axis builds.</summary>
    public IReadOnlyCollection<Guid> SharedItems { get; }

    /// <summary>Items in at least half of the axis builds (and at least two).</summary>
    public IReadOnlyCollection<Guid> CoreItems { get; }

    /// <summary>Current shop/stash/board items that appear in any build on this axis.</summary>
    public IReadOnlyCollection<Guid> OwnedItems { get; }

    /// <summary>The most current items any single build on this axis contains.</summary>
    public int BestBuildOverlap { get; }

    public int TenWinRuns => Builds.Sum(b => b.TenWinRunCount);
}

/// <summary>
/// Classifies a hero's ten-win library into archetype axes by item tags and ranks the axes by
/// how many of the player's current items each axis can use. Each build lands on exactly one
/// axis. Practice/review aid: it never reads ranked-match advice.
/// </summary>
public static class ArchetypeLibraryGuide
{
    /// <summary>
    /// Tags that name an archetype, in tie-break order. Card types first come from CardTag,
    /// mechanics from CardHiddenTag; generic tags (Damage, Cooldown, Gold, ...) are left out.
    /// </summary>
    public static readonly string[] AxisTags =
    {
        nameof(CardTag.Relic),
        nameof(CardHiddenTag.Burn),
        nameof(CardHiddenTag.Poison),
        nameof(CardTag.Weapon),
        nameof(CardHiddenTag.Crit),
        nameof(CardHiddenTag.Slow),
        nameof(CardHiddenTag.Freeze),
        nameof(CardHiddenTag.Haste),
        nameof(CardHiddenTag.Shield),
        nameof(CardHiddenTag.Heal),
        nameof(CardHiddenTag.HealthRegen),
        nameof(CardHiddenTag.Lifesteal),
        nameof(CardHiddenTag.Multicast),
        nameof(CardHiddenTag.Ammo),
        nameof(CardTag.Instrument),
        nameof(CardTag.Apparel),
        nameof(CardTag.Tech),
        nameof(CardTag.Drone),
        nameof(CardTag.Toy),
        nameof(CardTag.Dragon),
        nameof(CardTag.Vehicle),
        nameof(CardTag.Food),
        nameof(CardTag.Potion),
        nameof(CardTag.Tool),
        nameof(CardTag.Friend),
        nameof(CardTag.Aquatic),
        nameof(CardTag.Property),
        nameof(CardTag.Ray),
        nameof(CardTag.Dinosaur),
        nameof(CardTag.Reagent),
        nameof(CardTag.Trap),
    };

    private static readonly Dictionary<string, int> TagOrder = AxisTags
        .Select((tag, index) => (tag, index))
        .ToDictionary(p => p.tag, p => p.index, StringComparer.Ordinal);

    public const string MixedAxis = "Mixed";

    /// <summary>The axis tags of one build: up to two tags carried by at least two items.</summary>
    public static IReadOnlyList<string> AxisTagsOf(
        LibraryBuild build,
        Func<Guid, IReadOnlyCollection<string>> tagsOf
    )
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var id in build.TemplateIds.Distinct())
        foreach (var tag in tagsOf(id) ?? Array.Empty<string>())
            if (TagOrder.ContainsKey(tag))
                counts[tag] = counts.TryGetValue(tag, out var n) ? n + 1 : 1;
        return counts
            .Where(p => p.Value >= 2)
            .OrderByDescending(p => p.Value)
            .ThenBy(p => TagOrder[p.Key])
            .Take(2)
            .Select(p => p.Key)
            .OrderBy(t => TagOrder[t])
            .ToArray();
    }

    public static string AxisName(IReadOnlyList<string> tags) =>
        tags.Count == 0 ? MixedAxis : string.Join(" · ", tags);

    public static IReadOnlyList<LibraryAxis> Classify(
        IEnumerable<LibraryBuild> builds,
        Func<Guid, IReadOnlyCollection<string>> tagsOf,
        IReadOnlyCollection<Guid>? liveItems = null
    )
    {
        if (builds == null)
            throw new ArgumentNullException(nameof(builds));
        if (tagsOf == null)
            throw new ArgumentNullException(nameof(tagsOf));

        var tagCache = new Dictionary<Guid, IReadOnlyCollection<string>>();
        IReadOnlyCollection<string> CachedTags(Guid id)
        {
            if (!tagCache.TryGetValue(id, out var tags))
                tagCache[id] = tags = tagsOf(id) ?? Array.Empty<string>();
            return tags;
        }

        var live = new HashSet<Guid>(
            (liveItems ?? Array.Empty<Guid>()).Where(id => id != Guid.Empty)
        );
        return builds
            .Where(b => b != null && b.TemplateIds.Count > 0)
            .GroupBy(b => b.BuildId)
            .Select(g => g.First())
            .Select(b => (Build: b, Tags: AxisTagsOf(b, CachedTags)))
            .GroupBy(x => AxisName(x.Tags))
            .Select(g => BuildAxis(g.Key, g.First().Tags, g.Select(x => x.Build).ToArray(), live))
            .OrderByDescending(a => a.OwnedItems.Count)
            .ThenByDescending(a => a.BestBuildOverlap)
            .ThenBy(a => a.Name == MixedAxis ? 1 : 0)
            .ThenByDescending(a => a.TenWinRuns)
            .ThenBy(a => a.Name, StringComparer.Ordinal)
            .ToArray();
    }

    public static int Overlap(LibraryBuild build, IReadOnlyCollection<Guid> live) =>
        build.TemplateIds.Distinct().Count(live.Contains);

    private static LibraryAxis BuildAxis(
        string name,
        IReadOnlyList<string> tags,
        IReadOnlyList<LibraryBuild> builds,
        HashSet<Guid> live
    )
    {
        var ordered = builds
            .OrderByDescending(b => b.TenWinRunCount)
            .ThenByDescending(b => b.TenWinRateBps ?? 0)
            .ThenByDescending(b => b.CompletedRunCount)
            .ThenBy(b => b.BuildId)
            .ToArray();
        var counts = ordered
            .SelectMany(b => b.TemplateIds.Distinct())
            .GroupBy(id => id)
            .ToDictionary(g => g.Key, g => g.Count());
        var shared = counts.Where(p => p.Value >= 2).Select(p => p.Key).ToArray();
        var core = counts
            .Where(p => p.Value >= 2 && p.Value * 2 >= ordered.Length)
            .Select(p => p.Key)
            .ToArray();
        var owned = counts.Keys.Where(live.Contains).ToArray();
        var best = ordered.Length == 0 ? 0 : ordered.Max(b => Overlap(b, live));
        return new LibraryAxis(name, tags, ordered, shared, core, owned, best);
    }
}
