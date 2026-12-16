#nullable enable
using System.Globalization;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Cards.ItemBoards;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>A catalog item name resolved to a game card template.</summary>
public readonly record struct ArchetypeGuideCard(Guid TemplateId, CardSize Size);

/// <summary>One board row of a guide page: a title and the items drawn on the carpet.</summary>
public sealed class ArchetypeGuideRow
{
    public ArchetypeGuideRow(BppItemBoard board, string title, IReadOnlyList<string> items)
    {
        Board = board;
        Title = title;
        Items = items;
    }

    public BppItemBoard Board { get; }
    public string Title { get; }

    /// <summary>Catalog names in carpet order, before name resolution.</summary>
    public IReadOnlyList<string> Items { get; }
}

/// <summary>
/// One page of the in-game archetype guide: the axis early-pick row, then up to three builds
/// of the same hero/archetype axis. Practice/review only; nothing reads the live shop.
/// </summary>
public sealed class ArchetypeGuidePage
{
    public ArchetypeGuidePage(
        CardHero hero,
        string archetype,
        IReadOnlyList<ArchetypeGuideRow> rows,
        IReadOnlyList<string> sharedItems,
        IReadOnlyList<string> missingItems
    )
    {
        Hero = hero;
        Archetype = archetype;
        Rows = rows;
        SharedItems = sharedItems;
        MissingItems = missingItems;
    }

    public CardHero Hero { get; }
    public string Archetype { get; }
    public IReadOnlyList<ArchetypeGuideRow> Rows { get; }
    public IReadOnlyList<string> SharedItems { get; }
    public IReadOnlyList<string> MissingItems { get; }
}

public static class ArchetypeGuidePages
{
    public const int BuildRowsPerPage = 3;

    /// <summary>Row ids in the panel's top-to-bottom order.</summary>
    public static readonly BppItemBoardId[] RowIds =
    {
        BppItemBoardId.FinalBuild,
        BppItemBoardId.LiveShop,
        BppItemBoardId.LiveStash,
        BppItemBoardId.LiveBoard,
    };

    public static readonly CardHero[] GuideHeroes = { CardHero.Mak, CardHero.TheDragons };

    /// <summary>The current hero first when the catalog covers it, then the rest in catalog order.</summary>
    public static IReadOnlyList<CardHero> HeroOrder(CardHero? current) =>
        current is { } hero && GuideHeroes.Contains(hero)
            ? new[] { hero }.Concat(GuideHeroes.Where(h => h != hero)).ToArray()
            : GuideHeroes;

    public static IReadOnlyList<ArchetypeGuidePage> Build(
        CardHero? currentHero,
        Func<string, ArchetypeGuideCard?> resolve
    )
    {
        if (resolve == null)
            throw new ArgumentNullException(nameof(resolve));

        var pages = new List<ArchetypeGuidePage>();
        foreach (var hero in HeroOrder(currentHero))
        foreach (var axis in ArchetypeGuideCatalog.AxesFor(hero))
        {
            var shared = new HashSet<string>(axis.SharedItems, StringComparer.Ordinal);
            var chunks =
                axis.Builds.Count == 0
                    ? 1
                    : (axis.Builds.Count + BuildRowsPerPage - 1) / BuildRowsPerPage;
            for (var chunk = 0; chunk < chunks; chunk++)
            {
                var missing = new List<string>();
                var rows = new List<ArchetypeGuideRow>();
                var early = EarlyRowItems(axis);
                var pageKey = $"{hero}:{axis.Archetype}:{chunk}";
                rows.Add(
                    Row(
                        RowIds[0],
                        $"{ArchetypeGuideCatalog.HeroLabel(hero)} · {axis.Archetype} axis · early picks"
                            + (chunks > 1 ? $" ({chunk + 1}/{chunks})" : string.Empty),
                        early,
                        _ => CardTier.Gold,
                        resolve,
                        missing,
                        pageKey
                    )
                );
                var builds = axis
                    .Builds.Skip(chunk * BuildRowsPerPage)
                    .Take(BuildRowsPerPage)
                    .ToArray();
                for (var i = 0; i < BuildRowsPerPage; i++)
                {
                    var id = RowIds[i + 1];
                    if (i >= builds.Length)
                    {
                        rows.Add(
                            new ArchetypeGuideRow(
                                new BppItemBoard(
                                    id,
                                    BppItemBoardType.Reference,
                                    Array.Empty<BppItemBoardCard>(),
                                    $"guide:{pageKey}:empty:{i}"
                                ),
                                string.Empty,
                                Array.Empty<string>()
                            )
                        );
                        continue;
                    }
                    var build = builds[i];
                    var core = new HashSet<string>(build.CoreItems, StringComparer.Ordinal);
                    rows.Add(
                        Row(
                            id,
                            BuildTitle(build),
                            build.AllItems.Distinct().ToArray(),
                            item =>
                                shared.Contains(item) ? CardTier.Gold
                                : core.Contains(item) ? CardTier.Silver
                                : CardTier.Bronze,
                            resolve,
                            missing,
                            pageKey
                        )
                    );
                }
                pages.Add(
                    new ArchetypeGuidePage(
                        hero,
                        axis.Archetype,
                        rows,
                        axis.SharedItems,
                        missing.Distinct().ToArray()
                    )
                );
            }
        }
        return pages;
    }

    /// <summary>Early-pick order; an axis with one build falls back to that build's core items.</summary>
    public static IReadOnlyList<string> EarlyRowItems(ArchetypeAxis axis) =>
        axis.EarlyPickPriority.Count > 0
            ? axis.EarlyPickPriority
            : axis.Builds.SelectMany(b => b.CoreItems).Distinct().ToArray();

    public static string BuildTitle(ArchetypeBuild build) =>
        string.Format(
            CultureInfo.InvariantCulture,
            "{0} · {1:0.00} avg wins · {2:0}% 10-win · {3} runs",
            build.Name,
            build.AvgWins,
            build.TenWinRatePercent,
            build.Runs
        );

    private static ArchetypeGuideRow Row(
        BppItemBoardId id,
        string title,
        IReadOnlyList<string> items,
        Func<string, CardTier> tier,
        Func<string, ArchetypeGuideCard?> resolve,
        List<string> missing,
        string pageKey
    )
    {
        var cards = new List<BppItemBoardCard>();
        var used = 0;
        foreach (var item in items)
        {
            if (resolve(item) is not { } card || card.TemplateId == Guid.Empty)
            {
                missing.Add(item);
                continue;
            }
            var span = BppItemBoardSpan.Resolve(card.Size);
            // Ten sockets per carpet; later (lower-priority) items drop off rather than wrap.
            if (used + span > 10)
                continue;
            cards.Add(
                new BppItemBoardCard
                {
                    TemplateId = card.TemplateId,
                    InstanceId = $"guide-{id}-{cards.Count}-{card.TemplateId:N}",
                    Order = cards.Count,
                    Tier = tier(item),
                    Size = card.Size,
                    Span = span,
                    SourceSocketId = used,
                }
            );
            used += span;
        }
        return new ArchetypeGuideRow(
            new BppItemBoard(
                id,
                BppItemBoardType.Reference,
                cards,
                $"guide:{pageKey}:{id}:{string.Join(",", cards.Select(c => c.TemplateId.ToString("N")))}"
            ),
            title,
            items
        );
    }
}
