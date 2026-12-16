#nullable enable
using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace BazaarPlusPlus.Game.ChoiceGuide;

public sealed class ChoiceGuideExportResult
{
    public ChoiceGuideExportResult(
        string exportPath,
        ChoiceGuideResult result,
        string? htmlPath = null
    )
    {
        ExportPath = exportPath;
        Result = result;
        HtmlPath = htmlPath;
    }

    public string ExportPath { get; }

    public string? HtmlPath { get; }

    public ChoiceGuideResult Result { get; }
}

/// <summary>
/// Writes a replay/training choice-guide estimate as JSON under
/// BazaarPlusPlusV6/ChoiceGuide/. Template IDs and corpus estimates only; no account IDs,
/// display names, or instance IDs.
/// </summary>
public sealed class ChoiceGuideExportService
{
    private readonly string _dataRoot;
    private readonly Func<DateTimeOffset> _utcNow;

    private readonly Func<Func<string, string?>> _artResolver;

    public ChoiceGuideExportService(
        string dataRoot,
        Func<DateTimeOffset>? utcNow = null,
        Func<Func<string, string?>>? artResolver = null
    )
    {
        _artResolver =
            artResolver ?? (() => CardCatalogArt.TryLoad() is { } art ? art.DataUri : (_ => null));
        if (string.IsNullOrWhiteSpace(dataRoot))
            throw new ArgumentException("Data root is required.", nameof(dataRoot));
        _dataRoot = dataRoot;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    }

    public ChoiceGuideExportResult Export(ChoiceGuideInput input)
    {
        var result = ChoiceGuideEvaluator.Evaluate(input);
        var createdAt = _utcNow().ToUniversalTime();
        var directory = Path.Combine(_dataRoot, "ChoiceGuide");
        Directory.CreateDirectory(directory);

        var stamp = createdAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var path = Path.Combine(directory, "choice-guide-" + stamp + ".json");
        for (var suffix = 1; File.Exists(path); suffix++)
        {
            path = Path.Combine(
                directory,
                "choice-guide-"
                    + stamp
                    + "-"
                    + suffix.ToString(CultureInfo.InvariantCulture)
                    + ".json"
            );
        }

        File.WriteAllText(
            path,
            BuildJson(result, createdAt),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        );
        var htmlPath = Path.Combine(
            directory,
            "archetype-guide-"
                + Path.GetFileNameWithoutExtension(path).Substring("choice-guide-".Length)
                + ".html"
        );
        File.WriteAllText(
            htmlPath,
            ArchetypeGuideCatalog.BuildHtml(_artResolver(), out _),
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        );
        return new ChoiceGuideExportResult(path, result, htmlPath);
    }

    internal static string BuildJson(ChoiceGuideResult result, DateTimeOffset createdAt)
    {
        var input = result.Input;
        var document = new JObject
        {
            ["schema"] = 1,
            ["mode"] = result.Mode,
            ["live_ranked_advice_enabled"] = result.LiveRankedAdviceEnabled,
            ["created_at"] = createdAt.ToString(
                "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
                CultureInfo.InvariantCulture
            ),
            ["estimate_note"] =
                "estimated_ten_win_rate_percent is a ten-win corpus rate, not a calibrated next-PvP win probability.",
            ["data_source"] =
                "bpp_internal_live_card_reader+run_snapshot_probe+recommendation_repository",
            ["hero"] = input.Hero?.ToString(),
            ["run_basics"] = RunBasicsJson(input.RunBasics),
            ["board_template_ids"] = Ids(input.BoardTemplateIds),
            ["stash_template_ids"] = Ids(input.StashTemplateIds),
            ["shop_template_ids"] = Ids(input.ShopTemplateIds),
            ["actions"] = new JArray(result.Actions.Select(ActionJson)),
            ["archetype_guide"] = ArchetypeGuideJson(),
        };
        return document.ToString(Formatting.Indented) + "\n";
    }

    internal static JObject ArchetypeGuideJson()
    {
        var heroes = new JArray();
        foreach (
            var hero in new[]
            {
                BazaarPlusPlus.Core.Cards.CardHero.Mak,
                BazaarPlusPlus.Core.Cards.CardHero.TheDragons,
            }
        )
        {
            heroes.Add(
                new JObject
                {
                    ["hero"] = ArchetypeGuideCatalog.HeroLabel(hero),
                    ["hero_shared_items"] = new JArray(ArchetypeGuideCatalog.HeroSharedItems(hero)),
                    ["axes"] = new JArray(
                        ArchetypeGuideCatalog
                            .AxesFor(hero)
                            .Select(axis => new JObject
                            {
                                ["archetype"] = axis.Archetype,
                                ["shared_items"] = new JArray(axis.SharedItems),
                                ["early_pick_priority"] = new JArray(axis.EarlyPickPriority),
                                ["builds"] = new JArray(
                                    axis.Builds.Select(build => new JObject
                                    {
                                        ["name"] = build.Name,
                                        ["avg_wins"] = build.AvgWins,
                                        ["ten_win_rate_percent"] = build.TenWinRatePercent,
                                        ["runs"] = build.Runs,
                                        ["archetypes"] = new JArray(build.Archetypes),
                                        ["core_items"] = new JArray(build.CoreItems),
                                        ["flex_items"] = new JArray(build.FlexItems),
                                    })
                                ),
                            })
                    ),
                }
            );
        }
        return new JObject
        {
            ["season"] = 20,
            ["mode"] = "practice_review_only",
            ["live_ranked_advice_enabled"] = false,
            ["heroes"] = heroes,
        };
    }

    private static JObject? RunBasicsJson(ChoiceGuideRunBasics? basics) =>
        basics == null
            ? null
            : new JObject
            {
                ["day"] = basics.Day,
                ["hour"] = basics.Hour,
                ["victories"] = basics.Victories,
                ["losses"] = basics.Losses,
                ["game_mode"] = basics.GameMode,
                ["max_health"] = basics.MaxHealth,
                ["prestige"] = basics.Prestige,
                ["level"] = basics.Level,
                ["income"] = basics.Income,
                ["gold"] = basics.Gold,
            };

    private static JArray Ids(IReadOnlyList<Guid> ids) => new(ids.Select(id => id.ToString("D")));

    private static JObject ActionJson(ChoiceGuideActionEstimate action) =>
        new()
        {
            ["kind"] = action.Kind.ToString(),
            ["template_id"] = action.TemplateId?.ToString("D"),
            ["estimated_ten_win_rate_percent"] = action.EstimatedTenWinRatePercent.HasValue
                ? Math.Round(action.EstimatedTenWinRatePercent.Value, 2)
                : null,
            ["delta_vs_baseline_percentage_points"] = action
                .DeltaVsBaselinePercentagePoints
                .HasValue
                ? Math.Round(action.DeltaVsBaselinePercentagePoints.Value, 2)
                : null,
            ["sample_completed_runs"] = action.SampleCompletedRuns,
            ["confidence"] = action.Confidence.ToString(),
            ["rationale_codes"] = new JArray(action.RationaleCodes),
        };
}
