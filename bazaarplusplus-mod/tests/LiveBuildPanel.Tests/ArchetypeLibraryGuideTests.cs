using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Cards.ItemBoards;
using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.Game.LiveBuildPanel.Data;
using BazaarPlusPlus.Localization;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class ArchetypeLibraryGuideTests
{
    public ArchetypeLibraryGuideTests() =>
        L.Install(() => "en", () => BppChineseLocaleMode.Mainland);

    // Fake card pool: tags per item.
    private static readonly Guid Tuba = G(1),
        Bass = G(2),
        Keytar = G(3),
        Organ = G(4);
    private static readonly Guid Torch = G(5),
        Censer = G(6),
        Thurible = G(7);
    private static readonly Guid Drone = G(8),
        Jammer = G(9),
        Skirt = G(10);

    private static Guid G(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static readonly Dictionary<Guid, string[]> Tags = new()
    {
        [Tuba] = new[] { "Instrument", "Slow" },
        [Bass] = new[] { "Instrument", "Slow", "Weapon" },
        [Keytar] = new[] { "Instrument", "Burn" },
        [Organ] = new[] { "Instrument", "Burn" },
        [Torch] = new[] { "Relic", "Burn" },
        [Censer] = new[] { "Relic", "Burn", "Damage" },
        [Thurible] = new[] { "Relic", "Burn" },
        [Drone] = new[] { "Drone", "Tech" },
        [Jammer] = new[] { "Drone", "Tech", "Slow" },
        [Skirt] = new[] { "Apparel" },
    };

    private static IReadOnlyCollection<string> TagsOf(Guid id) =>
        Tags.TryGetValue(id, out var t) ? t : Array.Empty<string>();

    private static LibraryBuild B(int id, int tenWins, int runs, params Guid[] items) =>
        new(id, items, runs, tenWins, runs == 0 ? null : tenWins * 10000 / runs);

    private static LibraryBuild[] Library() =>
        new[]
        {
            B(1, 40, 100, Tuba, Bass, Skirt),
            B(2, 15, 50, Tuba, Bass, Jammer),
            B(3, 30, 60, Keytar, Organ, Tuba),
            B(4, 20, 40, Keytar, Organ),
            B(5, 25, 50, Torch, Censer, Thurible),
            B(6, 5, 30, Drone, Jammer),
            B(7, 1, 9, Skirt),
        };

    [Fact]
    public void BuildsSplitIntoTagAxesWithoutDuplicates()
    {
        var axes = ArchetypeLibraryGuide.Classify(Library(), TagsOf);
        var placed = axes.SelectMany(a => a.Builds.Select(b => b.BuildId)).ToArray();
        Check.Equal(Library().Length, placed.Length, "Every build is placed.");
        Check.Equal(placed.Length, placed.Distinct().Count(), "No build appears on two axes.");

        var byName = axes.ToDictionary(a => a.Name);
        Check.That(
            byName.ContainsKey("Slow · Instrument"),
            "Tuba/Bass builds form a Slow · Instrument axis."
        );
        Check.That(
            byName.ContainsKey("Burn · Instrument"),
            "Keytar/Organ builds form a separate Burn axis."
        );
        Check.That(byName.ContainsKey("Relic · Burn"), "Relic burn build gets its own axis.");
        Check.That(
            byName.ContainsKey(ArchetypeLibraryGuide.MixedAxis),
            "Untagged build falls into Mixed."
        );
        Check.That(!byName.Keys.Any(k => k.Contains("Damage")), "Generic tags never name an axis.");
    }

    [Fact]
    public void AxisBuildsSortByTenWinRunsAndMarkSharedCore()
    {
        var axis = ArchetypeLibraryGuide
            .Classify(Library(), TagsOf)
            .Single(a => a.Name == "Slow · Instrument");
        Check.Equal(1, axis.Builds[0].BuildId, "Most ten-win runs first.");
        Check.That(
            axis.SharedItems.Contains(Tuba) && axis.CoreItems.Contains(Tuba),
            "Tuba is shared core."
        );
        Check.Equal(
            CardTier.Diamond,
            ArchetypeLibraryPages.TierFor(axis, Tuba),
            "Core drawn diamond."
        );
        Check.Equal(
            CardTier.Bronze,
            ArchetypeLibraryPages.TierFor(axis, Skirt),
            "One-off item drawn bronze."
        );
    }

    [Fact]
    public void CurrentItemsRankReachableAxesFirst()
    {
        var noLive = ArchetypeLibraryGuide.Classify(Library(), TagsOf);
        Check.Equal("Slow · Instrument", noLive[0].Name, "Without items, most ten-win runs leads.");

        var live = new[] { Keytar, Torch, Thurible };
        var axes = ArchetypeLibraryGuide.Classify(Library(), TagsOf, live);
        Check.Equal(
            "Relic · Burn",
            axes[0].Name,
            "Two owned relic items put the relic axis first."
        );
        Check.Equal(2, axes[0].OwnedItems.Count, "Owned overlap counted.");
        Check.Equal(
            "Burn · Instrument",
            axes[1].Name,
            "Keytar keeps the burn instrument axis next."
        );
        Check.That(axes.Count(a => a.OwnedItems.Count > 0) >= 2, "Several axes stay open at once.");
    }

    [Fact]
    public void PageShowsSelectedBuildAndOtherAxes()
    {
        var live = new[] { Keytar };
        var axes = ArchetypeLibraryGuide.Classify(Library(), TagsOf, live);
        BppItemBoard Project(LibraryBuild b) =>
            new(
                BppItemBoardId.FinalBuild,
                BppItemBoardType.Reference,
                b.TemplateIds.Select(
                        (id, i) =>
                            new BppItemBoardCard
                            {
                                TemplateId = id,
                                Order = i,
                                SourceSocketId = i,
                            }
                    )
                    .ToArray(),
                "x"
            );

        var page = ArchetypeLibraryPages.Build(axes, 0, -1, Project, live);
        Check.Equal(
            axes[0].Builds.Count - 1,
            page.BuildIndex,
            "◀ from the first build wraps to the last."
        );
        Check.That(
            page.Rows.Select(r => r.Board.Id).SequenceEqual(ArchetypeGuidePages.RowIds),
            "Four panel rows in order."
        );
        Check.That(
            page.Rows[0].Title.StartsWith(axes[0].Name, StringComparison.Ordinal),
            "Top row names the axis."
        );
        Check.That(page.Rows[1].Title.Contains(axes[1].Name), "Next row previews another axis.");
        Check.That(page.OwnedHighlights.Contains(Keytar), "Owned item is highlighted.");
        Check.That(
            page.AxisLines[0].StartsWith("▶ 1.", StringComparison.Ordinal),
            "Selected axis marked in the list."
        );

        var next = ArchetypeLibraryPages.Build(axes, axes.Count, 0, Project, live);
        Check.Equal(0, next.AxisIndex, "Next axis wraps around.");

        var snapshot = ArchetypeGuideSnapshot.ApplyLibrary(
            new LiveBuildPanelSnapshot { Hero = CardHero.TheDragons },
            page
        );
        Check.That(snapshot.GuideActive && snapshot.LibraryGuideActive, "Library guide flags set.");
        Check.That(snapshot.CandidateTemplateIds.Contains(Keytar), "Owned items drawn as markers.");
        Check.Equal(page.BuildCount, snapshot.RecommendationCount, "Pager counts the axis builds.");
        Check.Equal(
            LiveBuildMatchesState.NoRecommendation,
            snapshot.MatchesState,
            "Live advice stays off."
        );
    }
}
