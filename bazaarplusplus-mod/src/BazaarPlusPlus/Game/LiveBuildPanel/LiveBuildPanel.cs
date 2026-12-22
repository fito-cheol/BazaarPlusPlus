#nullable enable

using BazaarGameShared.Domain.Cards;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Cards.ItemBoards;
using BazaarPlusPlus.Core.Cards.LiveCards;
using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.Game.Input;
using BazaarPlusPlus.Game.LiveBuildPanel.Data;
using BazaarPlusPlus.Game.LiveBuildPanel.Preview;
using BazaarPlusPlus.Game.LiveBuildPanel.Recommendations;
using BazaarPlusPlus.Game.LiveBuildPanel.Ui;
using BazaarPlusPlus.Game.OverlayPanels;
using BazaarPlusPlus.Game.Supporters;
using BazaarPlusPlus.GameInterop.Cards;
using BazaarPlusPlus.GameInterop.LiveCards;
using BazaarPlusPlus.GameInterop.StaticCards;
using BazaarPlusPlus.GameInterop.TagTypography;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using UnityEngine;
using UnityEngine.InputSystem;

namespace BazaarPlusPlus.Game.LiveBuildPanel;

internal sealed class LiveBuildPanel : MonoBehaviour
{
    private const string OverlayPanelId = "LiveBuildPanel";

    private static LiveBuildPanel? _instance;
    private LiveBuildPanelState? _state;
    private LiveBuildPreviewRenderer? _previewRenderer;
    private LiveBuildPanelView? _view;
    private IOverlayPanelHandle? _overlayHandle;
    private Func<string?> _runId = () => null;
    private string? _guideRunKey;
    private bool _guideActive;
    private int _guidePage;
    private IReadOnlyList<ArchetypeGuidePage>? _guidePages;
    private Task? _guideLoad;
    private BuildRecommendationRepository? _recommendations;
    private IReadOnlyList<LibraryAxis>? _libraryAxes;
    private string? _libraryKey;
    private string? _libraryHero;
    private int _axisIndex;
    private int _buildIndex;
    private readonly Dictionary<Guid, IReadOnlyCollection<string>> _tagCache = new();

    public static bool IsVisible => _instance?._state?.IsVisible == true;

    internal static void OpenFromDockButton() => _instance?._overlayHandle?.RequestOpen();

    private void Awake()
    {
        _instance = this;
    }

    internal void Initialize(
        BuildRecommendationRepository recommendations,
        DesktopOverlayPanels overlayHost,
        Func<string?>? runId = null
    )
    {
        _runId = runId ?? (() => null);
        if (_state != null)
            return;

        _recommendations = recommendations;

        _state = new LiveBuildPanelState(
            recommendations ?? throw new ArgumentNullException(nameof(recommendations)),
            () => DateTimeOffset.UtcNow,
            DesktopCardFacets.TheDragonsDisplayName
        );
        AttachToOverlayHost(overlayHost);
        _state.BeginCorpusLoad();
    }

    internal void AttachToOverlayHost(DesktopOverlayPanels overlayHost)
    {
        if (_overlayHandle != null)
            return;

        _overlayHandle = overlayHost.Register(
            new OverlayPanelRegistration(
                OverlayPanelId,
                onOpen: () =>
                {
                    Open();
                    return true;
                },
                onClose: _ => Close(),
                tick: Tick
            ),
            BppHotkeyActionId.ToggleLiveBuildPanel
        );
    }

    private void OnDestroy()
    {
        if (ReferenceEquals(_instance, this))
            _instance = null;

        _state?.Destroy();
        _overlayHandle?.Dispose();
        _overlayHandle = null;
        _previewRenderer?.Dispose();
        _view?.Dispose();
        _view = null;
    }

    private void Tick(float dt, bool isVisible)
    {
        if (!isVisible)
            return;

        _view?.Tick();
        var mouse = Mouse.current;
        _previewRenderer?.Tick(
            mouse?.position.ReadValue(),
            mouse?.leftButton.wasPressedThisFrame == true
        );
    }

