#nullable enable

using System.Globalization;
using BazaarPlusPlus.Game.LiveBuildPanel.Recommendations;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>Where a card sits in the reference build, relative to what the player has.</summary>
public enum TenWinPlacementCardState
{
    /// <summary>Already on the board or in the stash.</summary>
    Owned,

    /// <summary>The shop card being recommended now.</summary>
    Buy,

    /// <summary>Not owned and not the card being bought.</summary>
    Missing,
}

/// <summary>One card of the reference build. Slots are 0-based; display them as Slot + 1.</summary>
public sealed record TenWinPlacementCard(
    Guid TemplateId,
    int Slot,
    int Size,
    TenWinPlacementCardState State,
    IReadOnlyCollection<int> CurrentSlots
)
{
    /// <summary>On the board, but no copy sits in the recommended slot.</summary>
    public bool NeedsMove => CurrentSlots.Count > 0 && !CurrentSlots.Contains(Slot);

    public int? CurrentSlot => CurrentSlots.Count == 0 ? null : CurrentSlots.Min();
}

public sealed record TenWinPlacement(
    TenWinBuild Build,
    Guid CandidateTemplateId,
    int Slot,
    int Size,
    int OverlapCount,
    IReadOnlyList<TenWinPlacementCard> Cards
);

/// <summary>
/// Statistics only, no learning and no combat calculation: picks the ten-win build that contains
/// the card to buy and shares the most cards with the player's items, then reads where that build
/// puts each card. Display only; the player moves the cards.
/// </summary>
public static class TenWinPlacementAdvisor
{
    public const int BoardSlotCount = 10;

    /// <summary>Owned cards the reference build must share: half of them, at least one.</summary>
    public static int MinimumOverlap(int ownedCount) => ownedCount == 0 ? 0 : (ownedCount + 1) / 2;

    /// <summary>Every slot unlocked (bit i = 0-based slot i).</summary>
    public const int AllUnlocked = (1 << BoardSlotCount) - 1;

    // boardSlots: owned board cards and the 0-based slots their copies sit in.
    // unlockedMask: bit i = 0-based slot i is open; null (unreadable) gives no slot.
    public static TenWinPlacement? Recommend(
        IReadOnlyList<TenWinBuild> heroBuilds,
        IEnumerable<Guid> owned,
        Guid candidate,
        IReadOnlyDictionary<Guid, IReadOnlyCollection<int>>? boardSlots,
        int? unlockedMask
    )
    {
        if (candidate == Guid.Empty || heroBuilds.Count == 0 || unlockedMask is not { } mask)
            return null;
        var ownedSet = new HashSet<Guid>(owned.Where(id => id != Guid.Empty));
        ownedSet.Remove(candidate);
        var minimum = MinimumOverlap(ownedSet.Count);

        TenWinBuild? best = null;
        var bestOverlap = -1;
        foreach (var build in heroBuilds)
        {
            if (!build.TemplateIdSet.Contains(candidate) || SlotOf(build, candidate) == null)
                continue;
            var overlap = build.TemplateIdSet.Count(ownedSet.Contains);
            if (overlap < minimum)
                continue;
            if (best == null || Better(build, overlap, best, bestOverlap))
                (best, bestOverlap) = (build, overlap);
        }
        if (best == null)
            return null;

        var layout = new List<(Guid Id, int Slot, int Size)>();
        foreach (var item in best.Layout)
        {
            if (item.TemplateId == Guid.Empty || item.Slot is not { } slot)
                continue;
            var size = Math.Max(1, item.Size ?? 1);
            if (slot < 0 || slot + size > BoardSlotCount)
                return null; // A layout that does not fit ten slots cannot be shown.
            layout.Add((item.TemplateId, slot, size));
        }
        var placed = FitToUnlocked(layout, mask);
        if (!placed.Any(item => item.Id == candidate))
            return null; // No open run long enough for the card to buy.

        var cards = placed
            .Select(item => new TenWinPlacementCard(
                item.Id,
                item.Slot,
                item.Size,
                item.Id == candidate ? TenWinPlacementCardState.Buy
                    : ownedSet.Contains(item.Id) ? TenWinPlacementCardState.Owned
                    : TenWinPlacementCardState.Missing,
                boardSlots != null && boardSlots.TryGetValue(item.Id, out var at)
                    ? at
                    : Array.Empty<int>()
            ))
            .ToList();
        var target = cards.First(card => card.TemplateId == candidate);
        return new TenWinPlacement(best, candidate, target.Slot, target.Size, bestOverlap, cards);
    }

