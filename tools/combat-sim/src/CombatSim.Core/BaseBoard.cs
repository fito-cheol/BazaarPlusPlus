using System.Text.Json;

namespace CombatSim.Core;

/// <summary>
/// 기록 보드(오라가 더해진 값)를 기본값 보드(AttrsAreBase)로 바꾼다. 카드를 빼거나 값을 바꾸는 계산은 이 보드 위에서 해야
/// 빠진 카드의 오라가 기본값에 굳지 않고, 남은 오라는 엔진이 시작 때 다시 더한다.
/// </summary>
public static class BaseBoard
{
    /// <summary>원래 보드에서 엔진이 구한 기본값(오라 뺀 값)으로 바꾼 복사본. 오라는 엔진이 시작 때 다시 더한다.</summary>
    public static BattleData From(BattleData battle, JsonElement cards)
    {
        var engine = new Engine(battle, cards, 1);
        var b = JsonSerializer.Deserialize<BattleData>(JsonSerializer.Serialize(battle))!;
        foreach (var c in b.Cards)
        {
            var card = engine.Find(c.Id);
            if (card == null)
                continue;
            foreach (var k in c.Attrs.Keys.ToList())
                c.Attrs[k] = (int)Math.Round(card.Base[Attr.Id(k)]);
            c.AttrsAreBase = true;
        }
        foreach (var (data, player) in new[] { (b.Player, engine.Player), (b.Opponent, engine.Opponent) })
            foreach (var k in data.Keys.ToList())
                data[k] = (int)Math.Round(player.Base[Attr.Id(k)]);
        b.PlayerAttrsAreBase = b.OpponentAttrsAreBase = true;
        return b;
    }

}
