#nullable enable
using BazaarGameShared.Domain.Cards;
using BazaarGameShared.Domain.Cards.Interfaces;
using BazaarGameShared.Domain.Core.Types;
using BazaarPlusPlus.Core.Cards;
using BazaarPlusPlus.GameInterop.Cards;

namespace BazaarPlusPlus.Game.EncounterPreview;

// Runs on the Unity main thread at tooltip time: titles are localised through the game.
internal sealed class EncounterSkillCatalogBuilder(IEncounterPreviewGameRuntime runtime)
{
    private object? _source;
    private IReadOnlyList<EncounterSkillCatalogEntry> _skills =
        Array.Empty<EncounterSkillCatalogEntry>();

    public IReadOnlyList<EncounterSkillCatalogEntry> Read()
    {
        try
        {
            var source = runtime.TryGetReadyStaticData();
            if (source == null)
                return Array.Empty<EncounterSkillCatalogEntry>();
            if (ReferenceEquals(source, _source))
                return _skills;

            var load = runtime.LoadCardMapAsync(source);
            if (
                !load.IsCompleted
                || load.Status != TaskStatus.RanToCompletion
                || load.Result == null
            )
                return Array.Empty<EncounterSkillCatalogEntry>();

            _skills = Build(load.Result.Values);
            _source = source;
            return _skills;
        }
        catch (Exception)
        {
            return Array.Empty<EncounterSkillCatalogEntry>();
        }
    }

    private static IReadOnlyList<EncounterSkillCatalogEntry> Build(IEnumerable<ITCard> cards)
    {
        var result = new List<EncounterSkillCatalogEntry>();
        foreach (var template in cards.OfType<TCardBase>())
        {
            if (
                template.Type != ECardType.Skill
                || template.SpawningEligibility != ESpawnEligibility.Always
                || !DesktopCardFacets.Tier.TryToFacet(template.StartingTier, out var startingTier)
            )
                continue;

            var tiers = new List<CardTier>();
            if (template is IHasTierData { Tiers: not null } tiered)
                foreach (var key in tiered.Tiers.Keys)
                    if (DesktopCardFacets.Tier.TryToFacet(key, out var tier))
                        tiers.Add(tier);

            string? name = null;
            try
            {
                if (template.Localization?.Title is { } title)
                    name = TheBazaar.Tooltips.TooltipExtensions.GetLocalizedText(title);
            }
            catch (Exception) { }

            result.Add(
                new EncounterSkillCatalogEntry(
                    template.Id,
                    string.IsNullOrWhiteSpace(name) ? template.InternalName : name!,
                    startingTier,
                    tiers,
                    DesktopCardFacets.Hero.ToFacetSet(template.Heroes),
                    DesktopCardFacets.Tag.ToFacetSet(template.Tags),
                    DesktopCardFacets.HiddenTag.ToFacetSet(template.HiddenTags)
                )
            );
        }
        return result;
    }
}
