#nullable enable
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.Cards.ItemBoards;
using BazaarPlusPlus.Core.Cards.LiveCards;
using BazaarPlusPlus.Core.Config;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Game.ChoiceGuide;
using BazaarPlusPlus.Game.LiveBuildPanel.Recommendations;
using BazaarPlusPlus.Game.Settings;
using BazaarPlusPlus.Infrastructure.RemoteEmbeddedCatalog;
using Newtonsoft.Json.Linq;
using Xunit;

namespace SettingsDockCore.Tests;

public sealed class ChoiceGuideTests
{
    private static readonly Guid BoardItem = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ShopCore = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid ShopOther = Guid.Parse("33333333-3333-3333-3333-333333333333");

    [Fact]
    public void Buy_action_ranks_by_corpus_ten_win_rate_with_baseline_delta()
    {
        var result = ChoiceGuideEvaluator.Evaluate(Input());

        Assert.False(result.LiveRankedAdviceEnabled);
        Assert.Equal("replay_training_estimate", result.Mode);

        var buy = result.Actions[0];
        Assert.Equal(ChoiceGuideActionKind.BuyShopItem, buy.Kind);
        Assert.Equal(ShopCore, buy.TemplateId);
        Assert.Equal(40d, buy.EstimatedTenWinRatePercent);
        // Baseline weights both recommendations: (40*100 + 10*100) / 200 = 25.
        Assert.Equal(15d, buy.DeltaVsBaselinePercentagePoints);
        Assert.Equal(100, buy.SampleCompletedRuns);
        Assert.Equal(ChoiceGuideConfidence.Medium, buy.Confidence);
        Assert.Contains("in_recommended_final_build", buy.RationaleCodes);

        var hold = result.Actions.Single(a => a.Kind == ChoiceGuideActionKind.Hold);
        Assert.Equal(25d, hold.EstimatedTenWinRatePercent);
        Assert.Equal(0d, hold.DeltaVsBaselinePercentagePoints);

        // Shop item in no recommended final build gets no buy action.
        Assert.DoesNotContain(result.Actions, a => a.TemplateId == ShopOther);
    }

    [Fact]
    public void Missing_corpus_data_stays_unknown()
    {
        var input = new ChoiceGuideInput(
            CardHero.Karnok,
            new[] { BoardItem },
            Array.Empty<Guid>(),
            new[] { ShopCore },
            new[]
            {
                new BuildRecommendation
                {
                    Board = Board(BoardItem, ShopCore),
                    TenWinRateBps = null,
                    CompletedRunCount = 0,
                    TenWinRunCount = 0,
                },
            }
        );

        var result = ChoiceGuideEvaluator.Evaluate(input);

        Assert.All(
            result.Actions,
            action =>
            {
                Assert.Null(action.EstimatedTenWinRatePercent);
                Assert.Null(action.DeltaVsBaselinePercentagePoints);
                Assert.Equal(ChoiceGuideConfidence.Unknown, action.Confidence);
            }
        );
        var reroll = result.Actions.Single(a => a.Kind == ChoiceGuideActionKind.Reroll);
        Assert.Contains("reroll_no_evidence", reroll.RationaleCodes);
    }

    [Fact]
    public void Rate_derives_from_run_counts_when_bps_missing()
    {
        var input = new ChoiceGuideInput(
            CardHero.Stelle,
            Array.Empty<Guid>(),
            Array.Empty<Guid>(),
            new[] { ShopCore },
            new[]
            {
                new BuildRecommendation
                {
                    Board = Board(ShopCore),
                    TenWinRateBps = null,
                    CompletedRunCount = 50,
                    TenWinRunCount = 10,
                },
            }
        );

        var buy = ChoiceGuideEvaluator
            .Evaluate(input)
            .Actions.Single(a => a.Kind == ChoiceGuideActionKind.BuyShopItem);
        Assert.Equal(20d, buy.EstimatedTenWinRatePercent);
    }

