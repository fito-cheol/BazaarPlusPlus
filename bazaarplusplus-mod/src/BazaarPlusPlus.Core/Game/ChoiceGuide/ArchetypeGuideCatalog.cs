#nullable enable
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

    /// <summary>
    /// Major axes per hero, in display order. Each build sits on exactly one axis: rules are
    /// tried by ascending Priority and the first match wins; Priority 9 is the hero's fallback.
    /// </summary>
    public static IReadOnlyList<(
        CardHero Hero,
        string Axis,
        int Priority,
        Func<ArchetypeBuild, bool> Matches
    )> MajorAxes { get; } =
        new (CardHero, string, int, Func<ArchetypeBuild, bool>)[]
        {
            (CardHero.Mak, "Relic · Burn/Poison", 9, _ => true),
            (CardHero.Mak, "Relic · Weapon/Slow", 2, b => Has(b, "Weapon") || Has(b, "Slow")),
            (CardHero.Mak, "Weapon · Crit", 1, b => Has(b, "Crit")),
            (CardHero.TheDragons, "Slow · Tempo", 1, b => Has(b, "Slow")),
            (CardHero.TheDragons, "Burn · Instrument/Tempo", 9, _ => true),
        };

    private static bool Has(ArchetypeBuild build, string tag) => build.Archetypes.Contains(tag);

    /// <summary>The single major axis a build belongs to.</summary>
    public static string AxisOf(ArchetypeBuild build) =>
        MajorAxes
            .Where(a => a.Hero == build.Hero)
            .OrderBy(a => a.Priority)
            .Where(a => a.Matches(build))
            .Select(a => a.Axis)
            .FirstOrDefault()
        ?? string.Join("/", build.Archetypes);

    public static IReadOnlyList<ArchetypeAxis> AxesFor(CardHero hero) =>
        MajorAxes
            .Where(a => a.Hero == hero)
            .Select(a =>
            {
                var builds = Builds.Where(b => b.Hero == hero && AxisOf(b) == a.Axis).ToArray();
                return new ArchetypeAxis(
                    hero,
                    a.Axis,
                    builds,
                    SharedItems(builds),
                    EarlyPickPriority(builds)
                );
            })
            .Where(a => a.Builds.Count > 0)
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

    public static string BuildHtml() => BuildHtml(_ => null, out _);

    /// <summary>
    /// Single-file HTML guide. <paramref name="artDataUri"/> maps an item name to an embedded
    /// image (data URI) or null; items without art fall back to a name tile and are listed in
    /// <paramref name="missingArt"/>. No image is ever invented.
    /// </summary>
    public static string BuildHtml(
        Func<string, string?> artDataUri,
        out IReadOnlyList<string> missingArt
    )
    {
        if (artDataUri == null)
            throw new ArgumentNullException(nameof(artDataUri));
        var missing = new List<string>();
        var cache = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? Art(string item)
        {
            if (!cache.TryGetValue(item, out var uri))
            {
                uri = artDataUri(item);
                cache[item] = uri;
                if (uri == null)
                    missing.Add(item);
            }
            return uri;
        }

        var sb = new StringBuilder();
        sb.AppendLine("<!DOCTYPE html><html lang=\"ko\"><head><meta charset=\"utf-8\">");
        sb.AppendLine("<title>Archetype Guide (practice)</title><style>");
        sb.AppendLine(
            "body{font-family:sans-serif;background:#120f1c;color:#eee;margin:24px}"
                + "h2{border-bottom:1px solid #4a3f6e;padding-bottom:4px}"
                + ".axis{margin:22px 0;background:#1b1629;border:1px solid #3a3058;border-radius:14px;padding:14px}"
                + ".builds{display:grid;grid-template-columns:repeat(auto-fill,minmax(340px,1fr));gap:14px}"
                + ".build{background:#241e36;border:1px solid #6e5fa0;border-radius:12px;padding:12px}"
                + ".items{display:flex;flex-wrap:wrap;gap:8px;margin-top:10px}"
                + ".item{width:84px;text-align:center;font-size:12px;position:relative}"
                + ".item img{width:84px;height:84px;object-fit:cover;border-radius:10px;border:3px solid #3a3258;display:block;background:#0c0a14}"
                + ".item .name{margin-top:4px;line-height:1.2}"
                + ".item .noart{width:84px;height:84px;border-radius:10px;border:3px solid #3a3258;display:flex;align-items:center;justify-content:center;background:#3a3258;padding:4px;box-sizing:border-box}"
                + ".item.shared img,.item.shared .noart{border-color:#ffc83c;box-shadow:0 0 8px #ffc83c88}"
                + ".item.core .name{font-weight:700;color:#fff}.item.core::after{content:'CORE';position:absolute;top:4px;left:4px;background:#7a5cff;color:#fff;font-size:9px;font-weight:700;padding:1px 4px;border-radius:4px}"
                + ".meta{color:#c9c9dc;font-size:13px}"
                + ".chip{display:inline-block;border:1px solid #ffc83c;color:#ffc83c;border-radius:999px;padding:1px 8px;margin:2px;font-size:12px}"
                + ".chip.arch{border-color:#8fb3ff;color:#8fb3ff}"
                + ".stats{display:flex;gap:12px;margin:6px 0}.stats b{color:#ffc83c}"
        );
        sb.AppendLine("</style></head><body>");
        sb.AppendLine("<h1>Season 20 Archetype Guide</h1>");
        sb.AppendLine(
            "<p class=\"meta\">Practice/review only. Live ranked advice disabled. "
                + "Gold frame = shared item on this axis · CORE = build core item.</p>"
        );
        foreach (var hero in new[] { CardHero.Mak, CardHero.TheDragons })
        {
            sb.AppendLine("<h2>" + Esc(HeroLabel(hero)) + "</h2>");
            foreach (var axis in AxesFor(hero))
            {
                sb.AppendLine("<section class=\"axis\">");
                sb.AppendLine("<h3>" + Esc(axis.Archetype) + " axis</h3>");
                sb.AppendLine(
                    "<p class=\"meta\">Early picks: "
                        + string.Join(
                            "",
                            axis.EarlyPickPriority.Select(i =>
                                $"<span class=\"chip\">{Esc(i)}</span>"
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
                            $"<div class=\"stats meta\"><span><b>{build.AvgWins:0.00}</b> avg wins</span><span><b>{build.TenWinRatePercent:0}%</b> 10-win</span><span><b>{build.Runs}</b> runs</span></div>"
                        )
                    );
                    sb.AppendLine(
                        "<div>"
                            + string.Join(
                                "",
                                build.Archetypes.Select(a =>
                                    $"<span class=\"chip arch\">{Esc(a)}</span>"
                                )
                            )
                            + "</div>"
                    );
                    sb.AppendLine("<div class=\"items\">");
                    foreach (var item in build.CoreItems)
                        sb.AppendLine(Tile(item, core: true, shared.Contains(item), Art(item)));
                    foreach (var item in build.FlexItems.Where(i => !build.CoreItems.Contains(i)))
                        sb.AppendLine(Tile(item, core: false, shared.Contains(item), Art(item)));
                    sb.AppendLine("</div></div>");
                }
                sb.AppendLine("</div></section>");
            }
        }
        if (missing.Count > 0)
            sb.AppendLine(
                "<p class=\"meta\">No card art found for: "
                    + string.Join(", ", missing.Select(Esc))
                    + "</p>"
            );
        sb.AppendLine("</body></html>");
        missingArt = missing.ToArray();
        return sb.ToString();
    }

    private static string Tile(string item, bool core, bool shared, string? art) =>
        $"<div class=\"item{(core ? " core" : "")}{(shared ? " shared" : "")}\">"
        + (
            art != null
                ? $"<img src=\"{Esc(art)}\" alt=\"{Esc(item)}\">"
                : $"<div class=\"noart\">{Esc(item)}</div>"
        )
        + $"<div class=\"name\">{Esc(item)}</div></div>";

    public static string HeroLabel(CardHero hero) =>
        hero == CardHero.TheDragons ? "The Dragons" : hero.ToString();

    // Escapes only markup characters so names like "Relic · Weapon" stay readable in the file.
    private static string Esc(string value) =>
        value
            .Replace("&", "&amp;")
            .Replace("<", "&lt;")
            .Replace(">", "&gt;")
            .Replace("\"", "&quot;")
            .Replace("'", "&#39;");
}