    private void Open()
    {
        if (_state == null)
            return;

        EnsureView();
        var outcome = LiveCardSnapshotRead.Read(
            LiveCardSnapshotReader.Walk,
            new BppLogEvent(
                BppLogFeatureScope.LiveBuildPanel,
                "live_build_panel.live_snapshot.degraded",
                storm: ["section", "reason_code"]
            ),
            LiveCardSnapshotLogValues.SnakeCase
        );
        var runId = _runId();
        // The guide keeps its axis/build position across reopening, but not into another run.
        var guideRunKey = outcome.Snapshot.Hero + "|" + runId;
        if (_guideRunKey != null && _guideRunKey != guideRunKey)
        {
            _axisIndex = _buildIndex = _guidePage = 0;
            _libraryKey = null;
        }
        _guideRunKey = guideRunKey;
        _state.Open(
            outcome.Snapshot,
            BPPSupporters.SampleMany(LiveBuildPanelState.SupporterAttributionCount),
            runId
        );
        RefreshViewAndPreview();
        _view?.SetVisible(true);
    }

    private void Close()
    {
        if (_state?.Close() != true)
            return;

        _previewRenderer?.Hide();
        _view?.SetVisible(false);
    }

    private void EnsureView()
    {
        if (_view != null)
        {
            _view.EnsureCreated();
            return;
        }

        _view = new LiveBuildPanelView(
            transform,
            () => _overlayHandle?.RequestClose(),
            PreviousRecommendation,
            NextRecommendation,
            TryRefreshFinalBuilds,
            ToggleIncludeTiny,
            CopyBuild,
            ToggleGuide,
            NextAxis
        );
        _view.RowBoundsChanged += OnRowBoundsChanged;
        _previewRenderer = new LiveBuildPreviewRenderer(
            transform,
            _view,
            OnCandidateToggleRequested
        );
        _view.EnsureCreated();
    }

    private void OnRowBoundsChanged(BppItemBoardId id, Rect bounds)
    {
        _previewRenderer?.SetBounds(id, bounds);
    }

    private void OnCandidateToggleRequested(Guid templateId)
    {
        if (_state?.ToggleCandidate(templateId) == true)
            RefreshViewAndPreview();
    }

    private void PreviousRecommendation()
    {
        if (_guideActive)
        {
            _buildIndex--;
            _guidePage--;
            RefreshViewAndPreview();
            return;
        }
        if (_state?.Previous() == true)
            RefreshViewAndPreview();
    }

    private void ToggleIncludeTiny()
    {
        if (_state?.ToggleIncludeTiny() == true)
            RefreshViewAndPreview();
    }

    private void NextRecommendation()
    {
        if (_guideActive)
        {
            _buildIndex++;
            _guidePage++;
            RefreshViewAndPreview();
            return;
        }
        if (_state?.Next() == true)
            RefreshViewAndPreview();
    }

    private void NextAxis()
    {
        if (!_guideActive)
            return;
        _axisIndex++;
        _buildIndex = 0;
        RefreshViewAndPreview();
    }