    [Fact]
    public void Json_export_has_estimates_and_no_identifiers()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "bpp-choice-guide-" + Guid.NewGuid().ToString("N")
        );
        try
        {
            var service = new ChoiceGuideExportService(
                root,
                () => new DateTimeOffset(2026, 12, 15, 6, 7, 8, TimeSpan.Zero),
                () => _ => null
            );
            var exported = service.Export(Input());

            Assert.True(File.Exists(exported.ExportPath));
            Assert.Contains("ChoiceGuide", exported.ExportPath);
            string json;
            using (var reader = new StreamReader(File.OpenRead(exported.ExportPath)))
                json = reader.ReadToEnd();
            var document = JObject.Parse(json);

            Assert.Equal("replay_training_estimate", (string?)document["mode"]);
            Assert.False((bool?)document["live_ranked_advice_enabled"]);
            Assert.Equal("Karnok", (string?)document["hero"]);
            Assert.Equal(
                "bpp_internal_live_card_reader+run_snapshot_probe+recommendation_repository",
                (string?)document["data_source"]
            );
            var runBasics = (JObject)document["run_basics"]!;
            Assert.Equal(5, (int?)runBasics["day"]);
            Assert.Equal(17, (int?)runBasics["gold"]);
            Assert.Equal(5, (int?)runBasics["income"]);
            var actions = (JArray)document["actions"]!;
            Assert.Equal("BuyShopItem", (string?)actions[0]["kind"]);
            Assert.Equal(40d, (double?)actions[0]["estimated_ten_win_rate_percent"]);
            var archetypeGuide = (JObject)document["archetype_guide"]!;
            Assert.Equal(20, (int?)archetypeGuide["season"]);
            Assert.False((bool?)archetypeGuide["live_ranked_advice_enabled"]);
            Assert.Contains("Relic", json);
            Assert.Contains("Weapon", json);
            Assert.NotNull(exported.HtmlPath);
            Assert.True(File.Exists(exported.HtmlPath));
            string html;
            using (var reader = new StreamReader(File.OpenRead(exported.HtmlPath!)))
                html = reader.ReadToEnd();
            Assert.Contains("Relic · Weapon/Slow axis", html);
            Assert.Contains("Weapon · Crit axis", html);
            Assert.Contains("item shared", html);
            Assert.Contains("Blank Slate", html);
            Assert.Contains("Scalpel", html);
            Assert.DoesNotContain("account", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("player_name", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("instance", json, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Settings_dock_action_reads_provider_on_click()
    {
        var provider = new FakeProvider(Input());
        var entry = new ChoiceGuideSettingsDockEntry(
            provider,
            input => new ChoiceGuideExportResult(
                "/tmp/choice-guide-20261215-060708.json",
                ChoiceGuideEvaluator.Evaluate(input)
            )
        );
        var row = entry.Build(Settings());

        Assert.Equal("ChoiceGuideExport", row.Key);
        Assert.Equal(BppSettingsControlKind.Action, row.ControlKind);
        Assert.Equal("선택 가이드 내보내기 (연습)", row.ResolveLabel("ko"));
        Assert.True(row.IsActive());
        Assert.Equal(0, provider.Calls);

        row.Activate!();
        Assert.Equal(1, provider.Calls);
        for (var attempt = 0; attempt < 100; attempt++)
        {
            if (row.ResolveLabel("ko").Contains("choice-guide-20261215-060708.json"))
                break;
            await Task.Delay(10);
        }
        Assert.Contains("choice-guide-20261215-060708.json", row.ResolveLabel("ko"));
    }

    [Fact]
    public void Settings_dock_action_without_active_run_fails_without_export()
    {
        var provider = new FakeProvider(null);
        var entry = new ChoiceGuideSettingsDockEntry(
            provider,
            _ => throw new InvalidOperationException("must not run")
        );
        var row = entry.Build(Settings());
        Assert.True(row.IsActive());
        row.Activate!();
        Assert.Equal(1, provider.Calls);
        Assert.Contains("실패", row.ResolveLabel("ko"));
    }

    [Fact]
    public void From_live_state_derives_candidates_and_run_basics_directly()
    {
        var live = new LiveCardSnapshotSet(
            CardHero.Karnok,
            new[] { Card(ShopCore), Card(ShopOther) },
            new[] { Card(BoardItem) },
            Array.Empty<LiveCardSnapshot>()
        );
        var repository = new BuildRecommendationRepository(new EmptyCatalog());
        var input = ChoiceGuideInput.FromLiveState(live, repository, new FakeProbe());

        Assert.NotNull(input);
        Assert.Equal(CardHero.Karnok, input!.Hero);
        Assert.Equal(new[] { BoardItem }, input.BoardTemplateIds);
        Assert.Equal(new[] { ShopCore, ShopOther }, input.ShopTemplateIds);
        Assert.Empty(input.Recommendations);
        Assert.Equal(5, input.RunBasics?.Day);
        Assert.Equal(19, input.RunBasics?.Prestige);
        Assert.Equal(17, input.RunBasics?.Gold);
        Assert.Equal(5, input.RunBasics?.Income);
        Assert.Equal(6, input.RunBasics?.Level);
        Assert.Equal(1360, input.RunBasics?.MaxHealth);
    }

    [Fact]
    public void From_live_state_without_hero_is_null()
    {
        var repository = new BuildRecommendationRepository(new EmptyCatalog());
        Assert.Null(
            ChoiceGuideInput.FromLiveState(LiveCardSnapshotSet.Empty, repository, new FakeProbe())
        );
    }

    [Fact]
    public void Archetype_catalog_groups_by_major_axes_once_per_build()
    {
        Assert.Equal(
            new[] { "Relic · Burn/Poison", "Relic · Weapon/Slow", "Weapon · Crit" },
            ArchetypeGuideCatalog.AxesFor(CardHero.Mak).Select(a => a.Archetype)
        );
        Assert.Equal(
            new[] { "Slow · Tempo", "Burn · Instrument/Tempo" },
            ArchetypeGuideCatalog.AxesFor(CardHero.TheDragons).Select(a => a.Archetype)
        );
        foreach (var hero in new[] { CardHero.Mak, CardHero.TheDragons })
        {
            var placed = ArchetypeGuideCatalog.AxesFor(hero).SelectMany(a => a.Builds).ToArray();
            var all = ArchetypeGuideCatalog.Builds.Where(b => b.Hero == hero).ToArray();
            Assert.Equal(all.Length, placed.Length);
            Assert.Equal(all.Length, placed.Distinct().Count());
        }

        var axes = ArchetypeGuideCatalog.AxesFor(CardHero.Mak).ToDictionary(a => a.Archetype);
        Assert.Equal(
            new[] { "Eternal Torch", "Life Conduit", "Soul Ring", "Blank Slate", "Sunlight Spear" },
            axes["Relic · Burn/Poison"].Builds.Select(b => b.Name)
        );
        Assert.Equal(
            new[] { "Magnus' Femur", "Spiked Censer" },
            axes["Relic · Weapon/Slow"].Builds.Select(b => b.Name)
        );
        Assert.Equal(
            new[] { "Wind Dragon", "Runic Double Bow", "Magic Carpet" },
            axes["Weapon · Crit"].Builds.Select(b => b.Name)
        );
        Assert.Contains("Blank Slate", axes["Relic · Burn/Poison"].SharedItems);
        Assert.Contains("Scalpel", axes["Weapon · Crit"].SharedItems);

        var dragons = ArchetypeGuideCatalog
            .AxesFor(CardHero.TheDragons)
            .ToDictionary(a => a.Archetype);
        Assert.Equal(
            new[] { "Bass", "Flame Skirt" },
            dragons["Slow · Tempo"].Builds.Select(b => b.Name)
        );
        Assert.Equal(
            new[] { "Pipe Organ" },
            dragons["Burn · Instrument/Tempo"].Builds.Select(b => b.Name)
        );
        Assert.Contains("Tuba", dragons["Slow · Tempo"].SharedItems);
    }

    [Fact]
    public void Archetype_html_embeds_art_and_reports_missing()
    {
        var html = ArchetypeGuideCatalog.BuildHtml(
            name => name == "Tuba" ? null : "data:image/webp;base64,QUJD",
            out var missing
        );
        Assert.Equal(new[] { "Tuba" }, missing);
        Assert.Contains("<img src=\"data:image/webp;base64,QUJD\" alt=\"Eternal Torch\">", html);
        Assert.Contains("<div class=\"name\">Eternal Torch</div>", html);
        Assert.Contains("<div class=\"noart\">Tuba</div>", html);
        Assert.Contains("No card art found for: Tuba", html);
        Assert.Contains("item core shared", html);
        Assert.Contains("Weapon · Crit axis", html);
        Assert.Contains("chip arch", html);
        Assert.Contains("10-win", html);
        Assert.DoesNotContain("https://", html);
    }

    // Tool: BPP_WRITE_ARCHETYPE_GUIDE=<path.html> writes the guide with the installer catalog's
    // art (no game needed) and prints the items without art. No-op when the variable is unset.
    [Fact]
    public void Write_archetype_guide_html_from_installer_catalog_when_requested()
    {
        var target = Environment.GetEnvironmentVariable("BPP_WRITE_ARCHETYPE_GUIDE");
        if (string.IsNullOrWhiteSpace(target))
            return;
        var art = CardCatalogArt.TryLoad();
        Assert.NotNull(art);
        var html = ArchetypeGuideCatalog.BuildHtml(art!.DataUri, out var missing);
        File.WriteAllText(target, html);
        File.WriteAllText(target + ".missing.txt", string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void Card_catalog_index_maps_names_to_webp_files()
    {
        var art = CardCatalogArt.FromIndexJson(
            "C:/nowhere",
            "{\"names\":{\"u1\":\"Tuba\",\"u2\":\"Bass\"},\"cards\":{\"u1\":\"a.webp\"}}"
        );
        Assert.Equal("a.webp", art.FileFor("tuba"));
        Assert.Null(art.FileFor("Bass"));
        Assert.Null(art.DataUri("Tuba"));
    }

    private static ChoiceGuideInput Input() =>
        new(
            CardHero.Karnok,
            new[] { BoardItem },
            Array.Empty<Guid>(),
            new[] { ShopCore, ShopOther, BoardItem },
            new[]
            {
                new BuildRecommendation
                {
                    Board = Board(BoardItem, ShopCore),
                    TenWinRateBps = 4000,
                    CompletedRunCount = 100,
                    TenWinRunCount = 40,
                },
                new BuildRecommendation
                {
                    Board = Board(BoardItem),
                    TenWinRateBps = 1000,
                    CompletedRunCount = 100,
                    TenWinRunCount = 10,
                },
            },
            new ChoiceGuideRunBasics
            {
                Day = 5,
                Hour = 3,
                Prestige = 19,
                Gold = 17,
                Income = 5,
                Level = 6,
                MaxHealth = 1360,
            }
        );

    private static LiveCardSnapshot Card(Guid templateId) =>
        new() { TemplateId = templateId, InstanceId = "instance-" + templateId };

    private sealed class FakeProvider : IChoiceGuideInputProvider
    {
        private readonly ChoiceGuideInput? _input;

        public FakeProvider(ChoiceGuideInput? input) => _input = input;

        public int Calls { get; private set; }

        public ChoiceGuideInput? TryGetInput()
        {
            Calls++;
            return _input;
        }
    }

    private sealed class FakeProbe : IRunSnapshotProbe
    {
        public bool TryGetRunBasics(out RunBasicsSnapshot basics)
        {
            basics = new RunBasicsSnapshot
            {
                Day = 5,
                Hour = 3,
                Victories = 2,
                Losses = 1,
                Hero = "Karnok",
                GameMode = "Ranked",
            };
            return true;
        }

        public bool TryGetPlayerStats(out PlayerStatsSnapshot stats)
        {
            stats = new PlayerStatsSnapshot
            {
                MaxHealth = 1360,
                Prestige = 19,
                Level = 6,
                Income = 5,
                Gold = 17,
            };
            return true;
        }

        public bool TryGetRankSnapshot(out RankSnapshot rank)
        {
            rank = new RankSnapshot();
            return false;
        }

        public bool TryGetLeaderboardPosition(out int? position)
        {
            position = null;
            return false;
        }
    }

    private sealed class EmptyCatalog : IRemoteEmbeddedCatalog<TenWinBuildCorpus>
    {
        public bool TryGet(out CatalogSnapshot<TenWinBuildCorpus> snapshot)
        {
            snapshot = default;
            return false;
        }

        public ValueTask WarmAsync(CancellationToken cancellationToken = default) =>
            ValueTask.CompletedTask;

        public ValueTask<CatalogRefreshResult<TenWinBuildCorpus>> RefreshAsync(
            CancellationToken cancellationToken = default
        ) =>
            ValueTask.FromResult(
                new CatalogRefreshResult<TenWinBuildCorpus>(
                    CatalogRefreshOutcome.Failed,
                    null,
                    new CatalogIssue(CatalogIssueKind.EmbeddedMissing)
                )
            );

        public void Dispose() { }
    }

    private static BppItemBoard Board(params Guid[] templateIds) =>
        new(
            BppItemBoardId.FinalBuild,
            BppItemBoardType.Reference,
            templateIds.Select(id => new BppItemBoardCard { TemplateId = id }).ToArray()
        );

    private static BppSettings Settings() => new(new MemoryStore());

    private sealed class MemoryStore : IBppSettingsStore
    {
        public ISetting<T> Bind<T>(
            string section,
            string key,
            T defaultValue,
            string description,
            SettingRange<T>? acceptableRange = null
        )
            where T : IComparable => new Setting<T> { Value = defaultValue };

        private sealed class Setting<T> : ISetting<T>
        {
            public T Value { get; set; } = default!;
        }
    }
}
