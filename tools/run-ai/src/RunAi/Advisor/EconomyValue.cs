#nullable enable

using System.Globalization;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

public enum EconomyEarn
{
    /// <summary>Gold-valued items into the wallet at day start (Spare Change).</summary>
    WalletPerDay,

    /// <summary>The card's own sell price rises at day start: money is held in the card.</summary>
    SellPerDay,

    /// <summary>The card's own sell price rises at hour start; hours per day are unconfirmed.</summary>
    SellPerHour,
}

/// <summary>A single, fixed gain read from the card definition at the card's tier.</summary>
public sealed record EconomyGain(EconomyEarn Earn, int Amount)
{
    /// <summary>Items the card adds each day; each needs a free slot.</summary>
    public int Items { get; init; }

    /// <summary>The amount assumes those items are sold the same day (Money Tree).</summary>
    public bool SellItems { get; init; }
}

public enum EconomyEffectKind
{
    /// <summary>The card's own sell price +Amount at day start.</summary>
    SellPriceAtDay,

    /// <summary>The card's own sell price +Amount at hour start.</summary>
    SellPriceAtHour,

    /// <summary>Count copies of Item (each worth Amount) at day start.</summary>
    ItemsAtDay,

    /// <summary>The card's own sell price +Amount whenever an Item is sold.</summary>
    SellBonusWhenSold,

    /// <summary>Items given on sale, level-up or similar: left out, so the gain is a lower bound.</summary>
    Ignored,

    /// <summary>Gold or income, random values, other items at day/hour start: no number.</summary>
    Unknown,
}

/// <summary>One money-related ability of a card at a tier, as read from the card definition.</summary>
public sealed record EconomyEffect(EconomyEffectKind Kind, int Amount = 0, int Count = 0, Guid Item = default);

/// <summary>
/// Break-even of an economy card from card data only: (buy - sell) / gain. Cards whose gain is not
/// one fixed source get no number. Hour-based gains are given as a count of hour starts.
/// </summary>
public static class EconomyValue
{
    /// <summary>The single fixed daily gain of a card's effects, or null when there is none.</summary>
    public static EconomyGain? GainOf(IEnumerable<EconomyEffect> effects)
    {
        var list = effects.Where(e => e.Kind != EconomyEffectKind.Ignored).ToArray();
        if (list.Any(e => e.Kind == EconomyEffectKind.Unknown || (e.Kind != EconomyEffectKind.ItemsAtDay && e.Amount <= 0)))
            return null;
        var main = list.Where(e => e.Kind != EconomyEffectKind.SellBonusWhenSold).ToArray();
        var bonus = list.Where(e => e.Kind == EconomyEffectKind.SellBonusWhenSold).ToArray();
        if (main.Length != 1 || bonus.Length > 1)
            return null;
        var gain = main[0] switch
        {
            { Kind: EconomyEffectKind.SellPriceAtDay } e => new EconomyGain(EconomyEarn.SellPerDay, e.Amount),
            { Kind: EconomyEffectKind.SellPriceAtHour } e => new EconomyGain(EconomyEarn.SellPerHour, e.Amount),
            { Kind: EconomyEffectKind.ItemsAtDay, Count: > 0, Amount: > 0 } e => new EconomyGain(EconomyEarn.WalletPerDay, e.Count * e.Amount) { Items = e.Count },
            _ => null,
        };
        if (gain == null || bonus.Length == 0)
            return gain;
        // The sale bonus counts only for the items this card gives each day, sold the same day.
        return main[0].Kind == EconomyEffectKind.ItemsAtDay && bonus[0].Item == main[0].Item
            ? gain with { Amount = gain.Amount + main[0].Count * bonus[0].Amount, SellItems = true }
            : null;
    }

    public static double? Breakeven(int buy, int sell, EconomyGain? gain) =>
        gain is { Amount: > 0 } g ? (double)(buy - sell) / g.Amount : null;

    private static string T(string en, string ko) => L.Resolve(new LocalizedTextSet(en, en, null, en, en, ko, en));

    private static string N(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>"buy Caviar · breaks even in 2 days", or the hour-count form; null without a fixed gain.</summary>
    public static string? Describe(string name, int buy, int sell, EconomyGain? gain)
    {
        if (gain == null || Breakeven(buy, sell, gain) is not { } even)
            return null;
        var count = Math.Max(1, (int)Math.Ceiling(even - 1e-9));
        var buyText = string.Format(CultureInfo.InvariantCulture, T("buy {0}", "{0} 사기"), name);
        if (gain.Earn == EconomyEarn.SellPerHour)
            return buyText
                + string.Format(
                    CultureInfo.InvariantCulture,
                    T(" · sell price +{0} each hour start · even after {1}", " · 시간 시작 때마다 판매가 +{0} · {1}번이면 본전"),
                    N(gain.Amount),
                    N(count)
                );
        return buyText
            + string.Format(
                CultureInfo.InvariantCulture,
                gain.SellItems
                    ? T(" · selling the change daily, breaks even in {0} day(s)", " · 잔돈을 매일 팔면 {0}일이면 본전")
                    : T(" · breaks even in {0} day(s)", " · {0}일이면 본전"),
                N(count)
            );
    }

    /// <summary>Money held in the card's sell price, not in the wallet.</summary>
    public static bool HeldInCard(EconomyGain? gain) =>
        gain?.Earn is EconomyEarn.SellPerDay or EconomyEarn.SellPerHour;
}
