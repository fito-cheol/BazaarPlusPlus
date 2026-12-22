using BazaarPlusPlus.Game.ChoiceGuide;

namespace RunAi;

/// <summary>
/// 목표 빌드에 가까운 정도(0~1). 판 가치 항(RUNAI_BUILD_FIT)과 돌리기 전 확인(fitcheck)이 같은 식을 쓴다.
/// 고친 식(카드마다 따로): 그 카드를 뺀 나머지 가진 카드로 TenWinFitAdvisor.Rank(가까운 40개, 겹친 카드 중앙값 기준 0)를 돌려
/// 점수 = (40개 중 그 카드가 든 수 + 40 × 영웅 전체 비율) / 80. 점수가 영웅 전체 비율 이하이거나 나머지가 0~1종이면 0점.
/// 같은 카드를 여러 장 가지면 등급이 가장 높은 한 장만 센다. 카드 값 = 점수 × 크기 × 등급 계수((등급+1)/4, 최대 1), 합 / 40.
/// 고치기 전 식(old): 가진 카드 전체로 빌드를 고르고(중앙값 기준 2) 같은 카드들의 비율을 센다(비교용으로만 남김).
/// </summary>
public static class BuildFit
{
    public readonly record struct Held(Guid Id, int Size, int Tier);

    public static double Score(IReadOnlyList<IReadOnlyCollection<Guid>> builds, IReadOnlyList<Held> cards, bool old,
        System.Collections.Concurrent.ConcurrentDictionary<string, double>? cache = null)
    {
        if (builds.Count == 0)
            return 0;
        var best = cards.Where(c => c.Id != Guid.Empty).GroupBy(c => c.Id).Select(g => g.OrderByDescending(c => c.Tier).First()).ToList();
        if (best.Count < 2)
            return 0;
        double sum = 0;
        if (old)
        {
            var rank = TenWinFitAdvisor.Rank(builds, best.Select(c => c.Id), best.Select(c => c.Id));
            var share = rank.Fits.ToDictionary(f => f.TemplateId, f => f.SampleCount == 0 ? 0 : f.MatchCount / (double)f.SampleCount);
            sum = cards.Where(c => c.Id != Guid.Empty).Sum(c => share.GetValueOrDefault(c.Id) * c.Size * TierFactor(c.Tier));
            return Math.Min(1.0, sum / 40.0);
        }
        foreach (var c in best)
        {
            var rest = best.Where(x => x.Id != c.Id).Select(x => x.Id).ToList();
            double CardScore()
            {
                var heroShare = builds.Count(b => b.Contains(c.Id)) / (double)builds.Count;
                var rank = TenWinFitAdvisor.Rank(builds, rest, [c.Id], TenWinFitAdvisor.NearestCount, 0);
                var fit = rank.Fits.Count == 0 || rank.SampleCount == 0 ? 0 : rank.Fits[0].MatchCount * 40.0 / rank.SampleCount;
                var score = (fit + 40 * heroShare) / 80;
                return score <= heroShare ? 0 : score;
            }
            var s = cache != null ? cache.GetOrAdd(c.Id + "|" + string.Join(",", rest.Order()), _ => CardScore()) : CardScore();
            sum += s * c.Size * TierFactor(c.Tier);
        }
        return Math.Min(1.0, sum / 40.0);
    }

    private static double TierFactor(int tier) => Math.Min(1.0, (tier + 1) / 4.0);
}
