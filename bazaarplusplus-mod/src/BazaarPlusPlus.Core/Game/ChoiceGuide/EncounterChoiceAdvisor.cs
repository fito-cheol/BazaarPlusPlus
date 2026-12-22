#nullable enable

using System.Globalization;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>What a candidate on the "where to go" screen is, from the card data.</summary>
public enum EncounterOptionKind
{
    /// <summary>A merchant selling items: chance of a wanted card the gold can buy.</summary>
    Shop,

    /// <summary>Hands out items for free: share of its cards that are wanted.</summary>
    FreeItems,

    /// <summary>Hands out items that are not free: price unknown here, no number.</summary>
    PaidItems,

    Skills,
    Monster,

    /// <summary>Events, pedestals and anything the data does not let us read.</summary>
    Other,
}

public sealed record EncounterOption(
    Guid Template,
    string? Instance,
    EncounterOptionKind Kind,
    double? Chance,
    int Cards,
    int Wanted,
    int? Limit,
    int? Experience,
    int? Gold,
    string? Reason
);

/// <summary>A row of the encounter rules ([만남 규칙] in shop-rules.txt).</summary>
public enum EncounterChoiceKind
{
    Pick,
    FewCards,
    Mixed,
    NoChance,
    Unknown,
}

public sealed record EncounterChoice(IReadOnlyList<EncounterOption> Options, EncounterChoiceKind Kind, string Rule, int? Pick, int OwnedKinds, double? Threshold);

/// <summary>
/// The "where to go" screen. Only numbers that already exist are used: a merchant gets the same
/// chance as the next-shop odds (a wanted card the current gold can buy among 3 offers), a free
/// item encounter the share of its cards that are wanted (1 − (1 − share)^cards shown). Skills,
/// events and monsters get no number; monsters show only the gold and experience written in the
/// data (no fight outcome is worked out). One candidate is picked only when every candidate has a
/// chance; otherwise each shows what is known and the line says it cannot judge.
/// </summary>
public static class EncounterChoiceAdvisor
{
    public sealed record Candidate(Guid Template, string? Instance);

    public sealed record Input(
        IReadOnlyList<IReadOnlyCollection<Guid>> Builds,
        IReadOnlyCollection<Guid> Owned,
        string Hero,
        int Day,
        IReadOnlyCollection<Guid> Skills,
        int? Gold,
        IReadOnlyList<double>? DayTiers,
        IReadOnlyList<Candidate> Candidates
    );

    public const int ShopSlots = 3;

    public static EncounterChoice Advise(MerchantPool pool, Input input, ShopRules? rules = null)
    {
        var table = rules ?? ShopRules.Current;
        var state = new MerchantState(NextShopOdds.HeroNames(input.Hero), input.Day, input.Skills, input.Owned);
        var resolved = input.Candidates.Select(c => (c, Shop: pool.Resolve(c.Template, state), Gift: pool.Gift(c.Template, state), Facts: pool.Encounter(c.Template))).ToArray();
        var offered = resolved
            .SelectMany(r => r.Shop.Kind == MerchantPoolKind.Shop ? r.Shop.Groups.SelectMany(g => g.Cards) : r.Gift.Kind == MerchantPoolKind.Shop ? r.Gift.Cards : Array.Empty<MerchantCard>())
            .Select(card => card.TemplateId)
            .Distinct()
            .ToArray();
        var wanted = ShopActionAdvisor.Wanted(input.Builds, input.Owned, offered, table);
        var kinds = ShopActionAdvisor.OwnedKinds(input.Builds, input.Owned);
        var threshold = table?.BuyThreshold(kinds);
        var options = new List<EncounterOption>();
        foreach (var (candidate, shop, gift, facts) in resolved)
        {
            var isFree = facts?.Free == true;
            if (shop.Kind == MerchantPoolKind.Shop && !isFree)
            {
                var cards = shop.Groups.SelectMany(g => g.Cards).Select(c => c.TemplateId).Distinct().ToArray();
                double? chance = input.DayTiers is { } tiers && input.Gold is { } gold
                    ? MerchantOdds.AtLeastOne(shop.Groups, tiers, (id, tier) => wanted.Contains(id) && pool.BuyPrice(id, tier) is { } price && price <= gold, ShopSlots)
                    : null;
                options.Add(new EncounterOption(candidate.Template, candidate.Instance, EncounterOptionKind.Shop, chance, cards.Length, cards.Count(wanted.Contains), ShopSlots, facts?.Experience, null, chance == null ? "tiers_or_gold_unknown" : null));
            }
            else if (gift.Kind == MerchantPoolKind.Shop || shop.Kind == MerchantPoolKind.Shop)
            {
                var cards = (gift.Kind == MerchantPoolKind.Shop ? gift.Cards : shop.Groups.SelectMany(g => g.Cards)).Select(c => c.TemplateId).Distinct().ToArray();
                var hits = cards.Count(wanted.Contains);
                var limit = Math.Max(1, facts?.Limit ?? 1);
                if (isFree)
                {
                    double share = cards.Length == 0 ? 0 : (double)hits / cards.Length;
                    options.Add(new EncounterOption(candidate.Template, candidate.Instance, EncounterOptionKind.FreeItems, 1 - Math.Pow(1 - share, limit), cards.Length, hits, limit, facts?.Experience, null, null));
                }
                else
                    options.Add(new EncounterOption(candidate.Template, candidate.Instance, EncounterOptionKind.PaidItems, null, cards.Length, hits, limit, facts?.Experience, null, "price_unknown"));
            }
            else if (gift.Skills.Count > 0)
                options.Add(new EncounterOption(candidate.Template, candidate.Instance, EncounterOptionKind.Skills, null, gift.Skills.Count, 0, facts?.Limit, facts?.Experience, null, "no_basis"));
            else if (facts?.Type is "CombatEncounter" or "PvpEncounter")
                options.Add(new EncounterOption(candidate.Template, candidate.Instance, EncounterOptionKind.Monster, null, 0, 0, null, facts.CombatExperience ?? facts.Experience, facts.CombatGold, "no_basis"));
            else
                options.Add(new EncounterOption(candidate.Template, candidate.Instance, EncounterOptionKind.Other, null, 0, 0, null, facts?.Experience, null, shop.Reason ?? gift.Reason ?? (facts == null ? "not_in_data" : "no_basis")));
        }

        var known = new EncounterChoiceFacts(
            Cards: threshold != null,
            Mixed: options.Count == 0 || options.Any(o => o.Chance == null),
            Chance: options.Any(o => o.Chance > 0)
        );
        var rule = table?.PickEncounter(known);
        if (rule == null)
            return new EncounterChoice(options, EncounterChoiceKind.Unknown, "table-error", null, kinds, threshold);
        int? pick = null;
        if (rule.Kind == EncounterChoiceKind.Pick)
        {
            var best = options.Max(o => o.Chance!.Value);
            // A tie has no basis to choose: no pick then.
            var top = options.Select((o, i) => (o, i)).Where(x => x.o.Chance!.Value == best).ToArray();
            if (top.Length == 1)
                pick = top[0].i;
            else
                return new EncounterChoice(options, EncounterChoiceKind.Mixed, rule.Id + "-tie", null, kinds, threshold);
        }
        return new EncounterChoice(options, rule.Kind, rule.Id, pick, kinds, threshold);
    }

