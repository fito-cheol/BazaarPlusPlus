#nullable enable
using System.Net;
using System.Text;
using BazaarPlusPlus.Core.Cards;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>
/// Season 20 archetype-axis build catalog (practice/review visualization only).
/// Builds are grouped hero -> archetype axis -> builds so shared early-pick items
/// across builds on the same axis are visible. Stats are BazaarHub Season 20
/// snapshots checked 2026-12-16; they are not calibrated win probabilities.
/// </summary>
public sealed class ArchetypeBuild
{
    public ArchetypeBuild(
        CardHero hero,
        string name,
        double avgWins,
        double tenWinRatePercent,
        int runs,
        string[] coreItems,
        string[] flexItems,
        string[] archetypes
    )
    {
        Hero = hero;
        Name = name;
        AvgWins = avgWins;
        TenWinRatePercent = tenWinRatePercent;
        Runs = runs;
        CoreItems = coreItems;
        FlexItems = flexItems;
        Archetypes = archetypes;
    }

    public CardHero Hero { get; }
    public string Name { get; }
    public double AvgWins { get; }
    public double TenWinRatePercent { get; }
    public int Runs { get; }
    public IReadOnlyList<string> CoreItems { get; }
    public IReadOnlyList<string> FlexItems { get; }
    public IReadOnlyList<string> Archetypes { get; }
    public IEnumerable<string> AllItems => CoreItems.Concat(FlexItems);
}

public sealed class ArchetypeAxis
{
    public ArchetypeAxis(
        CardHero hero,
        string archetype,
        IReadOnlyList<ArchetypeBuild> builds,
        IReadOnlyList<string> sharedItems,
        IReadOnlyList<string> earlyPickPriority
    )
    {
        Hero = hero;
        Archetype = archetype;
        Builds = builds;
        SharedItems = sharedItems;
        EarlyPickPriority = earlyPickPriority;
    }

    public CardHero Hero { get; }
    public string Archetype { get; }
    public IReadOnlyList<ArchetypeBuild> Builds { get; }
    public IReadOnlyList<string> SharedItems { get; }
    public IReadOnlyList<string> EarlyPickPriority { get; }
}

