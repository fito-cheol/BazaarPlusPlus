#nullable enable
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Cards.LiveCards;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Game.LiveBuildPanel.Recommendations;

namespace BazaarPlusPlus.Game.ChoiceGuide;

public enum ChoiceGuideActionKind
{
    BuyShopItem,
    Hold,
    Reroll,
}

public enum ChoiceGuideConfidence
{
    Unknown,
    Low,
    Medium,
    High,
}

/// <summary>
/// Run basics read from BPP's internal run snapshot probe. No account IDs or display names.
/// </summary>
public sealed class ChoiceGuideRunBasics
{
    public int? Day { get; init; }
    public int? Hour { get; init; }
    public int? Victories { get; init; }
    public int? Losses { get; init; }
    public string? GameMode { get; init; }
    public int? MaxHealth { get; init; }
    public int? Prestige { get; init; }
    public int? Level { get; init; }
    public int? Income { get; init; }
    public int? Gold { get; init; }

    internal static ChoiceGuideRunBasics? FromProbe(IRunSnapshotProbe? probe)
    {
        if (probe == null)
            return null;
        var hasBasics = probe.TryGetRunBasics(out var basics);
        var hasStats = probe.TryGetPlayerStats(out var stats);
        if (!hasBasics && !hasStats)
            return null;
        return new ChoiceGuideRunBasics
        {
            Day = hasBasics ? basics.Day : null,
            Hour = hasBasics ? basics.Hour : null,
            Victories = hasBasics ? basics.Victories : null,
            Losses = hasBasics ? basics.Losses : null,
            GameMode = hasBasics ? basics.GameMode : null,
            MaxHealth = hasStats ? stats.MaxHealth : null,
            Prestige = hasStats ? stats.Prestige : null,
            Level = hasStats ? stats.Level : null,
            Income = hasStats ? stats.Income : null,
            Gold = hasStats ? stats.Gold : null,
        };
    }
}

/// <summary>
/// Supplies choice-guide input from the host's internal data collection at click time.
/// Implementations must not use screenshots, image recognition, or panel-render capture.
/// </summary>
public interface IChoiceGuideInputProvider
{
    ChoiceGuideInput? TryGetInput();
}

/// <summary>
/// Replay/training estimate input. Template IDs only: no account IDs, display names, or
/// instance IDs are carried into the choice guide.
/// </summary>
public sealed class ChoiceGuideInput
{
    public ChoiceGuideInput(
        CardHero? hero,
        IReadOnlyCollection<Guid>? boardTemplateIds,
        IReadOnlyCollection<Guid>? stashTemplateIds,
        IReadOnlyCollection<Guid>? shopTemplateIds,
        IReadOnlyList<BuildRecommendation>? recommendations,
        ChoiceGuideRunBasics? runBasics = null
    )
    {
        Hero = hero;
        BoardTemplateIds = Normalize(boardTemplateIds);
        StashTemplateIds = Normalize(stashTemplateIds);
        ShopTemplateIds = Normalize(shopTemplateIds);
        Recommendations = recommendations ?? Array.Empty<BuildRecommendation>();
        RunBasics = runBasics;
    }

    public CardHero? Hero { get; }

    public IReadOnlyList<Guid> BoardTemplateIds { get; }

    public IReadOnlyList<Guid> StashTemplateIds { get; }

    public IReadOnlyList<Guid> ShopTemplateIds { get; }

    public IReadOnlyList<BuildRecommendation> Recommendations { get; }

    public ChoiceGuideRunBasics? RunBasics { get; }

