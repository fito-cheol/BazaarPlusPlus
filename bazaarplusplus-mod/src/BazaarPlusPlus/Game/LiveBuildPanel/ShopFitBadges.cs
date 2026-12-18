#nullable enable

using BazaarGameShared.Domain.Core;
using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.Game.LiveBuildPanel.Recommendations;
using BazaarPlusPlus.GameInterop.LiveCards;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Infrastructure.UiTokens;
using TheBazaar;
using UnityEngine;

namespace BazaarPlusPlus.Game.LiveBuildPanel;

// Ten-win fit badge ("42%") above each shop card without opening the panel; the top card gets a
// gold frame. Fits are recomputed only when the shop, owned items or hero change. Main thread only.
internal sealed class ShopFitBadges : MonoBehaviour
{
    private const float ReadInterval = 0.25f;

    private readonly List<Badge> _badges = new();
    private BuildRecommendationRepository? _recommendations;
    private string? _key;
    private float _nextRead;
    private GUIStyle? _style;
    private string? _lastDiagnosis;

    internal void Initialize(BuildRecommendationRepository recommendations) =>
        _recommendations = recommendations;

    private void Update()
    {
        if (Time.unscaledTime < _nextRead)
            return;
        _nextRead = Time.unscaledTime + ReadInterval;
        try
        {
            Read();
        }
        catch (Exception error)
        {
            _badges.Clear();
            _key = null;
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.LiveBuildPanel,
                    "live_build_panel.shop_fit_badges.failed",
                    storm: []
                ),
                error
            );
        }
    }

    private void Read()
    {
        // Any selection state with item cards: the merchant shop is not always a ChoiceState.
        var walk = LiveCardSnapshotReader.Walk();
        if (walk == null || walk.Shop.Count == 0)
        {
            Diagnose(walk == null ? "no_run" : "no_shop_items", walk?.Hero?.ToString());
            _badges.Clear();
            _key = null;
            return;
        }
        var owned = walk.Board.Concat(walk.Stash).Select(card => card.TemplateId).ToArray();
        var key = string.Join(
            "|",
            walk.Hero?.ToString(),
            string.Join(",", walk.Shop.Select(card => card.InstanceId)),
            string.Join(",", owned.OrderBy(id => id))
        );
        if (key == _key)
            return;

        var library = _recommendations?.HeroLibrary(walk.Hero?.ToString());
        _badges.Clear();
        if (library == null || library.Count == 0)
        {
            Diagnose(library == null ? "corpus_loading" : "hero_library_empty", walk.Hero?.ToString());
            return; // Try again on the next read.
        }
        _key = key;

        var result = TenWinFitAdvisor.Rank(
            library.Select(build => build.TemplateIdSet).ToArray(),
            owned,
            walk.Shop.Select(card => card.TemplateId)
        );
        if (result.SampleCount == 0 || result.Fits.Count == 0)
        {
            Diagnose("empty_sample", walk.Hero?.ToString());
            return;
        }
        var percent = result.Fits.ToDictionary(fit => fit.TemplateId, fit => fit.Percent);
        var top = result.Fits[0];
        foreach (var card in walk.Shop)
        {
            if (card.InstanceId == null || !percent.TryGetValue(card.TemplateId, out var value))
                continue;
            if (FindController(card.InstanceId) is not { } controller)
            {
                // Shop cards are dealt in after the selection is set: retry on the next read.
                _key = null;
                Diagnose("controller_missing", walk.Hero?.ToString(), key);
                continue;
            }
            _badges.Add(
                new Badge(
                    controller,
                    $"{value}%",
                    card.TemplateId == top.TemplateId && top.MatchCount > 0
                )
            );
        }
    }

    private void OnGUI()
    {
        if (_badges.Count == 0 || Event.current.type != EventType.Repaint)
            return;
        var camera = Camera.main;
        if (camera == null)
            return;
        _style ??= new GUIStyle(GUI.skin.label)
        {
            alignment = TextAnchor.MiddleCenter,
            fontStyle = FontStyle.Bold,
        };
        _style.fontSize = Mathf.Max(14, Screen.height / 45);

        var shown = 0;
        foreach (var badge in _badges)
        {
            if (!badge.TryScreenRect(camera, out var card))
                continue;
            shown++;
            if (badge.Top)
                Frame(card, Mathf.Max(3f, Screen.height / 300f));
            var size = _style.CalcSize(new GUIContent(badge.Text));
            var plate = new Rect(
                card.center.x - size.x / 2f - 8f,
                card.yMin + 6f,
                size.x + 16f,
                size.y + 4f
            );
            Fill(plate, InGameTheme.Plate);
            _style.normal.textColor = badge.Top ? InGameTheme.AccentBright : InGameTheme.Ink;
            GUI.Label(plate, badge.Text, _style);
        }
        Diagnose(shown > 0 ? "shown" : "offscreen");
    }

    private static Component? FindController(string instanceId)
    {
        var lookup = TheBazaar.Data.CardAndSkillLookup;
        if (lookup == null)
            return null;
        if (
            TheBazaar.Data.Entities.TryGetValue(new InstanceId(instanceId), out var entity)
            && lookup.GetCardController(entity) is { } direct
        )
            return direct;
        foreach (var entry in lookup.CardControllerDictionary)
            if (entry.Key?.InstanceId.Value == instanceId && entry.Value != null)
                return entry.Value;
        return null;
    }

    // One Info line whenever the reason or the shop changes, so a silent empty result is visible.
    private void Diagnose(string reason, string? hero = null, string? shop = null)
    {
        var state = reason + "|" + (shop ?? _key);
        if (state == _lastDiagnosis)
            return;
        _lastDiagnosis = state;
        BppLog.InfoEvent(
            new BppLogEvent(
                BppLogFeatureScope.LiveBuildPanel,
                "live_build_panel.shop_fit_badges.state"
            ),
            ("reason_code", reason),
            ("hero", hero ?? string.Empty),
            ("app_state", AppState.CurrentState?.GetType().Name ?? string.Empty)
        );
    }

    private static void Frame(Rect rect, float width)
    {
        Fill(new Rect(rect.xMin, rect.yMin, rect.width, width), InGameTheme.AccentBright);
        Fill(new Rect(rect.xMin, rect.yMax - width, rect.width, width), InGameTheme.AccentBright);
        Fill(new Rect(rect.xMin, rect.yMin, width, rect.height), InGameTheme.AccentBright);
        Fill(new Rect(rect.xMax - width, rect.yMin, width, rect.height), InGameTheme.AccentBright);
    }

    private static void Fill(Rect rect, Color color)
    {
        var previous = GUI.color;
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = previous;
    }

    private sealed class Badge(Component controller, string text, bool top)
    {
        private Collider? _collider;

        public string Text { get; } = text;
        public bool Top { get; } = top;

        // GUI rect (top-left origin) around the card's visible renderers.
        public bool TryScreenRect(Camera camera, out Rect rect)
        {
            rect = default;
            if (controller == null || !controller.gameObject.activeInHierarchy)
                return false;
            // The card's own hit box only: child renderers include effects, tooltips and the
            // board, whose bounds cover most of the screen.
            _collider ??=
                controller.GetComponent<Collider>()
                ?? controller.GetComponentInChildren<BoxCollider>(true);
            Bounds? bounds = _collider != null && _collider.enabled ? _collider.bounds : null;
            if (bounds is not { } box)
                return false;

            var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
            for (var i = 0; i < 8; i++)
            {
                var corner =
                    box.center
                    + Vector3.Scale(
                        box.extents,
                        new Vector3(
                            (i & 1) == 0 ? -1f : 1f,
                            (i & 2) == 0 ? -1f : 1f,
                            (i & 4) == 0 ? -1f : 1f
                        )
                    );
                var point = camera.WorldToScreenPoint(corner);
                if (point.z <= 0f)
                    return false;
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
            rect = Rect.MinMaxRect(min.x, Screen.height - max.y, max.x, Screen.height - min.y);
            // A shop card is far smaller than the screen; anything bigger is a wrong bounds.
            return rect.width > 1f
                && rect.height > 1f
                && rect.width < Screen.width * 0.3f
                && rect.height < Screen.height * 0.6f;
        }
    }
}
