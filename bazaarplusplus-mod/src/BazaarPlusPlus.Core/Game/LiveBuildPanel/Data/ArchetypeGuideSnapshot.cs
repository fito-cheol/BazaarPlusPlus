#nullable enable

using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.LiveBuildPanel.Data;

/// <summary>
/// Projects one archetype guide page onto the Ten-Win Builds panel snapshot. The live run is
/// only used to keep the hero portrait and supporters; live ranked advice is never read here.
/// </summary>
public static class ArchetypeGuideSnapshot
{
    public static string OpenGuideText() =>
        L.Resolve(new LocalizedTextSet("Archetype guide", "流派指南", "流派指南"));

    public static string BackToBuildsText() =>
        L.Resolve(new LocalizedTextSet("Back to ten-win builds", "返回十胜阵容", "返回十勝陣容"));

    public static string GuideTitle() =>
        L.Resolve(new LocalizedTextSet("Archetype Guide", "流派指南", "流派指南"));

    public static string LoadingText() =>
        L.Resolve(
            new LocalizedTextSet("Loading card data…", "正在加载卡牌数据…", "正在載入卡牌資料…")
        );

    public const string PracticeNote =
        "Season 20 snapshot (BazaarHub, 2026-12-16). Practice/review only — live ranked advice stays off.";

    public const string Legend =
        "Gold frame = shared on this axis (pick early) · Silver = build core · Bronze = flex.";

    /// <summary>Live snapshot with the guide toggle label set, for the normal (non-guide) view.</summary>
    public static LiveBuildPanelSnapshot WithGuideButton(LiveBuildPanelSnapshot live) =>
        Copy(
            live,
            guideActive: false,
            rows: null,
            OpenGuideText(),
            live.MatchesGuidance,
            live.RecommendationIndex,
            live.RecommendationCount,
            live.CorpusStatusText,
            live.Hero
        );

    public const string LibraryNote =
        "Ten-win build library, grouped by item tags. Practice/review only — live ranked advice stays off.";

    public const string LibraryLegend =
        "Diamond frame = axis core · Gold = shared on the axis · Match = you have it now. ◀ ▶ browse builds, Next axis switches.";

    public static string NextAxisText() =>
        L.Resolve(new LocalizedTextSet("Next axis", "下一流派", "下一流派"));

    /// <summary>Guide view built from the ten-win library for the current hero.</summary>
    public static LiveBuildPanelSnapshot ApplyLibrary(
        LiveBuildPanelSnapshot live,
        ArchetypeLibraryPage page
    )
    {
        var rows = page
            .Rows.Select(row => new LiveItemBoardRowVm(row.Board, row.Title, string.Empty))
            .ToArray();
        var guidance = string.Join(
            Environment.NewLine,
            new[] { LibraryLegend }.Concat(page.AxisLines)
        );
        return Copy(
            live,
            true,
            rows,
            BackToBuildsText(),
            guidance,
            page.BuildIndex,
            page.BuildCount,
            LibraryNote,
            live.Hero,
            page.OwnedHighlights,
            libraryActive: true
        );
    }

    public static LiveBuildPanelSnapshot Apply(
        LiveBuildPanelSnapshot live,
        IReadOnlyList<ArchetypeGuidePage>? pages,
        int pageIndex
    )
    {
        if (pages == null || pages.Count == 0)
            return Copy(
                live,
                true,
                EmptyRows(),
                BackToBuildsText(),
                LoadingText(),
                0,
                0,
                PracticeNote,
                live.Hero
            );

        var index = ((pageIndex % pages.Count) + pages.Count) % pages.Count;
        var page = pages[index];
        var rows = page
            .Rows.Select(row => new LiveItemBoardRowVm(
                row.Board,
                row.Title,
                row.Items.Count == 0 ? string.Empty : "No card data"
            ))
            .ToArray();
        return Copy(
            live,
            true,
            rows,
            BackToBuildsText(),
            Guidance(page),
            index,
            pages.Count,
            PracticeNote,
            page.Hero
        );
    }

    public static string Guidance(ArchetypeGuidePage page)
    {
        var lines = new List<string>
        {
            $"{ArchetypeGuideCatalog.HeroLabel(page.Hero)} — {page.Archetype} axis",
            Legend,
        };
        if (page.SharedItems.Count > 0)
            lines.Add("Shared: " + string.Join(", ", page.SharedItems));
        var heroShared = ArchetypeGuideCatalog.HeroSharedItems(page.Hero);
        if (heroShared.Count > 0)
            lines.Add("Hero-wide shared: " + string.Join(", ", heroShared.Take(6)));
        if (page.MissingItems.Count > 0)
            lines.Add("No card art: " + string.Join(", ", page.MissingItems));
        return string.Join("\n", lines);
    }

    private static LiveItemBoardRowVm[] EmptyRows() =>
        ArchetypeGuidePages
            .RowIds.Select(id => new LiveItemBoardRowVm(
                new Core.Cards.ItemBoards.BppItemBoard(
                    id,
                    Core.Cards.ItemBoards.BppItemBoardType.Reference,
                    Array.Empty<Core.Cards.ItemBoards.BppItemBoardCard>(),
                    $"guide:loading:{id}"
                ),
                string.Empty,
                string.Empty
            ))
            .ToArray();

    private static LiveBuildPanelSnapshot Copy(
        LiveBuildPanelSnapshot live,
        bool guideActive,
        IReadOnlyList<LiveItemBoardRowVm>? rows,
        string guideButtonText,
        string guidance,
        int index,
        int count,
        string corpusStatus,
        Core.Cards.CardHero? hero,
        IReadOnlyCollection<Guid>? highlights = null,
        bool libraryActive = false
    ) =>
        new()
        {
            Hero = hero,
            FinalBuild = live.FinalBuild,
            Shop = live.Shop,
            Board = live.Board,
            Stash = live.Stash,
            CandidateTemplateIds = guideActive
                ? highlights ?? Array.Empty<Guid>()
                : live.CandidateTemplateIds,
            LibraryGuideActive = libraryActive,
            HiddenCandidateCount = guideActive ? 0 : live.HiddenCandidateCount,
            IncludeTiny = live.IncludeTiny,
            MatchesState = guideActive ? LiveBuildMatchesState.NoRecommendation : live.MatchesState,
            MatchesGuidance = guidance,
            Recommendation = guideActive ? null : live.Recommendation,
            Metrics = guideActive ? Array.Empty<LiveBuildMetric>() : live.Metrics,
            RecommendationIndex = index,
            RecommendationCount = count,
            FinalBuildRefreshButtonText = live.FinalBuildRefreshButtonText,
            FinalBuildRefreshButtonEnabled = live.FinalBuildRefreshButtonEnabled,
            CorpusStatusText = corpusStatus,
            CorpusStatusTooltip = guideActive ? string.Empty : live.CorpusStatusTooltip,
            CorpusStatusSeverity = guideActive ? default : live.CorpusStatusSeverity,
            CorpusState = guideActive ? default : live.CorpusState,
            CorpusFreshnessText = guideActive ? string.Empty : live.CorpusFreshnessText,
            CorpusFreshnessSeverity = guideActive ? default : live.CorpusFreshnessSeverity,
            Supporters = live.Supporters,
            GuideActive = guideActive,
            GuideButtonText = guideButtonText,
            GuideRows = rows,
        };
}
