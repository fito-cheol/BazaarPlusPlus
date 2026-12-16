using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Cards.ItemBoards;
using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.Game.LiveBuildPanel.Data;
using BazaarPlusPlus.Localization;
using Xunit;

namespace LiveBuildPanel.Tests;

public sealed class ArchetypeGuidePanelTests
{
    public ArchetypeGuidePanelTests() => L.Install(() => "en", () => BppChineseLocaleMode.Mainland);

    // Deterministic fake catalog: every name resolves, "Library" is large, "Tuba" is medium.
    private static ArchetypeGuideCard? Resolve(string name) =>
        new ArchetypeGuideCard(
            NameId(name),
            name switch
            {
                "Library" => CardSize.Large,
                "Tuba" => CardSize.Medium,
                _ => CardSize.Small,
            }
        );

    private static Guid NameId(string name)
    {
        var bytes = new byte[16];
        var hash = name.GetHashCode(StringComparison.Ordinal);
        BitConverter.GetBytes(hash).CopyTo(bytes, 0);
        bytes[15] = 1;
        return new Guid(bytes);
    }

    [Fact]
    public void CurrentHeroComesFirst()
    {
        var pages = ArchetypeGuidePages.Build(CardHero.TheDragons, Resolve);
        Check.Equal(
            CardHero.TheDragons,
            pages[0].Hero,
            "Dragons run should open on a Dragons page."
        );
        Check.That(
            pages.Any(p => p.Hero == CardHero.Mak),
            "Other guide hero should still be browsable."
        );

        var other = ArchetypeGuidePages.Build(CardHero.Vanessa, Resolve);
        Check.Equal(CardHero.Mak, other[0].Hero, "Uncovered hero falls back to catalog order.");
    }

    [Fact]
    public void EveryAxisBuildAppearsOnceInFixedRowSlots()
    {
        var pages = ArchetypeGuidePages.Build(null, Resolve);
        foreach (var page in pages)
        {
            Check.Equal(4, page.Rows.Count, "Each page fills the panel's four rows.");
            Check.That(
                page.Rows.Select(r => r.Board.Id).SequenceEqual(ArchetypeGuidePages.RowIds),
                "Rows keep the panel's board ids in order."
            );
            Check.That(
                page.Rows.All(r => r.Board.Type == BppItemBoardType.Reference),
                "Guide rows are reference boards, so candidates cannot be toggled."
            );
        }

        foreach (var hero in ArchetypeGuidePages.GuideHeroes)
        foreach (var axis in ArchetypeGuideCatalog.AxesFor(hero))
        {
            var titles = pages
                .Where(p => p.Hero == hero && p.Archetype == axis.Archetype)
                .SelectMany(p => p.Rows.Skip(1))
                .Select(r => r.Title)
                .Where(t => t.Length > 0)
                .ToArray();
            Check.Equal(axis.Builds.Count, titles.Length, $"{hero}/{axis.Archetype} build rows.");
            foreach (var build in axis.Builds)
                Check.That(
                    titles.Contains(ArchetypeGuidePages.BuildTitle(build)),
                    $"{build.Name} should be shown on its {axis.Archetype} axis."
                );
        }
    }

    [Fact]
    public void BuildRowMapsItemsToTemplatesWithTierMeaning()
    {
        var pages = ArchetypeGuidePages.Build(CardHero.Mak, Resolve);
        var relic = pages.First(p =>
            p.Hero == CardHero.Mak && p.Archetype == "Relic · Burn/Poison"
        );
        var torchRow = relic
            .Rows.Skip(1)
            .First(r => r.Title.StartsWith("Eternal Torch", StringComparison.Ordinal));

        Check.Equal(
            NameId("Eternal Torch"),
            torchRow.Board.Cards[0].TemplateId,
            "Core item first."
        );
        var shared = new HashSet<string>(relic.SharedItems);
        Check.That(
            shared.Contains("Blank Slate"),
            "Blank Slate is shared on Mak's Relic · Burn/Poison axis."
        );
        var slate = torchRow.Board.Cards.First(c => c.TemplateId == NameId("Blank Slate"));
        Check.Equal(CardTier.Gold, slate.Tier, "Shared item is drawn gold.");

        var library = torchRow.Board.Cards.First(c => c.TemplateId == NameId("Library"));
        Check.Equal(3, library.Span, "Large item spans three sockets.");
        Check.That(
            torchRow.Board.Cards.Sum(c => c.Span) <= 10,
            "A row never exceeds the ten-socket carpet."
        );
    }

