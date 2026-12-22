"""사용자 돈 쓰는 기준(k-0063~k-0065) 비교: 연습용 시드에서만.

사용법: python -I report/spend_compare.py <기준 이름> <비교 이름...>
예: python -I report/spend_compare.py ai-sp0 ai-sp1 ai-sp2 ai-sp4 ai-sp7
local/play/<이름>-dev-1-100.jsonl을 읽어 영웅별로 평균 승수, 8승 이상·10승 비율,
3·6·9일 PvP 승률, 끝난 시점의 지갑 골드와 카드에 묶인 판매가를 적는다.
같은 시드 짝 차이와 95% 부트스트랩 구간(1만 번, 시드 2), 판단 불가 판을 그때까지 승수~10승으로 넣은 범위를 함께 낸다.
"""
import json
import random
import re
import sys
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")
PLAY = Path(__file__).resolve().parent.parent / "local" / "play"
PVP = re.compile(r"^D(\d+) PvP vs [^:]+: (승|패)( \(등급 가정 하나\))?$")


def load(name):
    runs = {}
    for f in PLAY.glob(f"{name}-dev-*.jsonl"):
        for line in f.open(encoding="utf-8"):
            r = json.loads(line)
            runs[r["Seed"]] = r
    return runs


def decided(r):
    return r["Finished"] and r.get("Undecided") is None


def boot(values, seed=2):
    if not values:
        return (float("nan"), float("nan"))
    rng = random.Random(seed)
    stats = sorted(sum(rng.choice(values) for _ in values) / len(values) for _ in range(10000))
    return stats[249], stats[9749]


def day_rate(runs, day):
    won = total = 0
    for r in runs:
        for line in r["Log"]:
            m = PVP.match(line)
            if m and int(m.group(1)) == day:
                total += 1
                won += m.group(2) == "승"
    return f"{won / total:.0%} ({total})" if total else "—"


def summary(runs):
    d = [r for r in runs if decided(r)]
    if not d:
        return "판정된 판 없음"
    mean = sum(r["Victories"] for r in d) / len(d)
    eight = sum(r["Victories"] >= 8 for r in d) / len(d)
    ten = sum(r["Victories"] >= 10 for r in d) / len(d)
    gold = sum(r.get("GoldEnd", 0) for r in d) / len(d)
    tied = sum(r.get("TiedValueEnd", 0) for r in d) / len(d)
    return (f"{len(runs)}판(판단 불가 {len(runs) - len(d)}) | {mean:.2f} | {eight:.0%} | {ten:.0%} | "
            f"{day_rate(d, 3)} | {day_rate(d, 6)} | {day_rate(d, 9)} | {gold:.0f} | {tied:.0f}")


def main():
    base, others = sys.argv[1], sys.argv[2:]
    data = {n: load(n) for n in [base, *others]}
    seeds = sorted(set.intersection(*(set(v) for v in data.values())))
    heroes = sorted({data[base][s]["Hero"] for s in seeds})
    print(f"시드 {len(seeds)}개, 영웅 {', '.join(heroes)}\n")
    print("| 영웅 | 설정 | 판 | 평균 승수 | 8승 이상 | 10승 | 3일 PvP 승률(전투 수) | 6일 | 9일 | 끝 지갑 골드 | 끝 카드 묶인 판매가 |")
    print("|---|---|---|---|---|---|---|---|---|---|---|")
    for h in heroes:
        hs = [s for s in seeds if data[base][s]["Hero"] == h]
        for n in [base, *others]:
            print(f"| {h} | {n} | {summary([data[n][s] for s in hs])} |")
    print("\n| 영웅 | 비교 − 기준 | 짝 판 | 짝에서 빠진 시드(비교 / 기준 판단 불가) | 평균 승수 차이 (95% 구간) | 판단 불가를 비교 쪽에 가장 불리~유리하게 넣은 차이 | 결론 |")
    print("|---|---|---|---|---|---|---|")
    for h in heroes:
        hs = [s for s in seeds if data[base][s]["Hero"] == h]
        for n in others:
            both = [s for s in hs if decided(data[n][s]) and decided(data[base][s])]
            diff = [data[n][s]["Victories"] - data[base][s]["Victories"] for s in both]
            lo, hi = boot(diff)
            mean = sum(diff) / len(diff) if diff else float("nan")

            def low(r):
                return r["Victories"]

            def high(r):
                return r["Victories"] if decided(r) else 10

            worst = sum(low(data[n][s]) - high(data[base][s]) for s in hs) / len(hs)
            best = sum(high(data[n][s]) - low(data[base][s]) for s in hs) / len(hs)
            miss_n = sum(not decided(data[n][s]) for s in hs)
            miss_b = sum(not decided(data[base][s]) for s in hs)
            # 짝 비교의 결론(구간이 0을 넘으면 낫다, 0 아래면 못하다, 걸치면 차이 확인 안 됨)이
            # 판단 불가 판을 최소(그때까지 승수)~최대(10승)로 넣은 범위에서도 같은 쪽인지 본다. 아니면 「판단 불가」.
            verdict = "낫다" if lo > 0 else "못하다" if hi < 0 else "차이 확인 안 됨"
            if verdict == "낫다" and worst <= 0 or verdict == "못하다" and best >= 0:
                verdict = "판단 불가(판단 불가 판을 넣으면 뒤집힘)"
            print(f"| {h} | {n} − {base} | {len(both)} | {miss_n} / {miss_b} | {mean:+.2f} ({lo:+.2f}~{hi:+.2f}) | {worst:+.2f} ~ {best:+.2f} | {verdict} |")


if __name__ == "__main__":
    main()
