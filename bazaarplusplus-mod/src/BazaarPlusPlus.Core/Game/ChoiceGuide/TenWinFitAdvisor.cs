#nullable enable

using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>Which ten-win builds a fit percentage was counted over.</summary>
public enum TenWinFitBasis
{
    /// <summary>Builds that contain every owned item.</summary>
    AllOwned,

    /// <summary>Builds that contain at least half of the owned items.</summary>
    HalfOwned,

    /// <summary>Every ten-win build of the hero (owned items gave too few builds).</summary>
    Hero,

    /// <summary>The ten-win builds closest to the owned items (rare shared cards weigh more).</summary>
    Nearest,
}

/// <summary>One shop item's share of the reference builds that also contain it.</summary>
public sealed record TenWinFit(Guid TemplateId, int MatchCount, int SampleCount)
{
    public int Percent => SampleCount == 0 ? 0 : (int)Math.Round(MatchCount * 100.0 / SampleCount);
}

public sealed record TenWinFitResult(
    TenWinFitBasis Basis,
    int SampleCount,
    IReadOnlyList<TenWinFit> Fits
);

/// <summary>
/// Statistics only, no learning: among the hero's ten-win builds that look like the current
/// board + stash, how often does each shop item appear. Narrow samples fall back to wider ones.
/// </summary>
public static class TenWinFitAdvisor
{
    public const int MinimumSample = 20;

    /// <summary>How many closest builds form the sample.</summary>
    public const int NearestCount = 40;

    /// <summary>Below this median of shared cards the closest builds are not called similar.</summary>
    public const double MinimumMedianShared = 2;

    // Sample = the NearestCount builds with the highest overlap score, where each shared card adds
    // log(builds / builds holding that card): sharing a rare card counts more than a common one.
    // When those builds share fewer than two owned cards (median), it falls back to the whole hero.
    public static TenWinFitResult Rank(
        IReadOnlyList<IReadOnlyCollection<Guid>> heroBuilds,
        IEnumerable<Guid> owned,
        IEnumerable<Guid> candidates,
        int nearest = NearestCount,
        double minimumMedianShared = MinimumMedianShared
    )
    {
        var builds = heroBuilds.Select(items => new HashSet<Guid>(items)).ToArray();
        var ownedSet = owned.Where(id => id != Guid.Empty).Distinct().ToArray();
        var candidateIds = candidates.Where(id => id != Guid.Empty).Distinct().ToArray();

        var basis = TenWinFitBasis.Hero;
        IReadOnlyList<HashSet<Guid>> sample = builds;
        // Owned cards no build holds say nothing about similarity: whole hero then.
        if (ownedSet.Length > 0 && builds.Length > nearest && ownedSet.Any(id => builds.Any(b => b.Contains(id))))
        {
            var weight = ownedSet.ToDictionary(
                id => id,
                id => builds.Count(b => b.Contains(id)) is var held and > 0 ? Math.Log((double)builds.Length / held) : 0
            );
            var closest = builds
                .Select((build, index) => (build, index, score: ownedSet.Where(build.Contains).Sum(id => weight[id]), shared: ownedSet.Count(build.Contains)))
                .OrderByDescending(entry => entry.score)
                .ThenBy(entry => entry.index)
                .Take(nearest)
                .ToArray();
            var shared = closest.Select(entry => entry.shared).OrderBy(count => count).ToArray();
            var median = (shared[(shared.Length - 1) / 2] + shared[shared.Length / 2]) / 2.0;
            if (median >= minimumMedianShared)
                (basis, sample) = (TenWinFitBasis.Nearest, closest.Select(entry => entry.build).ToArray());
        }

        var fits = candidateIds
            .Select(id => new TenWinFit(id, sample.Count(b => b.Contains(id)), sample.Count))
            .OrderByDescending(fit => fit.MatchCount)
            .ThenBy(fit => fit.TemplateId)
            .ToArray();
        return new TenWinFitResult(basis, sample.Count, fits);
    }

    /// <summary>One panel line: top shop items with their fit and the sample they came from.</summary>
    public static string Describe(TenWinFitResult result, Func<Guid, string> nameOf, int top = 3)
    {
        if (result.SampleCount == 0 || result.Fits.Count == 0)
            return string.Empty;
        var items = string.Join(
            " · ",
            result.Fits.Take(top).Select(fit => $"{nameOf(fit.TemplateId)} {fit.Percent}%")
        );
        var basis = L.Resolve(
            result.Basis switch
            {
                TenWinFitBasis.AllOwned => new LocalizedTextSet(
                    "has all owned",
                    "含全部持有",
                    null,
                    "has all owned",
                    "has all owned",
                    "보유 전부 포함",
                    "has all owned"
                ),
                TenWinFitBasis.Nearest => new LocalizedTextSet(
                    "closest to mine",
                    "最相近",
                    null,
                    "closest to mine",
                    "closest to mine",
                    "내 카드와 가장 비슷한 빌드",
                    "closest to mine"
                ),
                TenWinFitBasis.HalfOwned => new LocalizedTextSet(
                    "has half owned",
                    "含半数持有",
                    null,
                    "has half owned",
                    "has half owned",
                    "보유 절반 포함",
                    "has half owned"
                ),
                _ => new LocalizedTextSet(
                    "whole hero",
                    "英雄全部",
                    null,
                    "whole hero",
                    "whole hero",
                    "영웅 전체",
                    "whole hero"
                ),
            }
        );
        var label = L.Resolve(
            new LocalizedTextSet(
                "Ten-win fit",
                "十胜契合",
                null,
                "Ten-win fit",
                "Ten-win fit",
                "10승 추천",
                "Ten-win fit"
            )
        );
        return $"{label}: {items} (n={result.SampleCount}, {basis})";
    }
}
