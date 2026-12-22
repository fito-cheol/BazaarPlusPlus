// 가상 판에서 모드의 상점 추천 코드(Advisor 폴더, feature/upstream-6.6.1 65f389d0에서 복사)를 컴파일하기 위한 대체 구현.
// 추천 결정에는 쓰이지 않고, 설명 문구만 한국어로 고른다. 모드 파일은 고치지 않는다.
namespace BazaarPlusPlus.Localization;

public sealed record LocalizedTextSet(string En, string En2, string? Unused, string En3, string En4, string Ko, string En5);

public static class L
{
    public static string Resolve(LocalizedTextSet set) => set.Ko;
}
