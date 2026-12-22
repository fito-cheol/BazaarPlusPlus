using System.Text.Json;
using RunAi;
using Xunit;

namespace RunAi.Tests;

/// <summary>새로고침 횟수와 비용이 카드 자료(RerollRules)를 따른다. local/GameData.db가 있어야 한다.</summary>
public class RerollLimitTests
{
    /// <summary>새로고침할 수 있으면 늘 새로고침하고, 그때의 상점·남은 횟수·비용을 적는다. 그 밖에는 무작위.</summary>
    private sealed class RerollAlways : IAgent
    {
        public readonly List<(string Visit, string Encounter, int Left, int Cost)> Rerolls = new();
        public int Seed;
        public string Name => "reroll-always";

        public (GameAction, string) Choose(RunState s, IReadOnlyList<GameAction> legal, Random rng)
        {
            if (legal.FirstOrDefault(a => a.Kind == "Reroll") is { } r)
            {
                Rerolls.Add(($"{Seed}/{s.Day}/{s.Hour}/{s.Encounter}/{s.EventsChosen}", s.Encounter ?? "", s.RerollsLeft, s.RerollCost));
                return (r, "새로고침");
            }
            return (legal[rng.Next(legal.Count)], "무작위");
        }
    }

    [Fact]
    public void Rerolls_follow_the_card_limit_and_cost_increase()
    {
        var rules = GameDataTests.MakeRules();
        var agent = new RerollAlways();
        for (var seed = 1; seed <= 15; seed++, agent.Seed = seed)
            Runner.Play(rules, agent, new GameDataTests.Always(true), seed, seed % 2 == 0 ? "Jules" : "Karnok");
        Assert.NotEmpty(agent.Rerolls);
        var limited = 0;
        foreach (var visit in agent.Rerolls.GroupBy(x => x.Visit))
        {
            var rr = rules.Data.Card(visit.First().Encounter).GetProperty("SelectionContext").GetProperty("Rules").GetProperty("RerollRules");
            var total = rr.TryGetProperty("TotalAllowedRerolls", out var t) && t.ValueKind == JsonValueKind.Number ? (int?)t.GetDouble() : null;
            var start = (int)rr.GetProperty("StartingCost").GetDouble();
            var step = rr.TryGetProperty("CostIncrease", out var c) && c.ValueKind == JsonValueKind.Number ? (int)c.GetDouble() : 0;
            if (total is { } n)
            {
                limited++;
                Assert.True(visit.Count() <= n, $"{visit.Key}: 허용 {n}번인데 {visit.Count()}번 새로고침");
            }
            Assert.Equal(Enumerable.Range(0, visit.Count()).Select(k => start + k * step), visit.Select(x => x.Cost));
        }
        Assert.True(limited > 0, "횟수가 정해진 상점에서 새로고침한 적이 없음");
    }
}