public static class ArchetypeGuideCatalog
{
    public static IReadOnlyList<ArchetypeBuild> Builds { get; } =
        new[]
        {
            B(
                CardHero.Mak,
                "Eternal Torch",
                7.52,
                45,
                163,
                new[] { "Eternal Torch", "Blank Slate" },
                new[] { "Thurible", "Library", "Sunlight Vault" },
                new[] { "Burn", "Relic" }
            ),
            B(
                CardHero.Mak,
                "Life Conduit",
                8.19,
                39,
                26,
                new[] { "Life Conduit" },
                new[] { "Blank Slate", "Thurible", "Tomb of the Ancients", "Library" },
                new[] { "Burn", "Poison", "Relic", "Regen" }
            ),
            B(
                CardHero.Mak,
                "Soul Ring",
                7.54,
                32,
                28,
                new[] { "Soul Ring", "Life Conduit" },
                new[] { "Thurible", "Tomb of the Ancients", "Library" },
                new[] { "Poison", "Relic" }
            ),
            B(
                CardHero.Mak,
                "Blank Slate",
                7.35,
                27,
                82,
                new[] { "Blank Slate", "Earrings" },
                new[] { "Smelling Salts", "Sunlight Vault", "Library", "Flying Potion" },
                new[] { "Burn", "Poison", "Relic" }
            ),
            B(
                CardHero.Mak,
                "Magnus' Femur",
                7.50,
                33,
                40,
                new[] { "Magnus' Femur", "Sands of Time", "Smelling Salts" },
                new[] { "Blank Slate" },
                new[] { "Relic", "Weapon", "Slow" }
            ),
            B(
                CardHero.Mak,
                "Spiked Censer",
                6.86,
                27,
                63,
                new[] { "Spiked Censer", "Life Conduit" },
                new[] { "Blank Slate" },
                new[] { "Relic", "Weapon" }
            ),
            B(
                CardHero.Mak,
                "Sunlight Spear",
                7.07,
                30,
                30,
                new[] { "Sunlight Spear", "Life Conduit" },
                Array.Empty<string>(),
                new[] { "Burn", "Relic" }
            ),
            B(
                CardHero.Mak,
                "Wind Dragon",
                7.85,
                55,
                40,
                new[] { "Wind Dragon" },
                new[] { "Flying Potion", "Basilisk Fang", "Floor Spike", "Scalpel" },
                new[] { "Weapon", "Flying", "Haste", "Crit" }
            ),
            B(
                CardHero.Mak,
                "Runic Double Bow",
                7.73,
                46,
                22,
                new[] { "Runic Double Bow", "Scalpel" },
                new[] { "Letter Opener", "Magic Carpet", "Basilisk Fang", "Runic Potion" },
                new[] { "Weapon", "Crit", "Lifesteal", "Relic" }
            ),
            B(
                CardHero.Mak,
                "Magic Carpet",
                7.19,
                32,
                63,
                new[] { "Magic Carpet" },
                new[] { "Letter Opener", "Scalpel", "Orly", "Runic Double Bow", "Basilisk Fang" },
                new[] { "Weapon", "Crit", "Flying", "Lifesteal" }
            ),
            B(
                CardHero.TheDragons,
                "Bass",
                7.81,
                42,
                31,
                new[] { "Bass", "Tuba" },
                new[]
                {
                    "ISO-Belle",
                    "Cobweb Chibi",
                    "Light Drone",
                    "Jammer",
                    "Star Projector",
                    "Patch",
                },
                new[] { "Instrument", "Weapon", "Slow", "Tempo" }
            ),
            B(
                CardHero.TheDragons,
                "Flame Skirt",
                7.58,
                32,
                31,
                new[] { "Flame Skirt", "Tuba" },
                new[] { "Cobweb Chibi", "ISO-Belle", "Backup Dancer", "Rin Chibi" },
                new[] { "Burn", "Apparel", "Slow", "Haste" }
            ),
            B(
                CardHero.TheDragons,
                "Pipe Organ",
                7.74,
                44,
                34,
                new[] { "Pipe Organ", "Keytar" },
                new[] { "Ignitar", "Maracas", "Tambourine", "Mini Keyboard" },
                new[] { "Instrument", "Burn", "Tempo" }
            ),
        };

    private static ArchetypeBuild B(
        CardHero hero,
        string name,
        double avg,
        double rate,
        int runs,
        string[] core,
        string[] flex,
        string[] arch
    ) => new(hero, name, avg, rate, runs, core, flex, arch);

    public static IReadOnlyList<ArchetypeAxis> AxesFor(CardHero hero) =>
        Builds
            .Where(b => b.Hero == hero)
            .SelectMany(b => b.Archetypes.Select(a => (Archetype: a, Build: b)))
            .GroupBy(x => x.Archetype)
            .Select(g =>
            {
                var builds = g.Select(x => x.Build).Distinct().ToArray();
                return new ArchetypeAxis(
                    hero,
                    g.Key,
                    builds,
                    SharedItems(builds),
                    EarlyPickPriority(builds)
                );
            })
            .OrderByDescending(a => a.Builds.Count)
            .ThenBy(a => a.Archetype, StringComparer.Ordinal)
            .ToArray();

    public static IReadOnlyList<string> HeroSharedItems(CardHero hero) =>
        SharedItems(Builds.Where(b => b.Hero == hero).ToArray());

