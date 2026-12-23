#nullable enable

using BazaarGameShared.Domain.Core;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Cards.LiveCards;
using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.Game.LiveBuildPanel.Recommendations;
using BazaarPlusPlus.GameInterop.DayTiers;
using BazaarPlusPlus.GameInterop.LiveCards;
using BazaarPlusPlus.GameInterop.StaticCards;
using BazaarPlusPlus.Infrastructure;
using BazaarPlusPlus.Infrastructure.Logging;
using BazaarPlusPlus.Infrastructure.UiTokens;
using BazaarPlusPlus.Localization;
using TheBazaar;
using UnityEngine;

namespace BazaarPlusPlus.Game.LiveBuildPanel;

// Ten-win fit badge ("42%") above each shop card without opening the panel; the top card gets a
// gold frame. Fits are recomputed only when the shop, owned items or hero change. Main thread only.
internal sealed class ShopFitBadges : MonoBehaviour
{
    private const float ReadInterval = 0.25f;

    private readonly List<Badge> _badges = new();
    private (int Slot, int Size)? _targetSlot;
    private bool _slotLogged;
    private BuildRecommendationRepository? _recommendations;
    private string? _key;
    private readonly ShopNextOdds _next = new();
    private readonly LatestJob<EncounterChoice> _encounterJob = new();
    private float _nextRead;
    private GUIStyle? _style;
    private string? _lastDiagnosis;
    private string? _action;

    // The draw kind already written to the advice log for the current line (once per line).
    private string? _drawnLogged;

    // The wrapped line for the current text, window width and font size.
    private string? _wrapKey;
    private string? _wrapped;
    private string? _hero;

    private Func<string?>? _runId;
    private long _readStarted;

    // Main-thread ms at each step of the read, written with read_ms to find where a slow read goes.
    private readonly Newtonsoft.Json.Linq.JObject _phases = new();

    private void Phase(string name) =>
        _phases[name] = Math.Round(
            (System.Diagnostics.Stopwatch.GetTimestamp() - _readStarted)
                * 1000.0
                / System.Diagnostics.Stopwatch.Frequency,
            2
        );

    private bool _rulesLogged;
    private AdviceLog? _advice;

    // card-effects.json in the data folder (combat engine's card effect table); null until a table is there.
    private CardEffectTable? _effects;

    internal void Initialize(
        BuildRecommendationRepository recommendations,
        Func<string?>? runId = null,
        string? dataRoot = null
    )
    {
        _recommendations = recommendations;
        _runId = runId;
        var load = CardEffectTable.Load(
            string.IsNullOrWhiteSpace(dataRoot)
                ? null
                : System.IO.Path.Combine(dataRoot!, "card-effects.json")
        );
        _effects = load.Table;
        var loadEvent = new BppLogEvent(
            BppLogFeatureScope.LiveBuildPanel,
            "live_build_panel.card_effects.load"
        );
        if (load.Table != null)
            BppLog.InfoEvent(
                loadEvent,
                ("source", load.Source),
                ("rows", load.Table.Rows),
                (
                    "date",
                    load.Date?.ToString("u", System.Globalization.CultureInfo.InvariantCulture)
                )
            );
        else
            BppLog.WarnEvent(loadEvent, ("source", load.Source), ("error", load.Error));
        if (!string.IsNullOrWhiteSpace(dataRoot))
            _advice = new AdviceLog(
                System.IO.Path.Combine(dataRoot!, AdviceLog.FolderName),
                error =>
                    BppLog.WarnEvent(
                        new BppLogEvent(
                            BppLogFeatureScope.LiveBuildPanel,
                            "live_build_panel.advice_log.write_failed"
                        ),
                        ("error", error.GetType().Name + ": " + error.Message)
                    )
            );
    }

