#nullable enable

using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Cards.ItemBoards;
using BazaarPlusPlus.Game.LiveBuildPanel.Recommendations;
using BazaarPlusPlus.Game.Supporters;

namespace BazaarPlusPlus.Game.LiveBuildPanel.Data;

public sealed class LiveBuildPanelSnapshot
{
    public CardHero? Hero { get; init; }

    public BppItemBoard FinalBuild { get; init; } = BppItemBoard.Empty;

    public BppItemBoard Shop { get; init; } = BppItemBoard.Empty;

    public BppItemBoard Board { get; init; } = BppItemBoard.Empty;

    public BppItemBoard Stash { get; init; } = BppItemBoard.Empty;

    public IReadOnlyCollection<Guid> CandidateTemplateIds { get; init; } = Array.Empty<Guid>();

    public bool IncludeTiny { get; init; } = true;

    public LiveBuildMatchesState MatchesState { get; init; }

    public string MatchesGuidance { get; init; } = string.Empty;

    public BuildRecommendation? Recommendation { get; init; }

    public IReadOnlyList<LiveBuildMetric> Metrics { get; init; } = Array.Empty<LiveBuildMetric>();

    public int RecommendationIndex { get; init; }

    public int RecommendationCount { get; init; }

    public string PagerText =>
        RecommendationCount > 0 ? $"{RecommendationIndex + 1} / {RecommendationCount}" : "0 / 0";

    public bool CanBrowse => RecommendationCount > 1;

    public string FinalBuildRefreshButtonText { get; init; } = string.Empty;

    public bool FinalBuildRefreshButtonEnabled { get; init; } = true;

    public string CorpusStatusText { get; init; } = string.Empty;

    public string CorpusStatusTooltip { get; init; } = string.Empty;

    public LiveBuildRefreshSeverity CorpusStatusSeverity { get; init; }

    public LiveBuildCorpusState CorpusState { get; init; }

    public string CorpusFreshnessText { get; init; } = string.Empty;

    public LiveBuildRefreshSeverity CorpusFreshnessSeverity { get; init; }

    public IReadOnlyList<string> CorpusDetailLines =>
        new[] { CorpusStatusText, CorpusFreshnessText, CorpusStatusTooltip }
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToArray();

    public IReadOnlyList<BPPSupporterSample> Supporters { get; init; } =
        Array.Empty<BPPSupporterSample>();

    /// <summary>Shop items ranked by how often ten-win builds like the current board hold them.</summary>
    public string ShopFitText { get; set; } = string.Empty;

    /// <summary>Ten-win layout for the top shop card; shown in the final-build row when set.</summary>
    public BppItemBoard? PlacementBoard { get; set; }

    public string PlacementTitle { get; set; } = string.Empty;

    public string PlacementStatus { get; set; } = string.Empty;

    public bool HasActiveRun => Hero != null;

    /// <summary>True while the panel shows the static archetype guide instead of live rows.</summary>
    public bool GuideActive { get; init; }

    /// <summary>Selected candidates kept across reopening that are not on screen right now.</summary>
    public int HiddenCandidateCount { get; init; }

    public string HiddenCandidateText =>
        HiddenCandidateCount > 0
            ? $" · {HiddenCandidateCount} selected item(s) not on screen are still selected"
            : string.Empty;

    /// <summary>True when the guide is built from the ten-win library (Next axis is shown).</summary>
    public bool LibraryGuideActive { get; init; }

    /// <summary>Label of the sidebar button that switches between ten-win builds and the guide.</summary>
    public string GuideButtonText { get; init; } = string.Empty;

    /// <summary>Guide rows; when set they replace the live rows in the same four board slots.</summary>
    public IReadOnlyList<LiveItemBoardRowVm>? GuideRows { get; init; }

    public LiveItemBoardRowVm[] Rows => GuideRows?.ToArray() ?? LiveRows;

    private LiveItemBoardRowVm[] LiveRows =>
        [
            PlacementBoard is { } placement
                ? new LiveItemBoardRowVm(
                    new BppItemBoard(
                        FinalBuild.Id,
                        placement.Type,
                        placement.Cards,
                        "placement:" + placement.Signature
                    ),
                    PlacementTitle,
                    string.Empty
                )
                : new LiveItemBoardRowVm(FinalBuild, LiveBuildPanelText.FinalBuildRow(), string.Empty),
            new LiveItemBoardRowVm(
                Shop,
                LiveBuildPanelText.ShopRow(),
                HasActiveRun ? LiveBuildPanelText.EmptyShop() : string.Empty
            ),
            new LiveItemBoardRowVm(
                Stash,
                LiveBuildPanelText.StashRow(),
                HasActiveRun ? LiveBuildPanelText.EmptyStash() : string.Empty
            ),
            new LiveItemBoardRowVm(
                Board,
                LiveBuildPanelText.BoardRow(),
                HasActiveRun ? LiveBuildPanelText.EmptyBoard() : string.Empty
            ),
        ];
}
