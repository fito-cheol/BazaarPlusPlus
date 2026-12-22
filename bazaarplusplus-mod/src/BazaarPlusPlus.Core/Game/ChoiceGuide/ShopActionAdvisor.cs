#nullable enable

using System.Globalization;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>A shop card. Economy = gives items or gold at day start, or keeps gaining value.</summary>
public sealed record ShopOffer(Guid TemplateId, int? Price, int Size = 1, bool Economy = false);

/// <summary>
/// Items the owned cards hand out at the next day start. Slots counts each item at its size;
/// SizeUnknown items are counted as one slot each. Skills are not counted.
/// </summary>
public sealed record TomorrowItems(int Count, bool CountUnknown, int HourlyCards, int? Slots = null, int SizeUnknown = 0)
{
    public int SlotsNeeded => Slots ?? Count;
}

public enum ShopActionKind
{
    Buy,

    /// <summary>The best card fits, but gold is short.</summary>
    ShortGold,

    /// <summary>The best card fits, but board and stash have no room.</summary>
    NoRoom,

    /// <summary>Even the best card is below the threshold: no suggestion.</summary>
    Weak,

    /// <summary>No shop card appears in the similar ten-win builds.</summary>
    NoMatch,

    /// <summary>Gold, prices or free slots could not be read.</summary>
    Unknown,
}

public sealed record ShopAction(
    ShopActionKind Kind,
    TenWinFit? Card,
    int HeroPercent,
    int? Price,
    int? GoldLeft,
    int? Short,
    int SampleCount,
    IReadOnlyList<Guid> Economy,
    int? Free,
    TomorrowItems? Tomorrow,
    int? GoldTarget
)
{
    /// <summary>Slots to clear before tomorrow's items arrive (null: no warning).</summary>
    public int? ClearForTomorrow =>
        Tomorrow is { Count: > 0, CountUnknown: false } items
        && Free is { } free
        && items.SlotsNeeded - (free - (Kind == ShopActionKind.Buy ? BoughtSize : 0)) is var need and > 0
            ? need
            : null;

    /// <summary>Size of the bought card (1 when not buying).</summary>
    public int BoughtSize { get; init; } = 1;
}

/// <summary>
/// Shop suggestion from the badge fit (share of similar ten-win builds that use a card). No combat,
/// no win rate, no reroll odds, no selling: it suggests a buy only above a fixed threshold and
/// otherwise says it cannot judge.
/// </summary>
public static class ShopActionAdvisor
{
    /// <summary>Minimum fit for a buy; the card must also beat its hero-wide share.</summary>
    public const int MinimumPercent = 10;

    public static ShopAction Recommend(
        IReadOnlyList<IReadOnlyCollection<Guid>> heroBuilds,
        IReadOnlyCollection<Guid> owned,
        IReadOnlyList<ShopOffer> shop,
        int? gold,
        int? free,
        TomorrowItems? tomorrow,
        int? goldTarget
    )
    {
        var economy = shop.Where(o => o.Economy).Select(o => o.TemplateId).Distinct().ToArray();
        var candidates = shop.Where(o => !o.Economy && !owned.Contains(o.TemplateId))
            .GroupBy(o => o.TemplateId)
            .ToDictionary(g => g.Key, g => g.First());
        var fits = TenWinFitAdvisor.Rank(heroBuilds, owned, candidates.Keys);
        ShopAction Make(ShopActionKind kind, TenWinFit? card = null, int hero = 0, int? price = null, int? left = null, int? shortBy = null, int size = 1) =>
            new(kind, card, hero, price, left, shortBy, fits.SampleCount, economy, free, tomorrow, goldTarget) { BoughtSize = size };

        if (gold is not { } money || fits.SampleCount == 0)
            return Make(ShopActionKind.Unknown);
        var best = fits.Fits.FirstOrDefault();
        if (best == null || best.MatchCount == 0)
            return Make(ShopActionKind.NoMatch);
        var heroPercent = TenWinFitAdvisor.Rank(heroBuilds, Array.Empty<Guid>(), new[] { best.TemplateId }).Fits[0].Percent;
        if (best.Percent < MinimumPercent || best.Percent < heroPercent)
            return Make(ShopActionKind.Weak, best, heroPercent);
        var offer = candidates[best.TemplateId];
        if (offer.Price is not { } price || free is not { } open)
            return Make(ShopActionKind.Unknown, best, heroPercent);
        if (price > money)
            return Make(ShopActionKind.ShortGold, best, heroPercent, price, money, price - money);
        if (open < offer.Size)
            return Make(ShopActionKind.NoRoom, best, heroPercent, price, money, offer.Size - open);
        return Make(ShopActionKind.Buy, best, heroPercent, price, money - price, size: offer.Size);
    }