    // Classifies the hero's ten-win library into tag axes, re-ranked whenever the current
    // shop/stash/board changes. Null while the library is not loaded or has no builds.
    private IReadOnlyList<LibraryAxis>? LibraryAxes(
        LiveBuildPanelSnapshot live,
        IReadOnlyCollection<Guid> liveIds
    )
    {
        var hero = live.Hero?.ToString();
        var key =
            hero + "|" + string.Join(",", liveIds.OrderBy(id => id).Select(id => id.ToString("N")));
        if (key == _libraryKey && _libraryAxes != null)
            return _libraryAxes;

        var library = _recommendations?.HeroLibrary(hero);
        if (library == null || library.Count == 0)
            return null;

        try
        {
            var builds = library
                .Select(build => new LibraryBuild(
                    build.BuildId,
                    build
                        .Layout.Select(item => item.TemplateId)
                        .Where(id => id != Guid.Empty)
                        .ToArray(),
                    build.Stats.CompletedRunCount,
                    build.Stats.TenWinRunCount,
                    build.Stats.TenWinRateBps,
                    build
                ))
                .ToArray();
            _libraryAxes = ArchetypeLibraryGuide.Classify(builds, TagsOf, liveIds);
        }
        catch (Exception error)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.LiveBuildPanel,
                    "live_build_panel.guide.library_failed"
                ),
                error
            );
            _libraryAxes = null;
        }
        _libraryKey = key;
        if (_libraryHero != hero)
        {
            _libraryHero = hero;
            _axisIndex = 0;
            _buildIndex = 0;
        }
        return _libraryAxes is { Count: > 0 } ? _libraryAxes : null;
    }

    // Item type tags (Relic, Weapon, Instrument, ...) and mechanic tags (Burn, Slow, Crit, ...)
    // from the game's card template, through the collection panel's existing facet readers.
    private IReadOnlyCollection<string> TagsOf(Guid templateId)
    {
        if (_tagCache.TryGetValue(templateId, out var cached))
            return cached;
        IReadOnlyCollection<string> tags = Array.Empty<string>();
        try
        {
            if (
                BppStaticDataAccess.GetCardTemplate(
                    BppStaticDataAccess.TryGetReadyManagerObject(),
                    templateId
                ) is
                { } template
            )
                tags = DesktopCardFacets
                    .Tag.ToFacetSet(template.Tags)
                    .Select(tag => tag.ToString())
                    .Concat(
                        DesktopCardFacets
                            .HiddenTag.ToFacetSet(
                                CollectionPanel.Data.CollectionDerivedKeywordFacts.ProjectHiddenTags(
                                    template
                                )
                            )
                            .Select(tag => tag.ToString())
                    )
                    .ToArray();
        }
        catch
        {
            // Untagged items simply do not vote for an axis.
        }
        _tagCache[templateId] = tags;
        return tags;
    }

    private void ToggleGuide()
    {
        if (_state?.IsVisible != true)
            return;
        _guideActive = !_guideActive;
        if (_guideActive && _guidePages == null && _guideLoad == null)
            _guideLoad = LoadGuideAsync(_state.BuildSnapshot().Hero);
        RefreshViewAndPreview();
    }

    // Awaited on Unity's synchronization context; only the card-map read runs off-thread.
    private async Task LoadGuideAsync(Core.Cards.CardHero? hero)
    {
        try
        {
            var source = BppStaticDataAccess.TryGetReadyManagerObject();
            var map =
                source == null
                    ? null
                    : await Task.Run(() => BppStaticDataAccess.LoadCardMap(source));
            var index = GuideCardIndex(map);
            _guidePages = ArchetypeGuidePages.Build(
                hero,
                name => index.TryGetValue(name.Trim(), out var card) ? card : null
            );
            _guidePage = 0;
        }
        catch (Exception error)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.LiveBuildPanel,
                    "live_build_panel.guide.load_failed"
                ),
                error
            );
            _guidePages = ArchetypeGuidePages.Build(hero, _ => null);
        }
        finally
        {
            _guideLoad = null;
        }
        if (_guideActive)
            RefreshViewAndPreview();
    }

    private static Dictionary<string, ArchetypeGuideCard> GuideCardIndex(
        Dictionary<Guid, ITCard>? map
    )
    {
        var index = new Dictionary<string, ArchetypeGuideCard>(StringComparer.OrdinalIgnoreCase);
        if (map == null)
            return index;
        foreach (var pair in map)
        {
            if (pair.Value is not TCardBase template || template.Type != ECardType.Item)
                continue;
            var size = DesktopCardFacets.Size.TryToFacet(template.Size, out var facet)
                ? facet
                : Core.Cards.CardSize.Small;
            var card = new ArchetypeGuideCard(pair.Key, size);
            foreach (
                var name in new[] { template.Localization?.Title?.Text, template.InternalName }
            )
                if (!string.IsNullOrWhiteSpace(name) && !index.ContainsKey(name!.Trim()))
                    index[name.Trim()] = card;
        }
        return index;
    }

    private void CopyBuild()
    {
        if (_state?.IsVisible != true)
            return;

        var markdown = LiveBuildPanelText.BuildMarkdown(
            _state.BuildSnapshot(),
            DesktopCardFacets.TheDragonsDisplayName,
            TenWinBuildItemReader.Read,
            NativeTagTypography.IconLabel
        );
        if (markdown == null)
            return;

        GUIUtility.systemCopyBuffer = markdown;
        _view?.ShowCopied();
    }

    private void TryRefreshFinalBuilds()
    {
        if (_state == null)
            return;

        var request = _state.BeginRefresh();
        if (request == LiveBuildRefreshRequest.Ignore)
            return;

        RefreshStatusView();
        _ = RefreshFinalBuildsAsync(_state, request, Guid.NewGuid());
    }

    // Awaited on Unity's synchronization context, so CompleteRefresh runs on the main thread as
    // LiveBuildPanelState requires.
    private async Task RefreshFinalBuildsAsync(
        LiveBuildPanelState state,
        LiveBuildRefreshRequest request,
        Guid logRequestId
    )
    {
        var result = await state.FetchRefreshAsync(request);
        switch (state.CompleteRefresh(result, logRequestId))
        {
            case LiveBuildRefreshEffect.Recommendations:
                RefreshViewAndPreview();
                break;
            case LiveBuildRefreshEffect.Status:
                RefreshStatusView();
                break;
        }
    }

    private void RefreshStatusView()
    {
        if (_state?.IsVisible != true)
            return;

        _view?.Refresh(PanelSnapshot(_state));
    }

    private LiveBuildPanelSnapshot PanelSnapshot(LiveBuildPanelState state)
    {
        var live = state.BuildSnapshot();
        if (!_guideActive)
            return WithShopFit(ArchetypeGuideSnapshot.WithGuideButton(live));

        var liveIds = live
            .Shop.Cards.Concat(live.Board.Cards)
            .Concat(live.Stash.Cards)
            .Select(card => card.TemplateId)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();
        var axes = LibraryAxes(live, liveIds);
        if (axes != null && _recommendations != null)
        {
            var page = ArchetypeLibraryPages.Build(
                axes,
                _axisIndex,
                _buildIndex,
                build => _recommendations.ProjectLibraryBoard((TenWinBuild)build.Source!),
                liveIds
            );
            _axisIndex = page.AxisIndex;
            _buildIndex = page.BuildIndex;
            return ArchetypeGuideSnapshot.ApplyLibrary(live, page);
        }
        return ArchetypeGuideSnapshot.Apply(live, _guidePages, _guidePage);
    }

    // Ten-win fit of each shop item given the current board + stash (statistics, no learning).
    private LiveBuildPanelSnapshot WithShopFit(LiveBuildPanelSnapshot snapshot)
    {
        var library = _recommendations?.HeroLibrary(snapshot.Hero?.ToString());
        if (library == null || library.Count == 0 || snapshot.Shop.Cards.Count == 0)
            return snapshot;
        try
        {
            var result = TenWinFitAdvisor.Rank(
                library.Select(build => build.TemplateIdSet).ToArray(),
                snapshot.Board.Cards.Concat(snapshot.Stash.Cards).Select(card => card.TemplateId),
                snapshot.Shop.Cards.Select(card => card.TemplateId)
            );
            snapshot.ShopFitText = TenWinFitAdvisor.Describe(result, ItemName);
            if (result.Fits.Count > 0 && result.Fits[0].MatchCount > 0)
            {
                var placement = TenWinPlacementAdvisor.Recommend(
                    library,
                    snapshot.Board.Cards.Concat(snapshot.Stash.Cards).Select(card => card.TemplateId),
                    result.Fits[0].TemplateId,
                    BoardSlots(snapshot.Board),
                    ShopFitBadges.UnlockedBoardSockets()
                );
                if (placement != null && _recommendations != null)
                {
                    snapshot.PlacementBoard = _recommendations.ProjectPlacementBoard(
                        placement.Build,
                        placement.Cards.Select(card => (card.TemplateId, card.Slot)).ToArray()
                    );
                    snapshot.PlacementTitle = TenWinPlacementAdvisor.Title(placement);
                    snapshot.PlacementStatus = TenWinPlacementAdvisor.Status(placement, ItemName);
                }
            }
        }
        catch (Exception error)
        {
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.LiveBuildPanel,
                    "live_build_panel.shop_fit.failed"
                ),
                error
            );
        }
        return snapshot;
    }

    // Template → current 0-based board slot, from the live board's socket positions.
    private static Dictionary<Guid, IReadOnlyCollection<int>> BoardSlots(
        Core.Cards.ItemBoards.BppItemBoard board
    ) =>
        board
            .Cards.Where(card => card.SourceSocketId != null)
            .GroupBy(card => card.TemplateId)
            .ToDictionary(
                group => group.Key,
                group =>
                    (IReadOnlyCollection<int>)group.Select(card => card.SourceSocketId!.Value).ToArray()
            );

    internal static string ItemName(Guid templateId)
    {
        try
        {
            if (
                BppStaticDataAccess.GetCardTemplate(
                    BppStaticDataAccess.TryGetReadyManagerObject(),
                    templateId
                ) is
                { } template
            )
                return template.Localization?.Title?.Text ?? template.InternalName ?? "?";
        }
        catch
        {
            // A missing name only shortens the line.
        }
        return "?";
    }

    private void RefreshViewAndPreview()
    {
        if (_state?.IsVisible != true)
            return;

        var snapshot = PanelSnapshot(_state);
        _view?.Refresh(snapshot);
        _previewRenderer?.Render(snapshot);
    }
}
