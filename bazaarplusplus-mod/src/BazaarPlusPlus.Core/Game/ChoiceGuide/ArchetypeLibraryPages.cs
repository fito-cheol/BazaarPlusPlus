#nullable enable
using System.Globalization;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Cards.ItemBoards;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>
/// One panel view of the library guide: the selected axis's selected build on the top row and
/// the best build of the next three axes below, so several archetypes stay visible at once.
/// </summary>
public sealed class ArchetypeLibraryPage
{
    public ArchetypeLibraryPage(
        IReadOnlyList<ArchetypeGuideRow> rows,
        int axisIndex,
        int buildIndex,
        int buildCount,
        IReadOnlyList<string> axisLines,
        IReadOnlyCollection<Guid> ownedHighlights
    )
    {
        Rows = rows;
        AxisIndex = axisIndex;
        BuildIndex = buildIndex;
        BuildCount = buildCount;
        AxisLines = axisLines;
        OwnedHighlights = ownedHighlights;
    }

    public IReadOnlyList<ArchetypeGuideRow> Rows { get; }
    public int AxisIndex { get; }
    public int BuildIndex { get; }
    public int BuildCount { get; }

    /// <summary>Ranked axis summary lines for the sidebar; the selected axis is marked.</summary>
    public IReadOnlyList<string> AxisLines { get; }

    /// <summary>Current items that appear on the shown boards (drawn as Match markers).</summary>
    public IReadOnlyCollection<Guid> OwnedHighlights { get; }
}

public static class ArchetypeLibraryPages
{
    public const int AxisSummaryLines = 8;

    public static int Wrap(int index, int count) =>
        count <= 0 ? 0 : ((index % count) + count) % count;

    public static ArchetypeLibraryPage Build(
        IReadOnlyList<LibraryAxis> axes,
        int axisIndex,
        int buildIndex,
        Func<LibraryBuild, BppItemBoard> project,
        IReadOnlyCollection<Guid>? liveItems = null
    )
    {
        if (axes == null || axes.Count == 0)
            throw new ArgumentException("At least one axis is required.", nameof(axes));
        if (project == null)
            throw new ArgumentNullException(nameof(project));

        var live = new HashSet<Guid>(liveItems ?? Array.Empty<Guid>());
        var a = Wrap(axisIndex, axes.Count);
        var axis = axes[a];
        var b = Wrap(buildIndex, axis.Builds.Count);
        var rows = new List<ArchetypeGuideRow>
        {
            Row(
                ArchetypeGuidePages.RowIds[0],
                axis,
                axis.Builds[b],
                project,
                live,
                $"{axis.Name} · build {b + 1}/{axis.Builds.Count}"
            ),
        };
        for (var i = 1; i < ArchetypeGuidePages.RowIds.Length; i++)
        {
            var id = ArchetypeGuidePages.RowIds[i];
            if (i >= axes.Count)
            {
                rows.Add(
                    new ArchetypeGuideRow(
                        new BppItemBoard(
                            id,
                            BppItemBoardType.Reference,
                            Array.Empty<BppItemBoardCard>(),
                            $"library:empty:{i}"
                        ),
                        string.Empty,
                        Array.Empty<string>()
                    )
                );
                continue;
            }
            var other = axes[Wrap(a + i, axes.Count)];
            rows.Add(
                Row(id, other, other.Builds[0], project, live, $"Also possible: {other.Name}")
            );
        }

        var highlights = rows.SelectMany(r => r.Board.Cards)
            .Select(c => c.TemplateId)
            .Where(live.Contains)
            .Distinct()
            .ToArray();
        return new ArchetypeLibraryPage(
            rows,
            a,
            b,
            axis.Builds.Count,
            AxisLines(axes, a),
            highlights
        );
    }

    public static IReadOnlyList<string> AxisLines(IReadOnlyList<LibraryAxis> axes, int selected) =>
        axes.Take(AxisSummaryLines)
            .Select(
                (axis, i) =>
                    string.Format(
                        CultureInfo.InvariantCulture,
                        "{0}{1}. {2} — have {3} · {4} builds · best {5}",
                        i == selected ? "▶ " : "   ",
                        i + 1,
                        axis.Name,
                        axis.OwnedItems.Count,
                        axis.Builds.Count,
                        Rate(axis.Builds[0])
                    )
            )
            .Concat(
                axes.Count > AxisSummaryLines
                    ? new[] { $"   … {axes.Count - AxisSummaryLines} more axes" }
                    : Array.Empty<string>()
            )
            .ToArray();

    public static string BuildStats(LibraryBuild build) =>
        string.Format(
            CultureInfo.InvariantCulture,
            "{0} 10-win · {1} ten-win runs / {2} runs",
            Rate(build),
            build.TenWinRunCount,
            build.CompletedRunCount
        );

    private static string Rate(LibraryBuild build) =>
        build.TenWinRateBps is { } bps
            ? (bps / 100.0).ToString("0.#", CultureInfo.InvariantCulture) + "%"
            : "n/a";

    /// <summary>Axis core = diamond frame, shared on the axis = gold, other = bronze.</summary>
    public static CardTier TierFor(LibraryAxis axis, Guid templateId) =>
        axis.CoreItems.Contains(templateId) ? CardTier.Diamond
        : axis.SharedItems.Contains(templateId) ? CardTier.Gold
        : CardTier.Bronze;

    private static ArchetypeGuideRow Row(
        BppItemBoardId id,
        LibraryAxis axis,
        LibraryBuild build,
        Func<LibraryBuild, BppItemBoard> project,
        HashSet<Guid> live,
        string head
    )
    {
        var source = project(build);
        var cards = source
            .Cards.Select(card => new BppItemBoardCard
            {
                TemplateId = card.TemplateId,
                InstanceId = card.InstanceId,
                Order = card.Order,
                Tier = TierFor(axis, card.TemplateId),
                Size = card.Size,
                Span = card.Span,
                EnchantmentType = card.EnchantmentType,
                Attributes = card.Attributes,
                SourceSocketId = card.SourceSocketId,
                DisplaySocketId = card.DisplaySocketId,
            })
            .ToArray();
        var have = ArchetypeLibraryGuide.Overlap(build, live);
        var title =
            $"{head} · {BuildStats(build)}" + (have > 0 ? $" · you have {have}" : string.Empty);
        return new ArchetypeGuideRow(
            new BppItemBoard(
                id,
                BppItemBoardType.Reference,
                cards,
                $"library:{axis.Name}:{build.BuildId}:{id}"
            ),
            title,
            build.TemplateIds.Select(t => t.ToString("N")).ToArray()
        );
    }
}
