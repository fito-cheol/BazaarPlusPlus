#nullable enable
namespace BazaarPlusPlus.GameInterop.Fonts;

internal static class NativeGameFontSelection
{
    internal const float FallbackRetrySeconds = 30f;

    internal const float NoFallbackRetryWait = 0f;

    // Throttle per-frame or per-tooltip polling because each attempt blocks the main thread
    // on every failed key.
    internal static bool IsFallbackRetryWaiting(float now, float retryAt) => now < retryAt;

    internal static float NextFallbackRetryAt(
        float now,
        bool attempted,
        bool loadedAny,
        float retryAt
    ) =>
        loadedAny ? NoFallbackRetryWait
        : attempted ? now + FallbackRetrySeconds
        : retryAt;

    internal static bool HasCompleteChain(int expectedCount, int loadedCount) =>
        expectedCount > 0 && loadedCount == expectedCount;

    internal static int FindLastIndexWithSource<T>(
        IReadOnlyList<T> candidates,
        Func<T, bool> hasSource
    )
    {
        if (candidates == null)
            throw new ArgumentNullException(nameof(candidates));
        if (hasSource == null)
            throw new ArgumentNullException(nameof(hasSource));

        for (var index = candidates.Count - 1; index >= 0; index--)
            if (hasSource(candidates[index]))
                return index;

        return -1;
    }

    // The Chinese chain stays first and in its own order so Chinese glyphs keep their shape;
    // Korean fonts only answer for characters the Chinese chain lacks. A missing Korean chain
    // leaves the Chinese one as it is.
    internal static T[] AppendOptionalChain<T>(T[] required, T[]? optional)
    {
        if (required == null)
            throw new ArgumentNullException(nameof(required));
        if (optional == null || optional.Length == 0)
            return required;

        var combined = new List<T>(required.Length + optional.Length);
        combined.AddRange(required);
        foreach (var candidate in optional)
            if (candidate != null && !combined.Contains(candidate))
                combined.Add(candidate);
        return combined.ToArray();
    }

    // A panel is isolated when nothing but the fallbacks BPP put there can answer for a
    // missing glyph: no default font, no emoji path and no operating-system fonts.
    internal static bool IsPanelIsolated<T>(
        bool hasDefaultFont,
        IReadOnlyCollection<T>? installedFallbacks,
        IReadOnlyCollection<T> ownedFallbacks,
        bool? emojiSupport,
        int? emojiFallbackCount,
        int? osFallbackCount
    )
        where T : class
    {
        if (ownedFallbacks == null)
            throw new ArgumentNullException(nameof(ownedFallbacks));
        if (
            hasDefaultFont
            || emojiSupport != false
            || emojiFallbackCount != 0
            || osFallbackCount != 0
        )
            return false;

        var installedCount = installedFallbacks?.Count ?? 0;
        if (installedCount != ownedFallbacks.Count)
            return false;
        if (installedFallbacks == null)
            return true;
        foreach (var installed in installedFallbacks)
            if (installed == null || !ownedFallbacks.Contains(installed))
                return false;
        return true;
    }

    internal const int MaxCoverageAttempts = 30;

    internal const float CoverageRetrySeconds = 1f;

    // Game labels are built before the game's font rules load; keep asking while the
    // answer is "not ready yet", but stop after a bounded number of tries.
    internal static bool ShouldRetryCoverage(bool waiting, int attempts) =>
        waiting && attempts < MaxCoverageAttempts;
}
