using System.Text.Json;

namespace RunAi;

public interface IAgent
{
    string Name { get; }

    /// <summary>합법 행동 중 하나와 이유 한 줄.</summary>
    (GameAction Action, string Why) Choose(RunState s, IReadOnlyList<GameAction> legal, Random rng);
}

/// <summary>기준 1: 합법 행동을 고르게 무작위로 고른다.</summary>
public sealed class RandomAgent : IAgent
{
    public string Name => "random" + Environment.GetEnvironmentVariable("RUNAI_TAG");

    public (GameAction, string) Choose(RunState s, IReadOnlyList<GameAction> legal, Random rng) =>
        (legal[rng.Next(legal.Count)], "무작위");
}

/// <summary>10승 빌드 통계(builds.json). 모드의 TenWinFitAdvisor와 같은 표본 좁히기를 쓴다.</summary>
public sealed class TenWinStats
{
    private readonly Dictionary<string, List<HashSet<string>>> _byHero = [];

    public TenWinStats(string buildsJson)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(buildsJson));
        var cards = doc.RootElement.GetProperty("cards").EnumerateArray().Select(x => x.GetString()!.ToLowerInvariant()).ToArray();
        foreach (var hero in doc.RootElement.GetProperty("heroes").EnumerateObject())
        {
            var list = new List<HashSet<string>>();
            foreach (var build in hero.Value.GetProperty("builds").EnumerateArray())
                list.Add(build[0].EnumerateArray().Select(i => cards[i.GetInt32()]).ToHashSet());
            _byHero[hero.Name] = list;
        }
    }

    public bool Has(string hero) => _byHero.ContainsKey(hero);

    private readonly Dictionary<string, IReadOnlyList<IReadOnlyCollection<Guid>>> _guids = [];

    /// <summary>모드 상점 추천(ShopActionAdvisor)에 넘길 영웅의 10승 빌드(카드 id 묶음).</summary>
    public IReadOnlyList<IReadOnlyCollection<Guid>> HeroBuilds(string hero)
    {
        lock (_guids)
        {
            if (!_guids.TryGetValue(hero, out var list))
                _guids[hero] = list = _byHero.TryGetValue(hero, out var b)
                    ? b.Select(x => (IReadOnlyCollection<Guid>)x.Select(Guid.Parse).ToHashSet()).ToList()
                    : [];
            return list;
        }
    }

    /// <summary>후보마다 「보유 카드를 닮은 10승 빌드 중 그 카드가 든 비율」. 모드와 같은 기준(전부 포함 → 절반 포함 → 영웅 전체, 표본 20).</summary>
    public double Fit(string hero, IEnumerable<string> owned, string candidate)
    {
        if (!_byHero.TryGetValue(hero, out var builds) || builds.Count == 0)
            return 0;
        var ownedSet = owned.Distinct().ToArray();
        IReadOnlyList<HashSet<string>> sample = builds;
        if (ownedSet.Length > 0)
        {
            var all = builds.Where(b => ownedSet.All(b.Contains)).ToList();
            var half = builds.Where(b => ownedSet.Count(b.Contains) >= (ownedSet.Length + 1) / 2).ToList();
            if (all.Count >= 20)
                sample = all;
            else if (half.Count >= 20)
                sample = half;
        }
        return (double)sample.Count(b => b.Contains(candidate)) / sample.Count;
    }
}

/// <summary>기준 2: 10승 적합도만 따른다. 상점·보상에서 적합도가 가장 높은 것을 사고, 만남은 무작위로 고른다.</summary>
public sealed class TenWinAgent(TenWinStats stats) : IAgent
{
    public string Name => "tenwin" + Environment.GetEnvironmentVariable("RUNAI_TAG");

    public (GameAction, string) Choose(RunState s, IReadOnlyList<GameAction> legal, Random rng)
    {
        var owned = s.Items.Select(i => i.Template).ToList();
        var takes = legal.Where(a => a.Kind is "Buy" or "Pick").ToList();
        if (takes.Count > 0)
        {
            var best = takes.Select(a => (a, fit: stats.Fit(s.Hero, owned, s.Offers[a.Index].Template)))
                .OrderByDescending(x => x.fit).ThenBy(x => s.Offers[x.a.Index].Price).First();
            // 적합도 0이어도 보상(무료)은 받는다. 상점은 적합도가 있을 때만 산다.
            if (best.fit > 0 || best.a.Kind == "Pick")
                return (best.a, $"10승 적합도 {best.fit:P0}: {s.Offers[best.a.Index].Name}");
        }
        if (legal.FirstOrDefault(a => a.Kind == "Exit") is { } exit)
            return (exit, "적합한 상품 없음");
        var enc = legal.Where(a => a.Kind == "Encounter").ToList();
        if (enc.Count > 0)
            return (enc[rng.Next(enc.Count)], "만남은 적합도 기준이 없어 무작위");
        return (legal[rng.Next(legal.Count)], "무작위");
    }
}
