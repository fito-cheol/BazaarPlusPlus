using System.Text.Json;

namespace CombatSim.Core;

/// <summary>허수아비 측정 한 초의 값. 누적값이며 단위는 체력 수치다.</summary>
public sealed record DummySecond(
    int Second,
    double DamageMean, int DamageP10, int DamageP90,
    double DefenseMean, int DefenseP10, int DefenseP90,
    double SandstormDamage);

/// <summary>허수아비 측정 결과. <see cref="Unsupported"/>가 있으면 계산 불가다.</summary>
public sealed record DummyResult(int Runs, int Seconds, List<DummySecond> Curve, string? Unsupported);

/// <summary>
/// 허수아비 계산: 보드 하나를 행동하지 않고 쓰러지지 않는 상대(카드 없음)와 싸우게 해서
/// 초마다 누적 피해(공격력)와 누적 회복·방어막(방어력)을 잰다.
/// 허수아비 최대 체력은 그 전투의 실제 상대 값이다(상대 체력 비율로 정해지는 피해를 실제에 맞추려고).
/// 피해는 허수아비 체력 감소에서 모래폭풍 피해를 뺀 값이고, 방어력은 내 체력·방어막이 늘어난 양의 합이다.
/// 상대의 방해(감속·빙결·파괴)와 상대에게서 받는 피해는 들어가지 않는다.
/// </summary>
public static class Dummy
{
    /// <summary>저장값에 최대 체력이 없을 때 허수아비 최대 체력.</summary>
    public const int DefaultDummyHealth = 1000;

    /// <summary>저장된 전투에서 한쪽 보드만 떼어 허수아비 전투로 만든다.</summary>
    public static BattleData Board(BattleData battle, bool playerSide)
    {
        var mine = playerSide ? battle.Player : battle.Opponent;
        var foe = playerSide ? battle.Opponent : battle.Player;
        var health = foe.GetValueOrDefault("HealthMax", DefaultDummyHealth);
        return new BattleData
        {
            Id = battle.Id,
            Day = battle.Day,
            RecordedAtMs = battle.RecordedAtMs,
            PlayerHero = playerSide ? battle.PlayerHero : battle.OpponentHero,
            Player = new Dictionary<string, int>(mine),
            Opponent = new Dictionary<string, int> { ["Health"] = health, ["HealthMax"] = health },
            Cards = [.. battle.Cards.Where(c => c.IsPlayer == playerSide).Select(c => Copy(c))],
        };
    }

    private static CardData Copy(CardData c) => new()
    {
        Id = c.Id, Template = c.Template, Name = c.Name, Type = c.Type, IsPlayer = true, Section = c.Section,
        Socket = c.Socket, Size = c.Size, Tier = c.Tier, Enchant = c.Enchant, Tags = [.. c.Tags],
        HiddenTags = [.. c.HiddenTags], Heroes = [.. c.Heroes], Attrs = new Dictionary<string, int>(c.Attrs),
    };

    /// <summary>허수아비 전투(<see cref="Board"/>로 만든 것)를 runs번 돌려 초별 누적값의 평균과 10%·90% 범위를 낸다.</summary>
    public static DummyResult Measure(BattleData board, JsonElement cards, int seconds = 30, int runs = 100)
    {
        var frames = seconds * 20;
        var damage = new int[runs, seconds + 1];
        var defense = new int[runs, seconds + 1];
        var storm = new int[runs, seconds + 1];
        for (var run = 0; run < runs; run++)
        {
            int health = 0, shield = 0, gained = 0;
            var first = true;
            var r = run;
            try
            {
            var start = board.Opponent.GetValueOrDefault("Health", DefaultDummyHealth);
            var engine = new Engine(board, cards, run + 1)
            {
                OpponentImmortal = true,
                FrameEnded = e =>
                {
                    var h = e.Player.V[Attr.Health];
                    var s = e.Player.V[Attr.Shield];
                    if (!first)
                        gained += Math.Max(0, h - health) + Math.Max(0, s - shield);
                    first = false;
                    (health, shield) = (h, s);
                    if ((e.Frame + 1) % 20 == 0)
                    {
                        var second = (e.Frame + 1) / 20;
                        damage[r, second] = start - e.Opponent.V[Attr.Health] - e.SandstormDamage;
                        defense[r, second] = gained;
                        storm[r, second] = e.SandstormDamage;
                        if (second >= seconds)
                            throw new StopMeasure();
                    }
                },
            };
                var result = engine.Run();
                if (result.Outcome == Outcome.Unsupported)
                    return new DummyResult(runs, seconds, [], result.Reason);
                // 시간 전에 전투가 끝나면(내가 모래폭풍 등으로 쓰러짐) 마지막 값을 이어 쓴다.
                for (var second = Math.Max(1, result.Frames / 20); second <= seconds; second++)
                    if (damage[r, second] == 0 && second > 0)
                        (damage[r, second], defense[r, second], storm[r, second]) = (damage[r, second - 1], defense[r, second - 1], storm[r, second - 1]);
            }
            catch (StopMeasure)
            {
            }
            catch (UnsupportedEffectException e)
            {
                return new DummyResult(runs, seconds, [], e.Message);
            }
        }
        var curve = new List<DummySecond>();
        for (var second = 1; second <= seconds; second++)
        {
            var d = Column(damage, second);
            var f = Column(defense, second);
            curve.Add(new DummySecond(second, d.Average(), Percentile(d, 0.1), Percentile(d, 0.9),
                f.Average(), Percentile(f, 0.1), Percentile(f, 0.9), Column(storm, second).Average()));
        }
        return new DummyResult(runs, seconds, curve, null);
    }

    private static int[] Column(int[,] table, int column) =>
        [.. Enumerable.Range(0, table.GetLength(0)).Select(row => table[row, column]).Order()];

    /// <summary>정렬된 값의 분위수(가까운 순위).</summary>
    public static int Percentile(IReadOnlyList<int> sorted, double q) =>
        sorted.Count == 0 ? 0 : sorted[Math.Clamp((int)Math.Ceiling(q * sorted.Count) - 1, 0, sorted.Count - 1)];

    private sealed class StopMeasure : Exception;
}