    /// <summary>
    /// Builds input directly from BPP's internal live-card state and recommendation
    /// repository. Candidate template IDs are the current board + stash + shop, so no
    /// manual panel candidate selection or panel opening is required.
    /// </summary>
    public static ChoiceGuideInput? FromLiveState(
        LiveCardSnapshotSet live,
        BuildRecommendationRepository recommendations,
        IRunSnapshotProbe? runSnapshot = null
    )
    {
        if (live == null)
            throw new ArgumentNullException(nameof(live));
        if (recommendations == null)
            throw new ArgumentNullException(nameof(recommendations));
        if (live.Hero == null)
            return null;

        var board = TemplateIds(live.BoardItems);
        var stash = TemplateIds(live.StashItems);
        var shop = TemplateIds(live.ShopItems);
        var candidates = board.Concat(stash).Concat(shop).Distinct().ToArray();
        var matches = recommendations.FindRecommendations(
            live.Hero.Value.ToString(),
            candidates,
            BuildLiveState.From(board, stash, shop),
            includeTiny: true
        );
        return new ChoiceGuideInput(
            live.Hero,
            board,
            stash,
            shop,
            matches,
            ChoiceGuideRunBasics.FromProbe(runSnapshot)
        );
    }

    private static Guid[] TemplateIds(IReadOnlyList<LiveCardSnapshot> cards) =>
        cards.Select(card => card.TemplateId).Where(id => id != Guid.Empty).Distinct().ToArray();

    private static IReadOnlyList<Guid> Normalize(IReadOnlyCollection<Guid>? ids) =>
        ids == null ? Array.Empty<Guid>() : ids.Where(id => id != Guid.Empty).Distinct().ToArray();
}

public sealed class ChoiceGuideActionEstimate
{
    public ChoiceGuideActionEstimate(
        ChoiceGuideActionKind kind,
        Guid? templateId,
        double? estimatedTenWinRatePercent,
        double? deltaVsBaselinePercentagePoints,
        int sampleCompletedRuns,
        ChoiceGuideConfidence confidence,
        IReadOnlyList<string> rationaleCodes
    )
    {
        Kind = kind;
        TemplateId = templateId;
        EstimatedTenWinRatePercent = estimatedTenWinRatePercent;
        DeltaVsBaselinePercentagePoints = deltaVsBaselinePercentagePoints;
        SampleCompletedRuns = sampleCompletedRuns;
        Confidence = confidence;
        RationaleCodes = rationaleCodes;
    }

    public ChoiceGuideActionKind Kind { get; }

    public Guid? TemplateId { get; }

    /// <summary>
    /// Corpus ten-win rate estimate, in percent. This is not a calibrated next-PvP win
    /// probability and must not be presented as one.
    /// </summary>
    public double? EstimatedTenWinRatePercent { get; }

    public double? DeltaVsBaselinePercentagePoints { get; }

    public int SampleCompletedRuns { get; }

    public ChoiceGuideConfidence Confidence { get; }

    public IReadOnlyList<string> RationaleCodes { get; }
}

public sealed class ChoiceGuideResult
{
    public ChoiceGuideResult(
        ChoiceGuideInput input,
        IReadOnlyList<ChoiceGuideActionEstimate> actions
    )
    {
        Input = input;
        Actions = actions;
    }

    public ChoiceGuideInput Input { get; }

    public IReadOnlyList<ChoiceGuideActionEstimate> Actions { get; }

    /// <summary>Prototype is for replay/training review; live ranked advice stays off.</summary>
    public bool LiveRankedAdviceEnabled => false;

    public string Mode => "replay_training_estimate";
}