    [Fact]
    public void EarlyPickRowFollowsCatalogPriority()
    {
        var pages = ArchetypeGuidePages.Build(CardHero.Mak, Resolve);
        var relicAxis = ArchetypeGuideCatalog
            .AxesFor(CardHero.Mak)
            .First(a => a.Archetype == "Relic · Burn/Poison");
        var first = pages.First(p =>
            p.Hero == CardHero.Mak && p.Archetype == "Relic · Burn/Poison"
        );
        Check.Equal(
            NameId(relicAxis.EarlyPickPriority[0]),
            first.Rows[0].Board.Cards[0].TemplateId,
            "The top row starts with the axis's first early pick."
        );
    }

    [Fact]
    public void UnresolvedNamesAreReportedNotInvented()
    {
        var pages = ArchetypeGuidePages.Build(
            CardHero.Mak,
            name => name == "Life Conduit" ? null : Resolve(name)
        );
        var page = pages.First(p => p.Rows.Any(r => r.Items.Contains("Life Conduit")));
        Check.That(page.MissingItems.Contains("Life Conduit"), "Missing card is listed.");
        Check.That(
            page.Rows.SelectMany(r => r.Board.Cards).All(c => c.TemplateId != Guid.Empty),
            "No empty template ids reach the native preview."
        );
        Check.That(
            ArchetypeGuideSnapshot.Guidance(page).Contains("No card art: Life Conduit"),
            "Sidebar names the item without art."
        );
    }

    [Fact]
    public void SnapshotSwapsRowsAndDisablesLiveAdvice()
    {
        var live = new LiveBuildPanelSnapshot
        {
            Hero = CardHero.Mak,
            MatchesState = LiveBuildMatchesState.HasRecommendation,
            RecommendationCount = 5,
            CandidateTemplateIds = new[] { Guid.NewGuid() },
        };
        var pages = ArchetypeGuidePages.Build(CardHero.Mak, Resolve);

        var guide = ArchetypeGuideSnapshot.Apply(live, pages, -1);
        Check.That(guide.GuideActive, "Guide flag set.");
        Check.Equal(
            pages.Count - 1,
            guide.RecommendationIndex,
            "Previous from page 1 wraps to the last page."
        );
        Check.Equal(pages.Count, guide.RecommendationCount, "Pager counts guide pages.");
        Check.Equal(
            LiveBuildMatchesState.NoRecommendation,
            guide.MatchesState,
            "Live recommendation hidden."
        );
        Check.Equal(0, guide.CandidateTemplateIds.Count, "No live candidates in the guide.");
        Check.That(
            guide
                .Rows.Select(r => r.Board.Signature)
                .SequenceEqual(pages[^1].Rows.Select(r => r.Board.Signature)),
            "Rows come from the guide page."
        );
        Check.Equal("Back to ten-win builds", guide.GuideButtonText, "Button returns to builds.");

        var normal = ArchetypeGuideSnapshot.WithGuideButton(live);
        Check.That(!normal.GuideActive, "Normal view stays live.");
        Check.Equal(
            LiveBuildMatchesState.HasRecommendation,
            normal.MatchesState,
            "Live state kept."
        );
        Check.Equal("Archetype guide", normal.GuideButtonText, "Button opens the guide.");
        Check.That(
            normal.Rows.Select(r => r.Board).SequenceEqual(live.Rows.Select(r => r.Board)),
            "Live rows unchanged."
        );

        var loading = ArchetypeGuideSnapshot.Apply(live, null, 0);
        Check.Equal(4, loading.Rows.Length, "Loading view keeps four empty rows.");
        Check.That(loading.Rows.All(r => r.Board.Cards.Count == 0), "Nothing drawn while loading.");
    }
}
