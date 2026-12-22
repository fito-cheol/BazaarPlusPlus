#nullable enable

using System.Globalization;
using BazaarPlusPlus.Localization;

namespace BazaarPlusPlus.Game.ChoiceGuide;

/// <summary>A card in the shop, or an owned card that could be sold to afford one.</summary>
public sealed record ShopActionCard(Guid TemplateId, int? Price);

/// <summary>
/// Ten-win value of a set of owned cards: among the hero's ten-win builds that contain them all
/// (or half of them when that sample is too small), the share of recorded runs that reached ten
/// wins. Statistics and fixed card data only; no combat is calculated.
/// </summary>
public sealed record BoardValue(int TenWinRuns, int CompletedRuns, int BuildCount)
{
    public static readonly BoardValue None = new(0, 0, 0);

    /// <summary>Percent, or null when no build matched.</summary>
    public int? Percent =>
        CompletedRuns == 0 ? null : (int)Math.Round(TenWinRuns * 100.0 / CompletedRuns);
}

/// <summary>One reference build as the advisor sees it: its cards and its run counts.</summary>
public sealed record BoardValueBuild(IReadOnlyCollection<Guid> Cards, int TenWinRuns, int CompletedRuns);

public enum ShopActionKind
{
    Buy,
    SellThenBuy,
    Reroll,
    Leave,
}

public sealed record ShopAction(
    ShopActionKind Kind,
    Guid? Buy,
    int? Price,
    Guid? Sell,
    int GoldLeft,
    BoardValue Before,
    BoardValue After
);

public static class ShopActionAdvisor
{
    public const int MinimumSample = 5;

    public static BoardValue Value(IReadOnlyList<BoardValueBuild> builds, IEnumerable<Guid> owned)
    {
        var set = owned.Where(id => id != Guid.Empty).Distinct().ToArray();
        if (builds.Count == 0)
            return BoardValue.None;
        IEnumerable<BoardValueBuild> sample = builds.Where(b => set.All(b.Cards.Contains)).ToArray();
        if (sample.Count() < MinimumSample && set.Length > 1)
        {
            var half = (set.Length + 1) / 2;
            sample = builds.Where(b => set.Count(b.Cards.Contains) >= half).ToArray();
        }
        var list = sample.ToArray();
        return new BoardValue(
            list.Sum(b => b.TenWinRuns),
            list.Sum(b => b.CompletedRuns),
            list.Length
        );
    }

    /// <summary>
    /// The single shop action to suggest. Buys the affordable card that raises the board value
    /// most (selling the owned card whose loss costs least when gold is short); otherwise rerolls
    /// when it is affordable, otherwise saves the gold.
    /// </summary>
    public static ShopAction Recommend(
        IReadOnlyList<BoardValueBuild> builds,
        IReadOnlyList<ShopActionCard> owned,
        IReadOnlyList<ShopActionCard> shop,
        int gold,
        int? rerollCost
    )
    {
        var ownedIds = owned.Select(card => card.TemplateId).ToArray();
        var before = Value(builds, ownedIds);
        ShopAction? best = null;
        foreach (var card in shop)
        {
            if (card.Price is not { } price)
                continue;
            if (price <= gold)
            {
                var after = Value(builds, ownedIds.Append(card.TemplateId));
                Consider(new ShopAction(ShopActionKind.Buy, card.TemplateId, price, null, gold - price, before, after));
                continue;
            }
            foreach (var sell in owned)
            {
                if (sell.Price is not { } refund || price > gold + refund)
                    continue;
                var rest = ownedIds.ToList();
                rest.Remove(sell.TemplateId);
                rest.Add(card.TemplateId);
                Consider(
                    new ShopAction(
                        ShopActionKind.SellThenBuy,
                        card.TemplateId,
                        price,
                        sell.TemplateId,
                        gold + refund - price,
                        before,
                        Value(builds, rest)
                    )
                );
            }
        }
        if (best != null)
            return best;
        if (rerollCost is { } cost && cost <= gold)
            return new ShopAction(ShopActionKind.Reroll, null, cost, null, gold - cost, before, before);
        return new ShopAction(ShopActionKind.Leave, null, null, null, gold, before, before);

        // Only a buy that raises the value over a real sample is suggested.
        void Consider(ShopAction action)
        {
            if (
                action.After.BuildCount < MinimumSample
                || action.After.Percent is not { } after
                || (before.Percent is { } now && after <= now)
            )
                return;
            if (best == null || after > best.After.Percent || (after == best.After.Percent && action.GoldLeft > best.GoldLeft))
                best = action;
        }
    }

    /// <summary>"Suggest: buy Trumpet → slot 3 · 6 gold, 4 left · value 31%→38% (n=57)".</summary>
    public static string Describe(ShopAction action, Func<Guid, string> nameOf, string? slot = null)
    {
        static string N(int value) => value.ToString(CultureInfo.InvariantCulture);
        var prefix = L.Resolve(new LocalizedTextSet("Suggest", "建议", null, "Tipp", "Sugestão", "추천", "Consiglio")) + ": ";
        var value =
            action.After.Percent is { } after
                ? $" · {L.Resolve(new LocalizedTextSet("ten-win", "十胜", null, "ten-win", "ten-win", "10승", "ten-win"))} "
                    + $"{(action.Before.Percent is { } now ? N(now) + "%→" : string.Empty)}{N(after)}% (n={N(action.After.BuildCount)})"
                : string.Empty;
        var gold = L.Resolve(new LocalizedTextSet("gold", "金币", null, "Gold", "ouro", "골드", "oro"));
        var left = L.Resolve(new LocalizedTextSet("left", "剩余", null, "übrig", "restante", "남음", "rimasto"));
        var slotText = slot == null ? string.Empty : " → " + slot;
        return action.Kind switch
        {
            ShopActionKind.Buy => prefix
                + string.Format(
                    CultureInfo.InvariantCulture,
                    L.Resolve(new LocalizedTextSet("buy {0}", "购买{0}", null, "{0} kaufen", "comprar {0}", "{0} 사기", "compra {0}")),
                    nameOf(action.Buy!.Value)
                )
                + $"{slotText} · {N(action.Price!.Value)}{gold}, {N(action.GoldLeft)}{gold} {left}{value}",
            ShopActionKind.SellThenBuy => prefix
                + string.Format(
                    CultureInfo.InvariantCulture,
                    L.Resolve(new LocalizedTextSet("sell {0}, buy {1}", "出售{0}，购买{1}", null, "{0} verkaufen, {1} kaufen", "vender {0}, comprar {1}", "{0} 팔고 {1} 사기", "vendi {0}, compra {1}")),
                    nameOf(action.Sell!.Value),
                    nameOf(action.Buy!.Value)
                )
                + $"{slotText} · {N(action.Price!.Value)}{gold}, {N(action.GoldLeft)}{gold} {left}{value}",
            ShopActionKind.Reroll => prefix
                + L.Resolve(new LocalizedTextSet("reroll", "刷新", null, "neu würfeln", "atualizar", "새로고침", "rinnova"))
                + $" · {N(action.Price!.Value)}{gold}, {N(action.GoldLeft)}{gold} {left}",
            _ => prefix
                + L.Resolve(new LocalizedTextSet("save gold and leave", "存钱离开", null, "Gold sparen", "guardar ouro", "돈 아끼고 나가기", "risparmia"))
                + $" · {N(action.GoldLeft)}{gold}",
        };
    }
}