    // One line per change of what the shop suggestion shows; never stops the suggestion.
    private void Advise(string? hero, Newtonsoft.Json.Linq.JObject content)
    {
        try
        {
            if (_advice == null || _runId?.Invoke() is not { Length: > 0 } run)
                return;
            var game = TheBazaar.Data.Run;
            var player = game?.Player;
            content["mod"] = BppPluginVersion.Current;
            content["hero"] = hero;
            content["day"] = game?.Day is { } d ? (int)d : null;
            content["hour"] = game is { } g ? unchecked((int)g.Hour) : null;
            content["encounter"] = TheBazaar.Data.CurrentState?.CurrentEncounterId;
            content["gold"] = player?.GetAttributeValue(EPlayerAttributeType.Gold);
            content["income"] = player?.GetAttributeValue(EPlayerAttributeType.Income);
            content["builds_window_end"] = _recommendations?.GetCorpusSummary()?.WindowEndUtc
                is { } windowEnd
                ? windowEnd.ToString("o", System.Globalization.CultureInfo.InvariantCulture)
                : null;
            // Main-thread time of this read up to the line (target: 5 ms per shop); not compared.
            var readMs =
                (System.Diagnostics.Stopwatch.GetTimestamp() - _readStarted)
                * 1000.0
                / System.Diagnostics.Stopwatch.Frequency;
            _advice.Record(
                run,
                content,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                (string?)content["kind"] == "drawn"
                    ? null
                    : new Newtonsoft.Json.Linq.JObject
                    {
                        ["read_ms"] = Math.Round(readMs, 2),
                        ["read_phases"] = _phases.DeepClone(),
                    }
            );
        }
        catch (Exception error)
        {
            Diagnose("advice_log_failed:" + error.GetType().Name, hero);
        }
    }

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
            _action = null;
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
        _readStarted = System.Diagnostics.Stopwatch.GetTimestamp();
        _phases.RemoveAll();
        // Any selection state with item cards: the merchant shop is not always a ChoiceState.
        var walk = LiveCardSnapshotReader.Walk();
        if (walk != null && walk.Shop.Count == 0 && ReadEncounters(walk))
            return;
        if (walk == null || walk.Shop.Count == 0)
        {
            Diagnose(walk == null ? "no_run" : "no_shop_items", walk?.Hero?.ToString());
            _badges.Clear();
            // Leaving the shop also drops the line: it is drawn on its own now, without badges.
            _action = null;
            _targetSlot = null;
            _key = null;
            return;
        }
        Phase("walk");
        var owned = walk.Board.Concat(walk.Stash).Select(card => card.TemplateId).ToArray();
        var state = TheBazaar.Data.CurrentState;
        var gold = TheBazaar.Data.Run?.Player?.GetAttributeValue(EPlayerAttributeType.Gold);
        var unlocked = UnlockedBoardSockets();
        // Gold and reroll state are part of the key: they can change after the cards do.
        var key = string.Join(
            "|",
            walk.Hero?.ToString(),
            string.Join(",", walk.Shop.Select(card => card.InstanceId)),
            string.Join(",", owned.OrderBy(id => id)),
            gold,
            state?.RerollCost,
            state?.RerollsRemaining,
            unlocked
        );
        var shopKey = key;
        // A finished next-shop calculation (or the data arriving) re-runs the lines for this shop.
        key += "|" + (ShopNextOdds.Data() != null) + "|" + _next.Done(shopKey);
        if (key == _key)
            return;

        var library = _recommendations?.HeroLibrary(walk.Hero?.ToString());
        Phase("library");
        _hero = walk.Hero?.ToString();
        _badges.Clear();
        _targetSlot = null;
        _action = null;
        if (library == null || library.Count == 0)
        {
            Diagnose(
                library == null ? "corpus_loading" : "hero_library_empty",
                walk.Hero?.ToString()
            );
            Advise(
                walk.Hero?.ToString(),
                new Newtonsoft.Json.Linq.JObject
                {
                    ["kind"] = "none",
                    ["reason"] = library == null ? "corpus_loading" : "hero_library_empty",
                }
            );
            return; // Try again on the next read.
        }
        _key = key;

        // Same sample as the suggestion, so the badges and the line agree.
        var result = ShopActionAdvisor.Fits(
            library.Select(build => build.TemplateIdSet).ToArray(),
            owned,
            walk.Shop.Select(card => card.TemplateId)
        );
        Phase("fits");
        if (result.SampleCount == 0 || result.Fits.Count == 0)
        {
            Diagnose("empty_sample", walk.Hero?.ToString());
            Advise(
                walk.Hero?.ToString(),
                new Newtonsoft.Json.Linq.JObject { ["kind"] = "none", ["reason"] = "empty_sample" }
            );
            return;
        }
        var percent = result.Fits.ToDictionary(fit => fit.TemplateId, fit => fit.Percent);
        var slots = BoardSlots(walk.Board);
        TenWinPlacement? PlacementFor(Guid candidate) =>
            TenWinPlacementAdvisor.Recommend(library, owned, candidate, slots, unlocked);

