using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.Core.GameState;
using BazaarPlusPlus.Localization;
using Xunit;

namespace EncounterPreview.Tests;

public sealed class EncounterSkillCandidatesTests
{
    public EncounterSkillCandidatesTests()
    {
        L.Install(() => "en", () => BppChineseLocaleMode.Mainland);
    }

    private static EncounterSkillCatalogEntry Skill(
        string name,
        CardTier start,
        CardHero hero,
        CardTag[]? tags = null,
        CardHiddenTag[]? hidden = null
    ) =>
        new(
            Guid.NewGuid(),
            name,
            start,
            new[] { start },
            new[] { hero },
            tags ?? Array.Empty<CardTag>(),
            hidden ?? Array.Empty<CardHiddenTag>()
        );

    private static EncounterRewardFilter SkillFilter(
        CardTag[]? tags = null,
        CardTier[]? tiers = null
    ) =>
        new(
            CardType.Skill,
            1,
            fromAnyHero: false,
            Array.Empty<CardSize>(),
            tiers ?? Array.Empty<CardTier>(),
            tags ?? Array.Empty<CardTag>(),
            Array.Empty<CardHiddenTag>(),
            "skill"
        );

    [Fact]
    public void Pool_keeps_hero_and_common_skills_that_can_be_the_dealt_tier()
    {
        var catalog = new[]
        {
            Skill("mine", CardTier.Bronze, CardHero.Pygmalien),
            Skill("common", CardTier.Bronze, CardHero.Common),
            Skill("other hero", CardTier.Bronze, CardHero.Vanessa),
            Skill("silver only", CardTier.Silver, CardHero.Pygmalien),
        };
        var bronzeOnly = GameDataDayTierTable.FromWeights(1, 0, 0, 0);

        var result = EncounterSkillCandidates.Compute(
            SkillFilter(),
            catalog,
            CardHero.Pygmalien,
            null,
            bronzeOnly
        );

        Assert.Equal(new[] { "common", "mine" }, result.Select(c => c.Skill.Name).OrderBy(n => n));
        Assert.All(result, c => Assert.Equal(50.0, c.Percent!.Value, 6));
    }

    [Fact]
    public void Reward_tag_filter_narrows_the_pool()
    {
        var catalog = new[]
        {
            Skill("toy", CardTier.Bronze, CardHero.Common, new[] { CardTag.Toy }),
            Skill("plain", CardTier.Bronze, CardHero.Common),
        };

        var result = EncounterSkillCandidates.Compute(
            SkillFilter(tags: new[] { CardTag.Toy }, tiers: new[] { CardTier.Bronze }),
            catalog,
            CardHero.Pygmalien,
            null,
            null
        );

        Assert.Single(result);
        Assert.Equal("toy", result[0].Skill.Name);
        Assert.Equal(100.0, result[0].Percent!.Value, 6);
    }

    [Fact]
    public void Percents_sum_to_100_across_tiers_and_drop_empty_tiers()
    {
        var catalog = new[]
        {
            Skill("b1", CardTier.Bronze, CardHero.Common),
            Skill("b2", CardTier.Bronze, CardHero.Common),
            Skill("s1", CardTier.Silver, CardHero.Common),
        };
        // Gold has no skill in the pool, so its 20% is redistributed.
        var table = GameDataDayTierTable.FromWeights(50, 30, 20, 0);

        var result = EncounterSkillCandidates.Compute(
            SkillFilter(),
            catalog,
            CardHero.Common,
            null,
            table
        );

        Assert.Equal(100.0, result.Sum(c => c.Percent!.Value), 6);
        // Bronze 50/80 = 62.5%, split over b1 and b2.
        Assert.Equal(31.25, result.Single(c => c.Skill.Name == "b1").Percent!.Value, 6);
    }

    [Fact]
    public void Skills_sharing_owned_tags_sort_first()
    {
        var catalog = new[]
        {
            Skill("aaa plain", CardTier.Bronze, CardHero.Common),
            Skill("zzz music", CardTier.Bronze, CardHero.Common, new[] { CardTag.Instrument }),
        };
        var inventory = new EncounterInventory(
            new[]
            {
                new EncounterInventoryCard(Guid.NewGuid(), new[] { "Instrument", "Burn" }),
                new EncounterInventoryCard(Guid.NewGuid(), new[] { "Instrument" }),
                new EncounterInventoryCard(Guid.NewGuid(), new[] { "Weapon" }),
            }
        );

        var result = EncounterSkillCandidates.Compute(
            SkillFilter(tiers: new[] { CardTier.Bronze }),
            catalog,
            CardHero.Common,
            inventory,
            null
        );

        Assert.Equal("zzz music", result[0].Skill.Name);
        Assert.Equal(2, result[0].SynergyCards);
        Assert.Equal(new[] { "Instrument" }, result[0].SharedTags);
        Assert.Equal(0, result[1].SynergyCards);
    }

    [Fact]
    public void Text_shows_top_n_and_counts_the_rest()
    {
        var catalog = Enumerable
            .Range(0, 8)
            .Select(i => Skill($"s{i}", CardTier.Bronze, CardHero.Common))
            .ToArray();
        var result = EncounterSkillCandidates.Compute(
            SkillFilter(tiers: new[] { CardTier.Bronze }),
            catalog,
            CardHero.Common,
            null,
            null
        );

        var text = EncounterSkillCandidateText.Build("Play music", result, top: 6);

        Assert.Contains("12.5%", text);
        Assert.Contains("+2 more", text);
        Assert.Contains("equal odds assumed", text);
    }

    [Fact]
    public void Non_skill_rewards_produce_nothing()
    {
        var filter = new EncounterRewardFilter(
            CardType.Item,
            1,
            false,
            Array.Empty<CardSize>(),
            Array.Empty<CardTier>(),
            Array.Empty<CardTag>(),
            Array.Empty<CardHiddenTag>(),
            "item"
        );
        Assert.Empty(
            EncounterSkillCandidates.Compute(
                filter,
                new[] { Skill("x", CardTier.Bronze, CardHero.Common) },
                null,
                null,
                null
            )
        );
    }
}
