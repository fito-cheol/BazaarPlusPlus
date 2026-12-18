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

    public static TenWinFitResult Rank(
        IReadOnlyList<IReadOnlyCollection<Guid>> heroBuilds,
        IEnumerable<Guid> owned,
        IEnumerable<Guid> candidates,
        int minimumSample = MinimumSample
    )
    {
        var builds = heroBuilds.Select(items => new HashSet<Guid>(items)).ToArray();
        var ownedSet = owned.Where(id => id != Guid.Empty).Distinct().ToArray();
        var candidateIds = candidates.Where(id => id != Guid.Empty).Distinct().ToArray();

        var basis = TenWinFitBasis.Hero;
        IReadOnlyList<HashSet<Guid>> sample = builds;
        if (ownedSet.Length > 0)
        {
            var all = builds.Where(b => ownedSet.All(b.Contains)).ToArray();
            var halfNeeded = (ownedSet.Length + 1) / 2;
            var half = builds.Where(b => ownedSet.Count(b.Contains) >= halfNeeded).ToArray();
            if (all.Length >= minimumSample)
                (basis, sample) = (TenWinFitBasis.AllOwned, all);
            else if (half.Length >= minimumSample)
                (basis, sample) = (TenWinFitBasis.HalfOwned, half);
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
