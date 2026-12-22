namespace RunAi;

public sealed class LookaheadAgent(Rules rules, EngineFighter fighter, TenWinStats stats) : IAgent
{
    public static OpponentPool Pool = new([]);
    public string Name => "ai";
    public (GameAction, string) Choose(RunState s, IReadOnlyList<GameAction> legal, Random rng) => (legal[0], $"임시 {rules}{fighter}{stats}");
}
