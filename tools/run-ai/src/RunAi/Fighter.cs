using System.Collections.Concurrent;
using CombatSim.Core;

namespace RunAi;

/// <summary>tools/combat-sim 엔진으로 전투를 계산한다. 엔진은 읽기만 하고 고치지 않는다.</summary>
public sealed class EngineFighter(GameData data) : IFighter
{
    private long _fights, _unsupported;
    public static readonly ConcurrentDictionary<string, int> Reasons = new();
    public long Fights => Interlocked.Read(ref _fights);
    public long Unsupported => Interlocked.Read(ref _unsupported);

    public BattleData Build(RunState s, Opponent o)
    {
        var battle = new BattleData
        {
            Id = "virtual", Day = s.Day, PlayerHero = s.Hero, OpponentHero = o.Hero,
            Player = new() { ["Health"] = s.HealthMax, ["HealthMax"] = s.HealthMax, ["RageMax"] = 100, ["EnragedDurationMax"] = 5000 },
            Opponent = new(o.Attributes),
        };
        foreach (var c in s.Items.Where(i => i.Section == "Hand"))
            battle.Cards.Add(Opponent.MakeCard(data, c.Id, c.Template, c.Tier, true, "Hand", c.Socket));
        foreach (var c in s.Skills)
            battle.Cards.Add(Opponent.MakeCard(data, c.Id, c.Template, c.Tier, true, "Skill", -1));
        foreach (var c in o.Cards)
        {
            var copy = new CardData
            {
                Id = c.Id, Template = c.Template, Name = c.Name, Type = c.Type, IsPlayer = false, Section = c.Section,
                Socket = c.Socket, Size = c.Size, Tier = c.Tier, Enchant = c.Enchant, Tags = c.Tags, HiddenTags = c.HiddenTags,
                Heroes = c.Heroes, Attrs = new(c.Attrs),
            };
            battle.Cards.Add(copy);
        }
        return battle;
    }

    /// <summary>엔진을 한 번 돌린다. null = 계산 불가.</summary>
    public bool? Once(RunState s, Opponent o, int seed)
    {
        SimulationResult r;
        try
        {
            r = Engine.Simulate(Build(s, o), data.Cards, seed);
        }
        catch (Exception e)
        {
            Reasons.AddOrUpdate("예외 " + e.GetType().Name, 1, (_, n) => n + 1);
            return null;
        }
        if (r.Outcome == Outcome.Unsupported)
        {
            Reasons.AddOrUpdate(r.Reason ?? "?", 1, (_, n) => n + 1);
            return null;
        }
        // 시간 초과는 패배로 본다(추정: 실제 게임은 모래폭풍으로 결국 끝남).
        return r.Outcome == Outcome.PlayerWins;
    }

    public (bool Won, bool Computed) Fight(RunState s, Opponent o, Random rng)
    {
        Interlocked.Increment(ref _fights);
        var result = Once(s, o, rng.Next());
        if (result is { } won)
            return (won, true);
        Interlocked.Increment(ref _unsupported);
        return (rng.NextDouble() < 0.5, false);
    }

    /// <summary>앞보기용 승률: 상대 여럿 × 시드 여럿. 계산 불가는 빼고, 모두 불가면 0.5.</summary>
    public double WinRate(RunState s, IReadOnlyList<Opponent> opponents, int seeds, int baseSeed)
    {
        int wins = 0, total = 0;
        for (var i = 0; i < opponents.Count; i++)
            for (var k = 0; k < seeds; k++)
                if (Once(s, opponents[i], baseSeed + i * 7919 + k) is { } won)
                {
                    total++;
                    wins += won ? 1 : 0;
                }
        return total == 0 ? 0.5 : (double)wins / total;
    }
}