    /// <summary>
    /// The reference slots when they are all open. Otherwise the reference left-to-right order is
    /// kept and each card takes the first open run of its size after the previous card; cards
    /// with no such run are left out.
    /// </summary>
    public static IReadOnlyList<(Guid Id, int Slot, int Size)> FitToUnlocked(
        IReadOnlyList<(Guid Id, int Slot, int Size)> layout,
        int unlockedMask
    )
    {
        bool Open(int slot) => slot < BoardSlotCount && (unlockedMask & (1 << slot)) != 0;
        bool RunOpen(int start, int size) => Enumerable.Range(start, size).All(Open);

        var ordered = layout.OrderBy(item => item.Slot).ToArray();
        if (ordered.All(item => RunOpen(item.Slot, item.Size)))
            return ordered;
        var result = new List<(Guid, int, int)>();
        var cursor = 0;
        foreach (var item in ordered)
        {
            var start = cursor;
            while (start + item.Size <= BoardSlotCount && !RunOpen(start, item.Size))
                start++;
            if (start + item.Size > BoardSlotCount)
                continue;
            result.Add((item.Id, start, item.Size));
            cursor = start + item.Size;
        }
        return result;
    }

    // More shared cards first, then the larger sample, then the higher ten-win rate.
    private static bool Better(TenWinBuild build, int overlap, TenWinBuild best, int bestOverlap)
    {
        if (overlap != bestOverlap)
            return overlap > bestOverlap;
        if (build.Stats.CompletedRunCount != best.Stats.CompletedRunCount)
            return build.Stats.CompletedRunCount > best.Stats.CompletedRunCount;
        var rate = build.Stats.TenWinRateBps ?? -1;
        var bestRate = best.Stats.TenWinRateBps ?? -1;
        if (rate != bestRate)
            return rate > bestRate;
        return build.BuildId < best.BuildId;
    }

    private static int? SlotOf(TenWinBuild build, Guid templateId) =>
        build.Layout.FirstOrDefault(item => item.TemplateId == templateId)?.Slot;

    /// <summary>"3" or "3-4" for a two-slot card (1-based).</summary>
    public static string SlotLabel(int slot, int size) =>
        size <= 1 ? (slot + 1).ToString(CultureInfo.InvariantCulture) : $"{slot + 1}-{slot + size}";

    /// <summary>Badge text: "42% · slot 3".</summary>
    public static string BadgeText(int percent, TenWinPlacement placement) =>
        $"{percent}% · "
        + string.Format(
            CultureInfo.InvariantCulture,
            L.Resolve(
                new LocalizedTextSet(
                    "slot {0}",
                    "第{0}格",
                    null,
                    "Platz {0}",
                    "espaço {0}",
                    "{0}번 칸",
                    "slot {0}"
                )
            ),
            SlotLabel(placement.Slot, placement.Size)
        );

    /// <summary>One panel line: the reference build, the shared count and the moves.</summary>
    public static string Describe(TenWinPlacement placement, Func<Guid, string> nameOf)
    {
        var header = string.Format(
            CultureInfo.InvariantCulture,
            L.Resolve(
                new LocalizedTextSet(
                    "Ten-win layout · shares {0} owned · {1}/{2} ten-win",
                    "十胜布局 · 共有{0}张 · {1}/{2}十胜",
                    null,
                    "Ten-win layout · shares {0} owned · {1}/{2} ten-win",
                    "Ten-win layout · shares {0} owned · {1}/{2} ten-win",
                    "10승 배치 기준 · 보유 {0}장 겹침 · 10승 {1}/{2}판",
                    "Ten-win layout · shares {0} owned · {1}/{2} ten-win"
                )
            ),
            placement.OverlapCount,
            placement.Build.Stats.TenWinRunCount,
            placement.Build.Stats.CompletedRunCount
        );
        var slots = string.Join(
            " · ",
            placement
                .Cards.OrderBy(card => card.Slot)
                .Select(card =>
                    $"{SlotLabel(card.Slot, card.Size)} {Mark(card.State)}{nameOf(card.TemplateId)}"
                )
        );
        var moves = placement.Cards.Where(card => card.NeedsMove).ToArray();
        var moveText =
            moves.Length == 0
                ? string.Empty
                : "\n"
                    + L.Resolve(
                        new LocalizedTextSet("Move", "移动", null, "Move", "Move", "옮길 칸", "Move")
                    )
                    + ": "
                    + string.Join(
                        " · ",
                        moves.Select(card =>
                            $"{nameOf(card.TemplateId)} {card.CurrentSlot!.Value + 1}→{SlotLabel(card.Slot, card.Size)}"
                        )
                    );
        return $"{header}\n{slots}{moveText}";
    }

    // Text marks: the panel font may not carry symbol glyphs.
    private static string Mark(TenWinPlacementCardState state) =>
        "["
        + L.Resolve(
            state switch
            {
                TenWinPlacementCardState.Owned => new LocalizedTextSet(
                    "have", "已有", null, "have", "have", "보유", "have"
                ),
                TenWinPlacementCardState.Buy => new LocalizedTextSet(
                    "buy", "购买", null, "buy", "buy", "구매", "buy"
                ),
                _ => new LocalizedTextSet("need", "缺少", null, "need", "need", "없음", "need"),
            }
        )
        + "]";
}