    private static string T(string en, string ko) => L.Resolve(new LocalizedTextSet(en, en, null, en, en, ko, en));

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string F(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);

    /// <summary>At most two lines: the action, then stock, gold and the badge legend.</summary>
    public static IReadOnlyList<string> Describe(ShopAction action, Func<Guid, string> nameOf, string? slot = null)
    {
        var first = new List<string>();
        var name = action.Card is { } c ? nameOf(c.TemplateId) : string.Empty;
        var shares = action.Card is { } card
            ? F(T("this build {0}% · whole hero {1}% (n={2})", "지금 빌드 {0}% · 영웅 전체 {1}% (n={2})"), N(card.Percent), N(action.HeroPercent), N(action.SampleCount))
            : null;
        switch (action.Kind)
        {
            case ShopActionKind.Buy:
                first.Add(T("Suggest", "추천") + ": " + F(T("buy {0}", "{0} 사기"), name) + (slot == null ? string.Empty : " → " + F(T("slot {0}", "{0}번 칸"), slot)));
                first.Add(F(T("{0} gold, {1} left", "{0}골드, {1}골드 남음"), N(action.Price!.Value), N(action.GoldLeft!.Value)));
                break;
            case ShopActionKind.ShortGold:
                first.Add(F(T("{0} fits but is {1} gold short ({2} left)", "{0}가 맞지만 {1}골드 부족 ({2}골드 있음)"), name, N(action.Short!.Value), N(action.GoldLeft!.Value)));
                break;
            case ShopActionKind.NoRoom:
                first.Add(F(T("{0} fits but needs {1} more slot(s)", "{0}가 맞지만 {1}칸 부족"), name, N(action.Short!.Value)));
                break;
            case ShopActionKind.Weak:
                first.Add(F(T("Cannot judge · best card is used by only {0}% of similar ten-win builds", "판단 불가 · 가장 맞는 카드도 비슷한 10승 빌드 {0}%만 씀"), N(action.Card!.Percent)));
                break;
            case ShopActionKind.NoMatch:
                first.Add(T("Cannot judge · no shop card appears in similar ten-win builds", "판단 불가 · 비슷한 10승 빌드에 나온 상점 카드 없음"));
                break;
            default:
                first.Add(T("Cannot judge (gold, price or slots unreadable)", "판단 불가 (골드·가격·칸을 못 읽음)"));
                break;
        }
        if (shares != null)
            first.Add(shares);

        var second = new List<string>();
        foreach (var id in action.Economy)
            second.Add(F(T("{0}: economy card · ten-win stats cannot price it", "{0}: 경제 카드 · 10승 통계로는 값어치를 알 수 없음"), nameOf(id)));
        if (action.Tomorrow is { } items)
        {
            if (items.CountUnknown)
                second.Add(T("tomorrow's item count unknown", "내일 받을 물건 개수 모름"));
            else if (action.ClearForTomorrow is { } clear)
            {
                var freeAfter = action.Free!.Value - (action.Kind == ShopActionKind.Buy ? action.BoughtSize : 0);
                second.Add(F(T("{0} items tomorrow · {1} free → clear {2}", "내일 물건 {0}개 받음 · 빈칸 {1} → {2}칸 비우기"), N(items.Count), N(Math.Max(0, freeAfter)), N(clear))
                    + (items.SizeUnknown > 0 ? F(T(" ({0} of unknown size, counted as 1 slot)", " (크기 모름 {0}개는 1칸으로 셈)"), N(items.SizeUnknown)) : string.Empty));
            }
            if (items.HourlyCards > 0)
                second.Add(F(T("{0} card(s) also give items each hour", "시간마다 물건 주는 카드 {0}장 따로 있음"), N(items.HourlyCards)));
        }
        if (action.Kind == ShopActionKind.Buy && action.GoldTarget is { } target && action.GoldLeft < target)
            second.Add(F(T("{0} below the guide's {1}-gold target", "공략 목표 {1}골드보다 {0} 적음"), N(target - action.GoldLeft!.Value), N(target)));
        second.Add(T("% = share of similar ten-win builds using the card", "% = 비슷한 10승 빌드가 쓰는 비율"));
        return new[] { string.Join(" · ", first), string.Join(" · ", second) };
    }

    /// <summary>Jules guide economy targets (day → gold). Other heroes have none.</summary>
    public static int? GoldTarget(string? hero, int? day) =>
        hero == "Jules" && day is { } d
            ? d switch
            {
                4 => 20,
                5 => 30,
                6 => 40,
                _ => null,
            }
            : null;
}
