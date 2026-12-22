using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.Game.LiveBuildPanel.Recommendations;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class TenWinPlacementAdvisorTests
{
    private const int All = TenWinPlacementAdvisor.AllUnlocked;

    // 120 = bits 3..6: four open slots, as on day 1.
    private const int Day1 = 120;

    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static readonly Guid A = G(1),
        B = G(2),
        Buy = G(3),
        C = G(4);

    // items: (template, 0-based slot, size)
    private static TenWinBuild Build(
        int id,
        int runs,
        int tenWins,
        params (Guid Id, int Slot, int Size)[] items
    ) =>
        new(
            id,
            items.Select(item => item.Id).ToArray(),
            items
                .Select(item => new TenWinLayoutItem(item.Id, item.Slot, null, null, item.Size))
                .ToArray(),
            new TenWinStats(runs, tenWins, runs == 0 ? null : tenWins * 10000 / runs, null, 0)
        );

    [Fact]
    public void PicksTheBuildSharingMostOwnedCardsThenLargerSample()
    {
        var builds = new[]
        {
            Build(1, 50, 20, (A, 0, 1), (Buy, 1, 1)),
            Build(2, 10, 5, (A, 0, 1), (B, 1, 1), (Buy, 2, 2)),
            Build(3, 40, 10, (A, 3, 1), (B, 4, 1), (Buy, 5, 1)),
            Build(4, 99, 99, (A, 0, 1), (B, 1, 1)), // no candidate
        };

        var placement = TenWinPlacementAdvisor.Recommend(builds, new[] { A, B }, Buy, null, All);

        Assert.NotNull(placement);
        Assert.Equal(3, placement!.Build.BuildId); // overlap 2 ties build 2; 40 runs beat 10
        Assert.Equal(2, placement.OverlapCount);
        Assert.Equal(5, placement.Slot);
    }

    [Fact]
    public void ReportsOneBasedSlotsAndCardSize()
    {
        var builds = new[] { Build(1, 10, 5, (A, 0, 1), (Buy, 2, 2)) };

        var placement = TenWinPlacementAdvisor.Recommend(builds, new[] { A }, Buy, null, All)!;

        Assert.Equal(2, placement.Size);
        Assert.Equal("3-4", TenWinPlacementAdvisor.SlotLabel(placement.Slot, placement.Size));
        Assert.Equal("1", TenWinPlacementAdvisor.SlotLabel(0, 1));
        Assert.Contains("3-4", TenWinPlacementAdvisor.BadgeText(42, placement));
        Assert.StartsWith("42% · ", TenWinPlacementAdvisor.BadgeText(42, placement));
    }

    [Fact]
    public void MarksCardStatesAndMoves()
    {
        var builds = new[] { Build(1, 10, 5, (A, 4, 1), (Buy, 0, 1), (C, 1, 1)) };
        var board = new Dictionary<Guid, IReadOnlyCollection<int>> { [A] = new[] { 0 } };

        var placement = TenWinPlacementAdvisor.Recommend(builds, new[] { A }, Buy, board, All)!;

        var byId = placement.Cards.ToDictionary(card => card.TemplateId);
        Assert.Equal(TenWinPlacementCardState.Owned, byId[A].State);
        Assert.True(byId[A].NeedsMove);
        Assert.Equal(TenWinPlacementCardState.Buy, byId[Buy].State);
        Assert.Equal(TenWinPlacementCardState.Missing, byId[C].State);
        Assert.False(byId[C].NeedsMove);
    }

    [Fact]
    public void NoDataGivesNoSlot()
    {
        Assert.Null(TenWinPlacementAdvisor.Recommend(Array.Empty<TenWinBuild>(), new[] { A }, Buy, null, All));
        Assert.Null(
            TenWinPlacementAdvisor.Recommend(new[] { Build(1, 10, 5, (A, 0, 1)) }, new[] { A }, Buy, null, All)
        );
        Assert.Null(
            TenWinPlacementAdvisor.Recommend(
                new[] { Build(1, 10, 5, (Buy, 0, 1)) },
                new[] { A },
                Guid.Empty,
                null,
                All
            )
        );
    }

    [Fact]
    public void TooLittleOverlapGivesNoSlot()
    {
        // Four owned cards need at least two shared; this build shares one.
        var builds = new[] { Build(1, 10, 5, (A, 0, 1), (Buy, 1, 1)) };

        Assert.Equal(2, TenWinPlacementAdvisor.MinimumOverlap(4));
        Assert.Null(TenWinPlacementAdvisor.Recommend(builds, new[] { A, B, C, G(9) }, Buy, null, All));
    }

    [Fact]
    public void NoOwnedCardsStillPlacesTheBuy()
    {
        var builds = new[] { Build(1, 10, 5, (Buy, 6, 1)) };

        var placement = TenWinPlacementAdvisor.Recommend(builds, Array.Empty<Guid>(), Buy, null, All)!;

        Assert.Equal(0, placement.OverlapCount);
        Assert.Equal(6, placement.Slot);
    }

    [Fact]
    public void UnreadableUnlockedSlotsGiveNoSlot()
    {
        var builds = new[] { Build(1, 10, 5, (Buy, 0, 1)) };
        Assert.Null(TenWinPlacementAdvisor.Recommend(builds, Array.Empty<Guid>(), Buy, null, null));
    }

    [Fact]
    public void AllOpenKeepsReferenceSlots()
    {
        var builds = new[] { Build(1, 10, 5, (A, 0, 1), (Buy, 7, 1)) };
        var placement = TenWinPlacementAdvisor.Recommend(builds, new[] { A }, Buy, null, All)!;
        Assert.Equal(7, placement.Slot);
    }

    [Fact]
    public void FourOpenSlotsKeepOrderInsideOpenSlots()
    {
        // Reference: A at 0, Buy at 1; only slots 3..6 are open.
        var builds = new[] { Build(1, 10, 5, (A, 0, 1), (Buy, 1, 1)) };
        var placement = TenWinPlacementAdvisor.Recommend(builds, new[] { A }, Buy, null, Day1)!;
        var byId = placement.Cards.ToDictionary(card => card.TemplateId);
        Assert.Equal(3, byId[A].Slot);
        Assert.Equal(4, placement.Slot);
        Assert.Equal("5", TenWinPlacementAdvisor.SlotLabel(placement.Slot, placement.Size));
    }

    [Fact]
    public void TwoSlotCardNeedsTwoAdjacentOpenSlots()
    {
        // A takes 3..4, the two-slot Buy fits 5..6.
        var builds = new[] { Build(1, 10, 5, (A, 0, 2), (Buy, 2, 2)) };
        var placement = TenWinPlacementAdvisor.Recommend(builds, new[] { A }, Buy, null, Day1)!;
        Assert.Equal(5, placement.Slot);
        Assert.Equal(2, placement.Size);
        Assert.Equal("6-7", TenWinPlacementAdvisor.SlotLabel(placement.Slot, placement.Size));
    }

    [Fact]
    public void NoRoomInOpenSlotsGivesNoSlot()
    {
        // Two two-slot cards before Buy fill all four open slots.
        var builds = new[] { Build(1, 10, 5, (A, 0, 2), (B, 2, 2), (Buy, 4, 1)) };
        Assert.Null(TenWinPlacementAdvisor.Recommend(builds, new[] { A, B }, Buy, null, Day1));
    }

    [Fact]
    public void DuplicateCopyAlreadyInPlaceNeedsNoMove()
    {
        var builds = new[] { Build(1, 10, 5, (A, 2, 1), (Buy, 0, 1)) };
        var board = new Dictionary<Guid, IReadOnlyCollection<int>> { [A] = new[] { 5, 2 } };
        var placement = TenWinPlacementAdvisor.Recommend(builds, new[] { A }, Buy, board, All)!;
        Assert.False(placement.Cards.Single(card => card.TemplateId == A).NeedsMove);
    }

    [Fact]
    public void StatusIsOneLineWithBuySlotMissingCountAndMoves()
    {
        var builds = new[] { Build(1, 40, 12, (A, 4, 1), (Buy, 0, 1), (C, 1, 1)) };
        var board = new Dictionary<Guid, IReadOnlyCollection<int>> { [A] = new[] { 0 } };
        var placement = TenWinPlacementAdvisor.Recommend(builds, new[] { A }, Buy, board, All)!;

        var status = TenWinPlacementAdvisor.Status(placement, id => id == A ? "Dagger" : "X");
        var title = TenWinPlacementAdvisor.Title(placement);

        Assert.DoesNotContain("\n", status);
        Assert.DoesNotContain("\n", title);
        Assert.Contains("Dagger 1→5", status);
        Assert.Contains("12/40", title);
    }
}
