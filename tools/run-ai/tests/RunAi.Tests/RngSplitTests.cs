using RunAi;
using Xunit;

namespace RunAi.Tests;

/// <summary>
/// AI가 쓰는 난수(앞보기의 뒤 화면 뽑기 포함)와 판 진행 난수가 따로다(BPP 2026-12-23 요청).
/// AI가 자기 난수를 얼마나 쓰든 판에 실제로 나오는 진열은 같아야 한다. 같다면 AI가 앞보기에서 뽑은 진열은
/// 판 진행 난수와 무관한 묶음이라, 실제로 나올 진열을 미리 볼 수 없다. local/GameData.db가 있어야 한다.
/// </summary>
public class RngSplitTests
{
    /// <summary>늘 첫 행동을 고르되, 고르기 전에 자기 난수를 burn번 쓴다. 본 진열을 적는다.</summary>
    private sealed class BurnFirst(int burn) : IAgent
    {
        public readonly List<string> Seen = new();
        public string Name => "burn-first";

        public (GameAction, string) Choose(RunState s, IReadOnlyList<GameAction> legal, Random rng)
        {
            for (var i = 0; i < burn; i++)
                rng.Next();
            Seen.Add($"{s.Day}/{s.Hour}/{s.Phase}/{string.Join(",", s.Offers.Select(o => o.Template + o.Tier))}");
            return (legal[0], "첫 행동");
        }
    }

    [Fact]
    public void Agent_random_use_does_not_change_what_the_run_deals()
    {
        var rules = GameDataTests.MakeRules();
        foreach (var seed in new[] { 3, 11 })
        {
            var quiet = new BurnFirst(0);
            var busy = new BurnFirst(97);
            Runner.Play(rules, quiet, new GameDataTests.Always(true), seed, "Jules");
            Runner.Play(rules, busy, new GameDataTests.Always(true), seed, "Jules");
            Assert.True(quiet.Seen.Count > 20, $"시드 {seed}: 본 화면이 너무 적음({quiet.Seen.Count})");
            Assert.Equal(quiet.Seen, busy.Seen);
        }
    }
}
