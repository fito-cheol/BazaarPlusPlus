using System.Globalization;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>One shop card as the first-shop facts line needs it.</summary>
public sealed record FirstShopCard(string Name, int HeroPercent, int? Price, int Size);

/// <summary>
/// With 0-1 owned card kinds there is no similar build, so no card is picked; the line shows facts
/// instead: each card's whole-hero ten-win share, the open board slots and what buying all would leave.
/// </summary>
public static class FirstShopFacts
{
    public static string Describe(IReadOnlyList<FirstShopCard> cards, int? gold, int? boardFree, IReadOnlyList<(string A, string B)>? pairs = null)
    {
        var parts = new List<string>
        {
            T("whole hero", "영웅 전체 기준") + ": "
                // At most the three highest shares are named.
                + string.Join(", ", cards.OrderByDescending(c => c.HeroPercent).Take(3).Select(c => c.Name + " " + N(c.HeroPercent) + "%")),
        };
        if (boardFree is { } free)
            parts.Add(F(T("{0} open slot(s)", "빈칸 {0}"), N(free)));
        if (cards.Count > 0 && cards.All(c => c.Price != null))
        {
            var price = cards.Sum(c => c.Price!.Value);
            var size = cards.Sum(c => c.Size);
            parts.Add(
                gold is { } have && have < price
                    ? F(T("all {0} need {1} gold, {2} short", "{0}장 다 사려면 {1}골드, {2}골드 부족"), N(cards.Count), N(price), N(price - have))
                    : gold is { } g
                    ? F(T("all {0}: {1} slot(s), {2} gold, {3} left", "{0}장 다 사면 {1}칸, {2}골드, {3}골드 남음"), N(cards.Count), N(size), N(price), N(g - price))
                    : F(T("all {0}: {1} slot(s), {2} gold", "{0}장 다 사면 {1}칸, {2}골드"), N(cards.Count), N(size), N(price))
            );
        }
        // Facts only (1-3 day sample was 4 opponents): at most two pairs whose conditions meet.
        if (pairs is { Count: > 0 })
            parts.Add(string.Join(", ", pairs.Take(2).Select(p => p.A + " ↔ " + p.B)) + " " + T("conditions meet", "조건 맞음"));
        return string.Join(" · ", parts);
    }

    private static string T(string en, string ko) => L.Resolve(new LocalizedTextSet(en, en, null, en, en, ko, en));

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string F(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
}