        // Room on the board plus the stash: a bought card can wait in either.
        var stashMask = TheBazaar.Data.Run?.Player?.Stash?.Container is { } stash
            ? (int)(stash.UnlockedSockets & TenWinPlacementAdvisor.AllUnlocked)
            : (int?)null;
        int? boardFree = unlocked is { } mask
            ? CountBits(mask) - walk.Board.Sum(card => SizeOf(card.Size))
            : null;
        int? stashFree = stashMask is { } stashOpen
            ? CountBits(stashOpen) - walk.Stash.Sum(card => SizeOf(card.Size))
            : null;
        int? free = boardFree + stashFree;
        // One card sits on the board or in the stash: the larger free area decides.
        int? place =
            boardFree is { } onBoard && stashFree is { } inStash
                ? Math.Max(onBoard, inStash)
                : null;
        var tomorrow = Tomorrow(walk.Board.Concat(walk.Stash));
        var economy = walk
            .Shop.Where(card => ShopCardTraits.Of(card.TemplateId).Economy)
            .Select(card => card.TemplateId)
            .ToHashSet();
        var day = TheBazaar.Data.Run?.Day is { } runDay ? (int)runDay : (int?)null;
        var action = ShopActionAdvisor.Recommend(
            library.Select(build => build.TemplateIdSet).ToArray(),
            owned,
            walk.Shop.Select(card => new ShopOffer(
                    card.TemplateId,
                    Price(card, "BuyPrice"),
                    SizeOf(card.Size),
                    economy.Contains(card.TemplateId)
                )
                {
                    Tier = card.Tier?.ToString(),
                    Sell = Price(card, "SellPrice"),
                    Gain = economy.Contains(card.TemplateId)
                        ? ShopCardTraits.Gain(card.TemplateId, card.Tier?.ToString())
                        : null,
                })
                .ToArray(),
            gold,
            free,
            tomorrow,
            ShopActionAdvisor.GoldTarget(walk.Hero?.ToString(), day),
            place,
            day,
            _next.Result(shopKey)?.Average,
            ownedTiers: walk.Board.Concat(walk.Stash)
                .Where(card => card.Tier != null)
                .GroupBy(card => card.TemplateId)
                .ToDictionary(
                    g => g.Key,
                    g =>
                        (IReadOnlyCollection<string>)
                            g.Select(card => card.Tier!.ToString()!).ToArray()
                )
        );
        // "Save gold" only when gold is what stops a buy (S40/S41 otherwise, facts only).
        action = ShopActionAdvisor.GoldCheck(action, _next.Result(shopKey), gold);
        Phase("recommend");
        // A shop card that merges with an owned card shows its merge share (the card itself left out).
        foreach (var merge in action.MergePercents)
            percent[merge.Key] = merge.Value;
        // Only a shop with nothing to buy needs the next shops; the work runs off the main thread.
        if (ShopActionAdvisor.NeedsNextShops(action))
            _next.Start(
                shopKey,
                () =>
                    NextInput(
                        library.Select(build => build.TemplateIdSet).ToArray(),
                        owned,
                        walk,
                        gold,
                        day
                    )
            );
        BppLog.InfoEvent(
            new BppLogEvent(
                BppLogFeatureScope.LiveBuildPanel,
                "live_build_panel.shop_action.slots"
            ),
            ("board_mask", unlocked),
            ("stash_mask", stashMask),
            ("free", free),
            ("place", place),
            ("basis", result.Basis.ToString()),
            ("tomorrow", tomorrow.Count),
            ("kind", action.Kind.ToString())
        );
        if (action.Rule == "table-error" && !_rulesLogged)
        {
            _rulesLogged = true;
            BppLog.WarnEvent(
                new BppLogEvent(
                    BppLogFeatureScope.LiveBuildPanel,
                    "live_build_panel.shop_rules.invalid"
                ),
                ("error", ShopRules.Error ?? "no rule matched")
            );
        }
        // The lines, the gold badge and the gold slot all point at the suggested card.
        var chosen = action.Kind
            is ShopActionKind.Buy
                or ShopActionKind.EconomyBuy
                or ShopActionKind.Merge
            ? action.Card!.TemplateId
            : (Guid?)null;
        // A merge lands on the owned card: no new slot to show.
        var placement =
            chosen is { } pick && action.Kind != ShopActionKind.Merge ? PlacementFor(pick) : null;
        if (placement != null)
            (_targetSlot, _slotLogged) = ((placement.Slot, placement.Size), false);
        else if (chosen != null && action.Kind != ShopActionKind.Merge)
            Diagnose("no_placement", walk.Hero?.ToString(), key);
        // Line 1: the action. Line 2 (optional): tier timing of the most used missing card.
        // Line 3: stock, gold and the badge legend.
        var lines = ShopActionAdvisor
            .Describe(
                action,
                LiveBuildPanel.ItemName,
                placement != null
                    ? TenWinPlacementAdvisor.SlotLabel(placement.Slot, placement.Size)
                    : null
            )
            .ToList();
        Phase("placement");
        if (TierOutlook(library, owned, result) is { } outlook)
            lines.Insert(1, outlook);
        // 0-1 owned kinds: no pick, but the facts the player decides with (whole-hero shares, slots, gold).
        if (action.Kind == ShopActionKind.FewCards)
            lines.Insert(
                1,
                FirstShopFacts.Describe(
                    walk.Shop.Select(card => new FirstShopCard(
                            LiveBuildPanel.ItemName(card.TemplateId),
                            percent.TryGetValue(card.TemplateId, out var share) ? share : 0,
                            Price(card, "BuyPrice"),
                            SizeOf(card.Size)
                        ))
                        .ToArray(),
                    gold,
                    boardFree,
                    ShopPairs(walk)
                )
            );
        _action = string.Join("\n", lines);
        Phase("outlook");
        Advise(
            walk.Hero?.ToString(),
            new Newtonsoft.Json.Linq.JObject
            {
                ["kind"] = action.Kind.ToString(),
                ["rule"] = action.Rule,
                // Which share the percent numbers are: "Nearest" = similar builds, "Hero" = every
                // ten-win build of the hero (badges hidden then).
                ["percent_basis"] = result.Basis.ToString(),
                ["card"] = action.Card?.TemplateId.ToString(),
                ["card_percent"] = action.Card?.Percent,
                ["hero_percent"] = action.HeroPercent,
                ["threshold_percent"] = action.Threshold,
                ["owned_kinds"] = action.OwnedKinds,
                ["merge"] = action.MergeCard is { } mergeCard
                    ? new Newtonsoft.Json.Linq.JObject
                    {
                        ["card"] = mergeCard.Offer.TemplateId.ToString(),
                        ["tier"] = mergeCard.Tier,
                        ["next_tier"] = mergeCard.NextTier,
                        ["percent"] = mergeCard.Fit.Percent,
                        ["hero_percent"] = mergeCard.HeroPercent,
                        ["threshold_percent"] = mergeCard.Threshold,
                    }
                    : null,
                ["similar"] = action.Similar,
                ["samples"] = action.SampleCount,
                ["next_shops"] = _next.Result(shopKey) is { } next
                    ? new Newtonsoft.Json.Linq.JObject
                    {
                        ["average"] = next.Average,
                        ["shops"] = next.Shops,
                        ["unknown"] = next.Unknown,
                        ["save_shops"] = ShopActionAdvisor.SaveShops,
                        ["within_save_shops"] = ShopActionAdvisor.WithinShops(
                            next.Average,
                            ShopActionAdvisor.SaveShops
                        ),
                        // Gold check (S40/S41) and the reroll fact, so a later reroll can be checked against it.
                        ["gold_now_average"] = next.GoldNow,
                        ["any_gold_average"] = next.AnyGold,
                        ["dearest_wanted_price"] = next.MaxWantedPrice,
                        ["reroll_cost"] = state?.RerollCost is { } rc ? Convert.ToInt32(rc) : null,
                        ["rerolls_left"] = state?.RerollsRemaining is { } rl
                            ? Convert.ToInt32(rl)
                            : null,
                        ["reroll_chance"] = next.Reroll,
                    }
                    : null,
                ["free"] = free,
                ["place"] = place,
                ["shop"] = new Newtonsoft.Json.Linq.JArray(
                    walk.Shop.Select(card => new Newtonsoft.Json.Linq.JObject
                    {
                        ["instance"] = card.InstanceId,
                        ["template"] = card.TemplateId.ToString(),
                        ["tier"] = card.Tier.ToString(),
                        ["price"] = Price(card, "BuyPrice"),
                        ["percent"] = percent.TryGetValue(card.TemplateId, out var p) ? p : null,
                    })
                ),
                ["owned"] = new Newtonsoft.Json.Linq.JArray(owned.Select(id => id.ToString())),
                ["text"] = _action,
            }
        );
        // Without similar builds the numbers are the hero-wide share, unrelated to the owned cards:
        // no badges then, only the "unable to judge" line.
        foreach (
            var card in result.Basis == TenWinFitBasis.Nearest
            && action.Kind != ShopActionKind.FewCards
                ? walk.Shop
                : Array.Empty<LiveCardRead>()
        )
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
            var isTop = card.TemplateId == chosen;
            _badges.Add(
                new Badge(
                    controller,
                    (
                        economy.Contains(card.TemplateId)
                            ? L.Resolve(
                                new LocalizedTextSet(
                                    "economy",
                                    "经济",
                                    null,
                                    "Ökonomie",
                                    "economia",
                                    "경제",
                                    "economia"
                                )
                            ) + " "
                            : string.Empty
                    )
                        + (
                            isTop && placement != null
                                ? TenWinPlacementAdvisor.BadgeText(value, placement)
                                : $"{value}%"
                        ),
                    isTop
                )
            );
        }
    }

    // The "where to go" screen: candidates from the selection set, the suggestion worked out off the
    // main thread (same data as the next-shop odds). Returns false when this is not such a screen.
    // Pairs among the shop and my cards whose conditions meet, with at least one shop card in each.
    private static IReadOnlyList<(string, string)>? ShopPairs(LiveCardWalk walk)
    {
        if (ShopNextOdds.Data() is not { } data)
            return null;
        var shop = walk.Shop.Select(card => card.TemplateId).ToHashSet();
        var cards = walk
            .Shop.Concat(walk.Board)
            .Concat(walk.Stash)
            .Select(card => card.TemplateId)
            .ToArray();
        return data
            .Pool.SkillConditions.Pairs(cards)
            .Where(p => shop.Contains(p.A) || shop.Contains(p.B))
            .Select(p => (LiveBuildPanel.ItemName(p.A), LiveBuildPanel.ItemName(p.B)))
            .ToArray();
    }

    private bool ReadEncounters(LiveCardWalk walk)
    {
        if (
            AppState.CurrentState is not ChoiceState
            || TheBazaar.Data.CurrentState?.SelectionSet is not { Count: > 0 } set
        )
            return false;
        var candidates = new List<EncounterChoiceAdvisor.Candidate>();
        foreach (var entry in set)
            if (
                !string.IsNullOrEmpty(entry)
                && TheBazaar.Data.Entities.TryGetValue(new InstanceId(entry), out var card)
                && card != null
                && EncounterChoiceAdvisor.IsPlace(card.TemplateId, card.Type.ToString())
                && card is not BazaarGameClient.Domain.Models.Cards.ItemCard
            )
                candidates.Add(new EncounterChoiceAdvisor.Candidate(card.TemplateId, entry));
        if (candidates.Count == 0)
            return false;
        var owned = walk.Board.Concat(walk.Stash).Select(card => card.TemplateId).ToArray();
        var gold = TheBazaar.Data.Run?.Player?.GetAttributeValue(EPlayerAttributeType.Gold);
        var data = ShopNextOdds.Data();
        var jobKey =
            "enc|"
            + walk.Hero
            + "|"
            + string.Join(",", candidates.Select(c => c.Instance))
            + "|"
            + string.Join(",", owned.OrderBy(id => id))
            + "|"
            + gold;
        // The data arriving or the calculation finishing re-runs this read.
        var key = jobKey + "|" + (data != null) + "|" + _encounterJob.Done(jobKey);
        if (key == _key)
            return true;
        _key = key;
        _badges.Clear();
        _targetSlot = null;
        _action = null;
        if (
            data is { } facts
            && candidates.All(c => facts.Pool.SkillConditions.IsSkill(c.Template))
        )
        {
            // Skill choice: a fact per skill ("n of my cards", "no condition", "condition unreadable"),
            // no frame and no ranking. Only that people's skills fit their items was measured, nothing more.
            var boardIds = walk.Board.Select(card => card.TemplateId).ToArray();
            var stashIds = walk.Stash.Select(card => card.TemplateId).ToArray();
            foreach (var candidate in candidates)
            {
                if (
                    facts.Pool.SkillConditions.Fact(candidate.Template, boardIds, stashIds)
                    is not { } fact
                )
                    continue;
                if (
                    candidate.Instance == null
                    || FindController(candidate.Instance) is not { } controller
                )
                {
                    _key = null;
                    continue;
                }
                _badges.Add(new Badge(controller, fact, false));
            }
            return true;
        }
        var library = _recommendations?.HeroLibrary(walk.Hero?.ToString());
        if (
            library == null
            || data is not { } loaded
            || walk.Hero is not { } hero
            || TheBazaar.Data.Run?.Day is not { } runDay
        )
        {
            _key = null; // Data still loading: try again.
            Diagnose("encounter_waiting", walk.Hero?.ToString());
            return true;
        }
        if (_encounterJob.Key != jobKey)
        {
            var day = (int)runDay;
            var source = new GameDataDayTierSource();
            var context = source.Capture();
            IReadOnlyList<double>? Tiers(int d) =>
                context.Status == GameDataDayTierStatus.Available
                && context.Manager != null
                && source.ReadWeights(context.Manager, context.GameModeId, d, out var w)
                    == GameDataDayTierStatus.Available
                    ? new double[] { w.Bronze, w.Silver, w.Gold, w.Diamond }
                    : null;
            var skills =
                TheBazaar
                    .Data.Run?.Player?.Skills?.Cast<BazaarGameClient.Domain.Models.Cards.Card>()
                    .Select(card => card.TemplateId)
                    .ToArray()
                ?? Array.Empty<Guid>();
            var tierNames = new[] { "Bronze", "Silver", "Gold", "Diamond", "Legendary" };
            var input = new EncounterChoiceAdvisor.Input(
                library.Select(build => build.TemplateIdSet).ToArray(),
                owned,
                hero.ToString(),
                day,
                skills,
                gold,
                Tiers(day),
                candidates
            )
            {
                Income = TheBazaar.Data.Run?.Player?.GetAttributeValue(EPlayerAttributeType.Income),
                // Data names of the player attributes an event can scale with (Snack Time: Level × 20 max health).
                PlayerAttributes = new[]
                {
                    EPlayerAttributeType.Level,
                    EPlayerAttributeType.HealthMax,
                    EPlayerAttributeType.Income,
                    EPlayerAttributeType.Gold,
                    EPlayerAttributeType.Experience,
                    EPlayerAttributeType.Prestige,
                }
                    .Select(a =>
                        (
                            Name: a.ToString(),
                            Value: TheBazaar.Data.Run?.Player?.GetAttributeValue(a)
                        )
                    )
                    .Where(x => x.Value != null)
                    .ToDictionary(x => x.Name, x => (int)x.Value!.Value),
                // Board items by data tier numbers (in-run buffs are not read yet) and skills, for the power estimate.
                // Board items with the numbers the game shows now; items without numbers use the data's tier values.
                BoardCards =
                    walk
                        .Board.Where(card => card.Attributes != null)
                        .Select(card => new PowerCard(
                            card.TemplateId,
                            Array.IndexOf(tierNames, card.Tier?.ToString()),
                            card.Attributes!.ToDictionary(a => a.Key, a => (double)a.Value)
                        ))
                        .ToArray()
                        is { Length: > 0 } live
                    && live.Length == walk.Board.Count
                        ? live
                        : null,
                Effects = _effects,
                BoardItems = walk
                    .Board.Select(card =>
                        (card.TemplateId, Array.IndexOf(tierNames, card.Tier?.ToString()))
                    )
                    .Where(x => x.Item2 >= 0)
                    .ToArray(),
                SkillCards = TheBazaar
                    .Data.Run?.Player?.Skills?.Cast<BazaarGameClient.Domain.Models.Cards.Card>()
                    .Select(card =>
                        (card.TemplateId, Array.IndexOf(tierNames, card.Tier.ToString()))
                    )
                    .Where(x => x.Item2 >= 0)
                    .ToArray(),
                SkillTiers = TheBazaar
                    .Data.Run?.Player?.Skills?.Cast<BazaarGameClient.Domain.Models.Cards.Card>()
                    .Select(card => Array.IndexOf(tierNames, card.Tier.ToString()))
                    .Where(t => t >= 0)
                    .ToArray(),
                OwnedTiers = walk
                    .Board.Concat(walk.Stash)
                    .Select(card => Array.IndexOf(tierNames, card.Tier.ToString()))
                    .Where(t => t >= 0)
                    .ToArray(),
                OwnedCardTiers = walk
                    .Board.Concat(walk.Stash)
                    .Select(card =>
                        (card.TemplateId, Tier: Array.IndexOf(tierNames, card.Tier?.ToString()))
                    )
                    .Where(x => x.Tier >= 0)
                    .GroupBy(x => x.TemplateId)
                    .ToDictionary(
                        g => g.Key,
                        g => (IReadOnlyCollection<int>)g.Select(x => x.Tier).ToArray()
                    ),
                Rows = loaded.Rows,
                Current = Guid.TryParse(
                    TheBazaar.Data.CurrentState?.CurrentEncounterId,
                    out var current
                )
                    ? current
                    : null,
                TomorrowTiers = Tiers(day + 1),
            };
            _encounterJob.Start(
                jobKey,
                () => EncounterChoiceAdvisor.Advise(loaded.Pool, input),
                error =>
                    BppLog.WarnEvent(
                        new BppLogEvent(
                            BppLogFeatureScope.LiveBuildPanel,
                            "live_build_panel.encounter_choice.failed"
                        ),
                        ("error", error.GetType().Name + ": " + error.Message)
                    )
            );
            _key = null;
            return true;
        }
        if (_encounterJob.Result(jobKey) is not { } choice)
        {
            if (!_encounterJob.Done(jobKey))
                _key = null;
            return true;
        }
        _action = string.Join(
            "\n",
            EncounterChoiceAdvisor.Describe(choice, LiveBuildPanel.ItemName, Description)
        );
        for (var i = 0; i < choice.Options.Count; i++)
        {
            var option = choice.Options[i];
            if (option.Instance == null)
                continue;
            if (FindController(option.Instance) is not { } controller)
            {
                _key = null; // Cards dealt in after the selection is set.
                continue;
            }
            _badges.Add(
                new Badge(
                    controller,
                    EncounterChoiceAdvisor.Short(
                        option,
                        LiveBuildPanel.ItemName,
                        choice.HideNumbers
                    ),
                    choice.Pick == i
                )
            );
        }
        Advise(
            hero.ToString(),
            new Newtonsoft.Json.Linq.JObject
            {
                ["screen"] = "encounter",
                ["kind"] = choice.Kind.ToString(),
                ["rule"] = choice.Rule,
                ["owned_kinds"] = choice.OwnedKinds,
                ["threshold_percent"] = choice.Threshold,
                ["percent_basis"] = choice.Basis,
                ["next_average"] = choice.NextAverage,
                // Diagnostics: builds behind the numbers, cards over the threshold, the three just under it (card ids only).
                ["builds"] = library.Count,
                ["wanted_count"] = choice.WantedCount,
                ["below_threshold"] = new Newtonsoft.Json.Linq.JArray(
                    choice.BelowThreshold.Select(b => new Newtonsoft.Json.Linq.JObject
                    {
                        ["card"] = b.Card.ToString(),
                        ["percent"] = b.Percent,
                    })
                ),
                ["card"] = choice.Pick is { } p ? choice.Options[p].Template.ToString() : null,
                // Ten-win share chooser, logged with the switch off too (null = not compared).
                ["share"] =
                    choice.Share == null
                        ? null
                        : new Newtonsoft.Json.Linq.JArray(choice.Share.Values.Select(v => v)),
                ["share_pick"] = choice.Share?.Pick,
                ["choices"] = new Newtonsoft.Json.Linq.JArray(
                    choice.Options.Select(o => new Newtonsoft.Json.Linq.JObject
                    {
                        ["instance"] = o.Instance,
                        ["template"] = o.Template.ToString(),
                        ["type"] = o.Kind.ToString(),
                        ["chance"] = o.Chance,
                        ["reroll_chance"] = o.RerollChance,
                        ["rerolls"] = o.RerollsUsed,
                        ["income"] = o.Income,
                        ["weak_chance"] = o.WeakChance,
                        ["power_percent"] = o.Power?.Percent,
                        ["power_today"] = o.Power?.Today,
                        ["power_unsolved"] = o.Power?.Unsolved,
                        ["power_considered"] = o.Power?.Considered,
                        ["power_why"] = o.Power?.Why,
                        ["power_unit"] = o.Power?.Unit,
                        ["merge_chance"] = o.MergeChance,
                        ["max_health"] = o.MaxHealth,
                        ["upgrade"] = o.Upgrade,
                        ["enchant"] = o.Enchant,
                        ["income_loss"] = o.IncomeLoss,
                        ["cards"] = o.Cards,
                        ["wanted"] = o.Wanted,
                        ["limit"] = o.Limit,
                        ["experience"] = o.Experience,
                        ["gold_reward"] = o.Gold,
                        ["reason"] = o.Reason,
                    })
                ),
                ["owned"] = new Newtonsoft.Json.Linq.JArray(owned.Select(id => id.ToString())),
                ["text"] = _action,
            }
        );
        return true;
    }

    // The encounter's description as the game holds it (same source as the card name).
    private static string? Description(Guid templateId)
    {
        try
        {
            return BppStaticDataAccess
                .GetCardTemplate(BppStaticDataAccess.TryGetReadyManagerObject(), templateId)
                ?.Localization?.Description?.Text;
        }
        catch
        {
            return null;
        }
    }

    // Day-start items of the owned cards (all work from the stash too). A count kept in a card
    // attribute (Pitchfork: Custom_1) is read from the live card.
    private static TomorrowItems Tomorrow(IEnumerable<LiveCardRead> cards)
    {
        int count = 0,
            slots = 0,
            sizeUnknown = 0,
            hourly = 0;
        var countUnknown = false;
        foreach (var card in cards)
        {
            var traits = ShopCardTraits.Of(card.TemplateId);
            if (traits.HourSpawn)
                hourly++;
            foreach (var spawn in traits.DaySpawns)
            {
                var n =
                    spawn.Count ?? (spawn.CountAttribute is { } name ? Price(card, name) : null);
                if (n is not { } items)
                {
                    countUnknown = true;
                    continue;
                }
                count += items;
                slots += items * (spawn.Slots ?? 1);
                if (spawn.Slots == null)
                    sizeUnknown += items;
            }
        }
        return new TomorrowItems(count, countUnknown, hourly, slots, sizeUnknown);
    }

    // Tier timing for the card the closest builds use most and the player lacks. Shares come from
    // the running game's per-day tier table; nothing is shown when it cannot be read.
    private static string? TierOutlook(
        IReadOnlyList<TenWinBuild> library,
        IReadOnlyCollection<Guid> owned,
        TenWinFitResult result
    )
    {
        if (result.Basis != TenWinFitBasis.Nearest)
            return null;
        var missing = library
            .SelectMany(build => build.TemplateIdSet)
            .Where(id => !owned.Contains(id))
            .Distinct()
            .ToArray();
        var fits = TenWinFitAdvisor.Rank(
            library.Select(build => build.TemplateIdSet).ToArray(),
            owned,
            missing
        );
        var top = fits.Fits.FirstOrDefault();
        if (top == null || top.MatchCount == 0)
            return null;
        var manager = BppStaticDataAccess.TryGetReadyManagerObject();
        var start = Array.IndexOf(
            new[] { "Bronze", "Silver", "Gold", "Diamond" },
            BppStaticDataAccess.GetCardTemplate(manager, top.TemplateId)?.StartingTier.ToString()
        );
        var source = new GameDataDayTierSource();
        var context = source.Capture();
        if (
            start < 0
            || context.Status != GameDataDayTierStatus.Available
            || context.Manager == null
            || context.Day is not { } today
        )
            return null;
        IReadOnlyList<double>? Weights(int day) =>
            source.ReadWeights(context.Manager, context.GameModeId, day, out var w)
            == GameDataDayTierStatus.Available
                ? new double[] { w.Bronze, w.Silver, w.Gold, w.Diamond }
                : null;
        return ShopActionAdvisor.TierOutlook(
            fits,
            top,
            LiveBuildPanel.ItemName(top.TemplateId),
            start,
            today,
            Weights
        );
    }

    // Next shops (later today and tomorrow): main-thread reads only; the calculation runs off it.
    private static NextShopOdds.Input? NextInput(
        IReadOnlyList<IReadOnlyCollection<Guid>> builds,
        IReadOnlyCollection<Guid> owned,
        LiveCardWalk walk,
        int? gold,
        int? day
    )
    {
        if (gold is not { } wallet || day is not { } today || walk.Hero is not { } hero)
            return null;
        var player = TheBazaar.Data.Run?.Player;
        var money = wallet + (player?.GetAttributeValue(EPlayerAttributeType.Income) ?? 0);
        var source = new GameDataDayTierSource();
        var context = source.Capture();
        if (context.Status != GameDataDayTierStatus.Available || context.Manager == null)
            return null;
        var tiers = new Dictionary<int, IReadOnlyList<double>>();
        foreach (var d in new[] { today, today + 1 })
            if (
                source.ReadWeights(context.Manager, context.GameModeId, d, out var w)
                == GameDataDayTierStatus.Available
            )
                tiers[d] = new double[] { w.Bronze, w.Silver, w.Gold, w.Diamond };
        var skills =
            player
                ?.Skills?.Cast<BazaarGameClient.Domain.Models.Cards.Card>()
                .Select(card => card.TemplateId)
                .ToArray()
            ?? Array.Empty<Guid>();
        Guid? current = Guid.TryParse(TheBazaar.Data.CurrentState?.CurrentEncounterId, out var id)
            ? id
            : null;
        var state = TheBazaar.Data.CurrentState;
        return new NextShopOdds.Input(
            builds,
            owned.ToArray(),
            hero.ToString(),
            today,
            skills,
            money,
            current,
            tiers
        )
        {
            Gold = wallet,
            RerollCost = state?.RerollCost is { } cost ? (int?)Convert.ToInt32(cost) : null,
            RerollsLeft = state?.RerollsRemaining is { } left ? (int?)Convert.ToInt32(left) : null,
        };
    }

    private static int SizeOf(BazaarPlusPlus.Core.Cards.CardSize? size) =>
        size switch
        {
            BazaarPlusPlus.Core.Cards.CardSize.Medium => 2,
            BazaarPlusPlus.Core.Cards.CardSize.Large => 3,
            _ => 1,
        };

    private static int CountBits(int mask)
    {
        var count = 0;
        for (; mask != 0; mask &= mask - 1)
            count++;
        return count;
    }

    private static int? Price(LiveCardRead card, string name) =>
        card.Attributes != null && card.Attributes.TryGetValue(name, out var value) ? value : null;

    private void OnGUI()
    {
        var draw = OverlayDraw.Decide(_action, _badges.Count);
        if (draw == OverlayDrawKind.None || Event.current.type != EventType.Repaint)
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
        if (_action != null)
        {
            // Top centre, clear of the shop cards; lines wider than 90% of the window break at " · ".
            var wrapKey = _action + "|" + Screen.width + "|" + _style.fontSize;
            if (wrapKey != _wrapKey)
            {
                var style = _style;
                _wrapped = LineWrap.Wrap(
                    _action,
                    text => style.CalcSize(new GUIContent(text)).x,
                    Screen.width
                );
                _wrapKey = wrapKey;
            }
            var line = _style.CalcSize(new GUIContent(_wrapped));
            var plate = new Rect(
                (Screen.width - line.x) / 2f - 10f,
                Screen.height * 0.06f,
                line.x + 20f,
                line.y + 6f
            );
            Fill(plate, InGameTheme.Plate);
            _style.normal.textColor = InGameTheme.AccentBright;
            GUI.Label(plate, _wrapped, _style);
        }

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
        Diagnose(
            draw == OverlayDrawKind.LineOnly ? "line_only"
            : shown > 0 ? "shown"
            : "offscreen"
        );
        // Once per shop (key) and line: the same "cannot judge" line in the next shop is logged again.
        if (_action != null && _drawnLogged != _key + "\n" + _action)
        {
            // The advice log says the line really reached the screen (and with what), once per line.
            _drawnLogged = _key + "\n" + _action;
            Advise(
                _hero,
                new Newtonsoft.Json.Linq.JObject
                {
                    ["kind"] = "drawn",
                    ["drawn"] = OverlayDraw.Code(draw),
                    ["badges_shown"] = shown,
                    ["text"] = _action,
                }
            );
        }

        if (_targetSlot is { } target)
        {
            if (TrySlotRect(camera, target.Slot, target.Size, out var slot))
                Frame(slot, Mathf.Max(3f, Screen.height / 300f));
            else if (!_slotLogged)
            {
                // Logged once per placement: the per-frame badge state would otherwise alternate.
                _slotLogged = true;
                BppLog.InfoEvent(
                    new BppLogEvent(
                        BppLogFeatureScope.LiveBuildPanel,
                        "live_build_panel.shop_fit_badges.slot_unavailable"
                    ),
                    ("slot", target.Slot + 1),
                    ("size", target.Size)
                );
            }
        }
    }

    private static Dictionary<Guid, IReadOnlyCollection<int>> BoardSlots(
        IReadOnlyList<Core.Cards.LiveCards.LiveCardRead> board
    ) =>
        board
            .Where(card => card.Socket != null)
            .GroupBy(card => card.TemplateId)
            .ToDictionary(
                group => group.Key,
                group =>
                    (IReadOnlyCollection<int>)group.Select(card => card.Socket!.Value).ToArray()
            );

    /// <summary>Bit i = 0-based board slot i is open; null when the board is unreadable.</summary>
    internal static int? UnlockedBoardSockets() =>
        TheBazaar.Data.Run?.Player?.Hand?.Container is { } container
            ? (int)(container.UnlockedSockets & TenWinPlacementAdvisor.AllUnlocked)
            : null;

    // Screen rect over the player's board sockets slot..slot+size-1, from each socket's hit box.
    private static bool TrySlotRect(Camera camera, int slot, int size, out Rect rect)
    {
        rect = default;
        var board = Singleton<BoardManager>.Instance;
        if (board == null)
            return false;
        Rect? union = null;
        for (var i = slot; i < slot + size; i++)
        {
            var socket = board.GetItemSocketController((EContainerSocketId)i, ECombatantId.Player);
            if (socket == null || !socket.gameObject.activeInHierarchy)
                return false;
            var collider =
                socket.GetComponent<Collider>() ?? socket.GetComponentInChildren<Collider>(true);
            if (collider == null || !ScreenRect(camera, collider.bounds, out var part))
                return false;
            union = union is { } u
                ? Rect.MinMaxRect(
                    Mathf.Min(u.xMin, part.xMin),
                    Mathf.Min(u.yMin, part.yMin),
                    Mathf.Max(u.xMax, part.xMax),
                    Mathf.Max(u.yMax, part.yMax)
                )
                : part;
        }
        if (union is not { } found)
            return false;
        rect = found;
        // A slot is at most two card widths; a bigger rect is a wrong bounds (the whole board).
        return rect.width > 1f
            && rect.height > 1f
            && rect.width < Screen.width * 0.15f * size
            && rect.height < Screen.height * 0.4f;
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

    private static bool ScreenRect(Camera camera, Bounds box, out Rect rect)
    {
        rect = default;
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
        return true;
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