    /// <summary>Items appearing in at least two of the given builds, most-shared first.</summary>
    public static IReadOnlyList<string> SharedItems(IReadOnlyList<ArchetypeBuild> builds) =>
        builds
            .SelectMany(b => b.AllItems.Distinct())
            .GroupBy(i => i)
            .Where(g => g.Count() >= 2)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Key)
            .ToArray();

    /// <summary>Shared items ranked by build count, then core appearances.</summary>
    public static IReadOnlyList<string> EarlyPickPriority(IReadOnlyList<ArchetypeBuild> builds) =>
        SharedItems(builds)
            .OrderByDescending(item => builds.Count(b => b.AllItems.Contains(item)))
            .ThenByDescending(item => builds.Count(b => b.CoreItems.Contains(item)))
            .ThenBy(item => item, StringComparer.Ordinal)
            .ToArray();

    public static string BuildHtml()
    {
        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"ko\"><head><meta charset=\"utf-8\">");
        sb.AppendLine("<title>Archetype Guide (practice)</title><style>");
        sb.AppendLine(
            "body{font-family:sans-serif;background:#181424;color:#eee;margin:24px}"
                + ".axis{margin:18px 0}.builds{display:flex;flex-wrap:wrap;gap:12px}"
                + ".build{background:#2a243e;border:1px solid #6e5fa0;border-radius:12px;padding:12px;min-width:260px}"
                + ".items{display:flex;flex-wrap:wrap;gap:6px;margin-top:8px}"
                + ".item{background:#3a3258;border-radius:8px;padding:8px 10px;font-size:13px}"
                + ".item.shared{outline:3px solid #ffc83c;font-weight:700}"
                + ".item.core{background:#54457f}.meta{color:#c9c9dc;font-size:13px}"
                + ".tag{display:inline-block;border:1px solid #ffc83c;color:#ffc83c;border-radius:999px;padding:1px 8px;margin:2px;font-size:12px}"
        );
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<h1>Season 20 Archetype Guide</h1>");
        sb.AppendLine(
            "<p class=\"meta\">Practice/review only. Live ranked advice disabled. "
                + "Gold outline = shared item on this archetype axis.</p>"
        );
        foreach (var hero in new[] { CardHero.Mak, CardHero.TheDragons })
        {
            sb.AppendLine("<h2>" + Esc(HeroLabel(hero)) + "</h2>");
            sb.AppendLine(
                "<p class=\"meta\">Hero shared items: "
                    + string.Join(", ", HeroSharedItems(hero).Select(Esc))
                    + "</p>"
            );
            foreach (var axis in AxesFor(hero))
            {
                sb.AppendLine("<section class=\"axis\">");
                sb.AppendLine("<h3>" + Esc(axis.Archetype) + " axis</h3>");
                sb.AppendLine(
                    "<p class=\"meta\">Early picks: "
                        + string.Join(
                            "",
                            axis.EarlyPickPriority.Select(i =>
                                $"<span class=\"tag\">{Esc(i)}</span>"
                            )
                        )
                        + "</p>"
                );
                sb.AppendLine("<div class=\"builds\">");
                var shared = new HashSet<string>(axis.SharedItems);
                foreach (var build in axis.Builds)
                {
                    sb.AppendLine("<div class=\"build\">");
                    sb.AppendLine("<strong>" + Esc(build.Name) + "</strong>");
                    sb.AppendLine(
                        FormattableString.Invariant(
                            $"<div class=\"meta\">{build.AvgWins:0.00} avg wins · {build.TenWinRatePercent:0}% 10-win · {build.Runs} runs · "
                        )
                            + string.Join("/", build.Archetypes.Select(Esc))
                            + "</div>"
                    );
                    sb.AppendLine("<div class=\"items\">");
                    foreach (var item in build.CoreItems)
                        sb.AppendLine(Tile(item, core: true, shared.Contains(item)));
                    foreach (var item in build.FlexItems)
                        sb.AppendLine(Tile(item, core: false, shared.Contains(item)));
                    sb.AppendLine("</div></div>");
                }
                sb.AppendLine("</div></section>");
            }
        }
        sb.AppendLine("</body></html>");
        return sb.ToString();
    }

    private static string Tile(string item, bool core, bool shared) =>
        $"<span class=\"item{(core ? " core" : "")}{(shared ? " shared" : "")}\">{Esc(item)}</span>";

    public static string HeroLabel(CardHero hero) =>
        hero == CardHero.TheDragons ? "The Dragons" : hero.ToString();

    private static string Esc(string value) => WebUtility.HtmlEncode(value);
}