/// <summary>
/// First choice-guide prototype. Percentages come only from the ten-win corpus fields on
/// <see cref="BuildRecommendation"/> (TenWinRateBps, or TenWinRunCount/CompletedRunCount).
/// Missing corpus data stays unknown instead of being invented.
/// </summary>
public static class ChoiceGuideEvaluator
{
    public static ChoiceGuideResult Evaluate(ChoiceGuideInput input)
    {
        if (input == null)
            throw new ArgumentNullException(nameof(input));

        var recommendations = input.Recommendations.Where(rec => rec != null).ToArray();
        var baseline = Estimate(recommendations);
        var owned = new HashSet<Guid>(input.BoardTemplateIds.Concat(input.StashTemplateIds));
        var actions = new List<ChoiceGuideActionEstimate>();

        foreach (var templateId in input.ShopTemplateIds)
        {
            if (owned.Contains(templateId))
                continue;

            var containing = recommendations
                .Where(rec => rec.Board.Cards.Any(card => card.TemplateId == templateId))
                .ToArray();
            if (containing.Length == 0)
                continue;

            var estimate = Estimate(containing);
            actions.Add(
                new ChoiceGuideActionEstimate(
                    ChoiceGuideActionKind.BuyShopItem,
                    templateId,
                    estimate.Percent,
                    Delta(estimate.Percent, baseline.Percent),
                    estimate.SampleCompletedRuns,
                    ConfidenceFor(estimate),
                    estimate.Percent.HasValue
                        ? new[]
                        {
                            "in_recommended_final_build",
                            "not_already_owned",
                            "corpus_ten_win_rate",
                        }
                        : new[]
                        {
                            "in_recommended_final_build",
                            "not_already_owned",
                            "missing_corpus_rate",
                        }
                )
            );
        }

        actions.Add(
            new ChoiceGuideActionEstimate(
                ChoiceGuideActionKind.Hold,
                null,
                baseline.Percent,
                baseline.Percent.HasValue ? 0d : null,
                baseline.SampleCompletedRuns,
                ConfidenceFor(baseline),
                baseline.Percent.HasValue
                    ? new[] { "baseline_all_recommendations", "corpus_ten_win_rate" }
                    : new[] { "baseline_all_recommendations", "missing_corpus_rate" }
            )
        );

        actions.Add(
            new ChoiceGuideActionEstimate(
                ChoiceGuideActionKind.Reroll,
                null,
                null,
                null,
                0,
                ChoiceGuideConfidence.Unknown,
                new[] { "reroll_no_evidence" }
            )
        );

        var ranked = actions
            .OrderByDescending(action => action.EstimatedTenWinRatePercent.HasValue)
            .ThenByDescending(action => action.EstimatedTenWinRatePercent ?? double.MinValue)
            .ThenByDescending(action => action.DeltaVsBaselinePercentagePoints ?? double.MinValue)
            .ThenByDescending(action => action.SampleCompletedRuns)
            .ThenBy(action => action.Kind)
            .ToArray();

        return new ChoiceGuideResult(input, ranked);
    }

    private readonly struct CorpusEstimate
    {
        public CorpusEstimate(double? percent, int sampleCompletedRuns)
        {
            Percent = percent;
            SampleCompletedRuns = sampleCompletedRuns;
        }

        public double? Percent { get; }

        public int SampleCompletedRuns { get; }
    }

    private static CorpusEstimate Estimate(IReadOnlyList<BuildRecommendation> recommendations)
    {
        var weightedPercentSum = 0d;
        var weight = 0;
        var sample = 0;

        foreach (var recommendation in recommendations)
        {
            var completed = Math.Max(0, recommendation.CompletedRunCount);
            sample += completed;

            double? percent = null;
            if (recommendation.TenWinRateBps.HasValue)
            {
                percent = Math.Clamp(recommendation.TenWinRateBps.Value / 100d, 0d, 100d);
            }
            else if (completed > 0 && recommendation.TenWinRunCount >= 0)
            {
                percent = Math.Clamp(recommendation.TenWinRunCount * 100d / completed, 0d, 100d);
            }

            if (!percent.HasValue)
                continue;

            // Weight by completed runs when known; a rate without a sample still counts once
            // but keeps low confidence through SampleCompletedRuns.
            var recWeight = completed > 0 ? completed : 1;
            weightedPercentSum += percent.Value * recWeight;
            weight += recWeight;
        }

        return weight == 0
            ? new CorpusEstimate(null, sample)
            : new CorpusEstimate(weightedPercentSum / weight, sample);
    }

    private static double? Delta(double? percent, double? baselinePercent) =>
        percent.HasValue && baselinePercent.HasValue ? percent.Value - baselinePercent.Value : null;

    private static ChoiceGuideConfidence ConfidenceFor(CorpusEstimate estimate)
    {
        if (!estimate.Percent.HasValue)
            return ChoiceGuideConfidence.Unknown;
        if (estimate.SampleCompletedRuns >= 200)
            return ChoiceGuideConfidence.High;
        if (estimate.SampleCompletedRuns >= 50)
            return ChoiceGuideConfidence.Medium;
        return ChoiceGuideConfidence.Low;
    }
}
