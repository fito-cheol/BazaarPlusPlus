#nullable enable

using System.Globalization;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>A card in the shop (Price = buy price) or an owned card (Price = sell price).</summary>
public sealed record ShopActionCard(Guid TemplateId, int? Price, int Size = 1);

public enum ShopActionKind
{
    Buy,
    SellThenBuy,

    /// <summary>The shop offers a card the player already owns.</summary>
    Upgrade,

    /// <summary>No shop card appears in the similar ten-win builds, or none can be afforded or placed.</summary>
    NothingWorth,

    /// <summary>Gold or prices could not be read: no suggestion.</summary>
    Unknown,
}

/// <summary>
/// Card = the card the line, the gold badge and the gold slot all point at (null when none).
/// TopShort = gold missing for the badge's first card when a later card was chosen instead.
/// </summary>
public sealed record ShopAction(
    ShopActionKind Kind,
    TenWinFit? Card,
    int? Price,
    Guid? Sell,
    int? GoldLeft,
    int SampleCount,
    TenWinFit? Top,
    int? TopShort,
    bool TopNoRoom
);

/// <summary>
/// Shop suggestion from the same fit as the badges: the share of similar ten-win builds that
/// use each shop card. No combat, no win rate and no reroll odds (there is no card-pool data to
/// ground them), so it never suggests a reroll.
/// </summary>
public static class ShopActionAdvisor
{
    // keep: cards of the reference ten-win build; only cards outside it are sold (null: never sell).
    // freeSlots: free unlocked board slots; null when unknown (then nothing is bought).
    public static ShopAction Recommend(
        TenWinFitResult fits,
        IReadOnlyList<ShopActionCard> owned,
        IReadOnlyList<ShopActionCard> shop,
        int? gold,
        int? freeSlots,
        IReadOnlyCollection<Guid>? keep
    )
    {
        if (gold is not { } money || fits.SampleCount == 0)
            return Unknown(fits.SampleCount);

        var ownedIds = new HashSet<Guid>(owned.Select(card => card.TemplateId));
        var offers = shop.GroupBy(card => card.TemplateId).ToDictionary(group => group.Key, group => group.First());
        TenWinFit? top = null;
        int? topShort = null;
        var topNoRoom = false;
        TenWinFit? upgrade = null;
        foreach (var fit in fits.Fits)
        {
            if (fit.MatchCount == 0 || !offers.TryGetValue(fit.TemplateId, out var offer))
                continue;
            if (ownedIds.Contains(fit.TemplateId))
            {
                if (upgrade == null && offer.Price is { } upPrice && upPrice <= money)
                    upgrade = fit;
                continue;
            }
            if (offer.Price is not { } price)
                return Unknown(fits.SampleCount);
            var first = top == null;
            top ??= fit;
            var room = freeSlots is { } free && free >= offer.Size;
            if (price <= money && room)
                return new ShopAction(ShopActionKind.Buy, fit, price, null, money - price, fits.SampleCount, top, topShort, topNoRoom);

            var sell =
                keep == null || freeSlots is not { } open
                    ? null
                    : owned
                        .Where(card =>
                            card.Price is { } value
                            && money + value >= price
                            && open + card.Size >= offer.Size
                            && !keep.Contains(card.TemplateId)
                        )
                        .OrderBy(card => card.Price)
                        .FirstOrDefault();
            if (sell != null)
                return new ShopAction(
                    ShopActionKind.SellThenBuy,
                    fit,
                    price,
                    sell.TemplateId,
                    money + sell.Price!.Value - price,
                    fits.SampleCount,
                    top,
                    topShort,
                    topNoRoom
                );
            if (first)
            {
                topShort = price > money ? price - money : null;
                topNoRoom = !room;
            }
        }
        if (upgrade != null)
        {
            var price = offers[upgrade.TemplateId].Price!.Value;
            return new ShopAction(ShopActionKind.Upgrade, upgrade, price, null, money - price, fits.SampleCount, top, topShort, topNoRoom);
        }
        return new ShopAction(ShopActionKind.NothingWorth, null, null, null, money, fits.SampleCount, top, topShort, topNoRoom);
    }

    private static ShopAction Unknown(int sample) =>
        new(ShopActionKind.Unknown, null, null, null, null, sample, null, null, false);

    private static string T(string en, string ko) => L.Resolve(new LocalizedTextSet(en, en, null, en, en, ko, en));

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string F(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);

    /// <summary>One line, e.g. "Suggest: buy Trumpet → slot 3 · 6 gold, 4 left · used by 42% of similar ten-win builds (n=57)".</summary>
    public static string Describe(ShopAction action, Func<Guid, string> nameOf, string? slot = null)
    {
        var parts = new List<string>();
        if (action.Top != null && action.Card?.TemplateId != action.Top.TemplateId)
        {
            if (action.TopShort is { } shortBy)
                parts.Add(F(T("#1 {0} is {1} gold short", "1위 {0}는 {1}골드 부족"), nameOf(action.Top.TemplateId), N(shortBy)));
            else if (action.TopNoRoom)
                parts.Add(F(T("#1 {0}: no board room", "1위 {0}는 보드 칸 없음"), nameOf(action.Top.TemplateId)));
        }
        var fit = action.Card is { } card && action.Kind != ShopActionKind.Upgrade
            ? " · " + F(T("used by {0}% of similar ten-win builds (n={1})", "비슷한 10승 빌드 {0}%가 씀 (n={1})"), N(card.Percent), N(action.SampleCount))
            : string.Empty;
        var slotText = slot == null ? string.Empty : " → " + F(T("slot {0}", "{0}번 칸"), slot);
        var cost = action.Price is { } price && action.GoldLeft is { } left
            ? F(T(" · {0} gold, {1} left", " · {0}골드, {1}골드 남음"), N(price), N(left))
            : string.Empty;
        var prefix = T("Suggest", "추천") + ": ";
        parts.Add(
            action.Kind switch
            {
                ShopActionKind.Buy => prefix + F(T("buy {0}", "{0} 사기"), nameOf(action.Card!.TemplateId)) + slotText + cost + fit,
                ShopActionKind.SellThenBuy => prefix
                    + F(T("sell {0}, buy {1}", "{0} 팔고 {1} 사기"), nameOf(action.Sell!.Value), nameOf(action.Card!.TemplateId))
                    + slotText
                    + cost
                    + fit,
                ShopActionKind.Upgrade => F(T("Same card owned: {0} (tier-up candidate)", "같은 카드 보유: {0} (등급 올리기 후보)"), nameOf(action.Card!.TemplateId)) + cost,
                ShopActionKind.NothingWorth => T("No card worth buying", "살 만한 카드 없음"),
                _ => T("Cannot judge (gold or prices unreadable)", "판단 불가 (골드·가격을 못 읽음)"),
            }
        );
        return string.Join(" · ", parts);
    }
}