    private static string T(string en, string ko) => L.Resolve(new LocalizedTextSet(en, en, null, en, en, ko, en));

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string F(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);

    private static string Percent(double chance) => N((int)Math.Round(chance * 100)) + "%";

    /// <summary>What is known about one candidate, short (the badge above it).</summary>
    public static string Short(EncounterOption option, bool numbers = true) =>
        option.Kind switch
        {
            EncounterOptionKind.Shop => T("shop", "상점") + (numbers && option.Chance is { } c ? " " + Percent(c) : string.Empty),
            EncounterOptionKind.FreeItems => F(T("free item ×{0}", "무료 아이템 {0}개"), N(option.Limit ?? 1)) + (numbers && option.Chance is { } c ? " " + Percent(c) : string.Empty),
            EncounterOptionKind.PaidItems => T("items · price unknown", "아이템 · 가격 모름"),
            EncounterOptionKind.Skills => T("skill", "스킬"),
            EncounterOptionKind.Monster => T("monster", "몬스터") + (option.Gold is { } g ? " · " + F(T("{0} gold", "골드 {0}"), N(g)) : string.Empty) + (option.Experience is { } x ? " · " + F(T("{0} xp", "경험치 {0}"), N(x)) : string.Empty),
            _ => T("event", "이벤트") + (option.Experience is { } e and > 0 ? " · " + F(T("{0} xp", "경험치 {0}"), N(e)) : string.Empty),
        };

    /// <summary>At most two lines: the suggestion (or why not), then every candidate's facts.</summary>
    public static IReadOnlyList<string> Describe(EncounterChoice choice, Func<Guid, string> nameOf)
    {
        string first = choice.Kind switch
        {
            EncounterChoiceKind.Pick when choice.Pick is { } i => T("Suggest", "추천") + ": "
                + F(T("go to {0} · chance of a fitting card about {1}", "{0}(으)로 가기 · 맞는 카드가 나올 확률 약 {1}"), nameOf(choice.Options[i].Template), Percent(choice.Options[i].Chance!.Value)),
            EncounterChoiceKind.FewCards => T("Cannot judge · no cards owned yet, so no similar builds", "판단 불가 · 가진 카드가 없어 비슷한 빌드를 찾을 수 없음"),
            EncounterChoiceKind.Mixed => T("Cannot judge · the candidates are of different kinds, no basis to compare", "판단 불가 · 후보 종류가 달라 비교할 근거 없음"),
            EncounterChoiceKind.NoChance => T("Cannot judge · no candidate shows a fitting card you can take", "판단 불가 · 맞는 카드를 얻을 수 있는 후보 없음"),
            _ => T("Cannot judge (rule table unreadable)", "판단 불가 (규칙 표를 못 읽음)"),
        };
        var second = string.Join(" · ", choice.Options.Select(o => nameOf(o.Template) + ": " + Short(o, choice.Kind != EncounterChoiceKind.FewCards)));
        return second.Length == 0 ? new[] { first } : new[] { first, second };
    }
}
