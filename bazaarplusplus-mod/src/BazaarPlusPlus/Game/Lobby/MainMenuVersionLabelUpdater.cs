#nullable enable
using System.Collections;
using BazaarPlusPlus.GameInterop.Fonts;
using BazaarPlusPlus.Infrastructure;
using UnityEngine;

namespace BazaarPlusPlus.Game.Lobby;

internal static class MainMenuVersionLabelUpdater
{
    // Other mods (BPP_Korean) append Hangul to this game-owned TMP label. In en-US the game
    // gives it no Korean fallback, so attach the CJK chain once; it only answers for glyphs
    // the label's own font lacks.
    private const string HangulSample = "가";

    private static TextMeshProUGUI? _lastLabel;
    private static TextMeshProUGUI? _coverageLabel;

    public static void Refresh(TextMeshProUGUI? versionLabel)
    {
        if (versionLabel == null)
            return;

        _lastLabel = versionLabel;
        var text = MainMenuVersionLabelFormatter.Build(
            Application.version,
            BppPluginVersion.Current,
            MainMenuVersionUpdateState.Current.Status
        );
        versionLabel.text = text;
        EnsureHangulCoverage(versionLabel);
    }

    public static void RefreshCurrent()
    {
        if (_lastLabel == null)
            return;

        Refresh(_lastLabel);
    }

    private static void EnsureHangulCoverage(TextMeshProUGUI label)
    {
        if (_coverageLabel == label)
            return;

        _coverageLabel = label;
        if (TryCover(label, attempts: 1) && label.isActiveAndEnabled)
            label.StartCoroutine(RetryCoverage(label));
    }

    private static IEnumerator RetryCoverage(TextMeshProUGUI label)
    {
        var attempts = 1;
        while (true)
        {
            yield return new WaitForSecondsRealtime(NativeGameFontSelection.CoverageRetrySeconds);
            attempts++;
            if (label == null || !TryCover(label, attempts))
                yield break;
        }
    }

    // Returns true when another try is due.
    private static bool TryCover(TextMeshProUGUI label, int attempts)
    {
        var outcome = NativeGameTypography.EnsureNativeTextCoverage(label, HangulSample);
        var retry = NativeGameFontSelection.ShouldRetryCoverage(
            outcome == NativeGameTypography.Outcome.Waiting,
            attempts
        );
        if (!retry && outcome == NativeGameTypography.Outcome.Waiting && _coverageLabel == label)
            _coverageLabel = null;
        return retry;
    }
}
