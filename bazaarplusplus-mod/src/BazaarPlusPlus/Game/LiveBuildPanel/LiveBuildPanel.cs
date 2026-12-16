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
    private bool _guideActive;
    private int _guidePage;
    private IReadOnlyList<ArchetypeGuidePage>? _guidePages;
    private Task? _guideLoad;

    public static bool IsVisible => _instance?._state?.IsVisible == true;

    internal static void OpenFromDockButton() => _instance?._overlayHandle?.RequestOpen();

    private void Awake()
    {
        _instance = this;
    }

    internal void Initialize(
        BuildRecommendationRepository recommendations,
        DesktopOverlayPanels overlayHost
    )
    {
        if (_state != null)
            return;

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
        _state.Open(
            outcome.Snapshot,
            BPPSupporters.SampleMany(LiveBuildPanelState.SupporterAttributionCount)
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
            ToggleGuide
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
            _guidePage++;
            RefreshViewAndPreview();
            return;
        }
        if (_state?.Next() == true)
            RefreshViewAndPreview();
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
        return _guideActive
            ? ArchetypeGuideSnapshot.Apply(live, _guidePages, _guidePage)
            : ArchetypeGuideSnapshot.WithGuideButton(live);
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
