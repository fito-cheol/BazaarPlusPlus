"""골드 가치 표 V(날, 시간, 골드)를 상점 기록(local/shoplog)으로 거꾸로 계산한다.

V(d, h, g) = 그 시간 시작에 g골드를 들고 있을 때, 판이 끝날 때까지 남은 상점에서 골드로 얻을 판 가치 이득의 기댓값.
- 상점 한 번(기록 한 줄) = 그 줄의 카드 중 하나를 사거나 사지 않는다: max(안 사기 V(g), 가장 좋은 「이득 + V(g − 가격)」).
- 시간 h의 상점 횟수 = 그 시간 기록 수 / 그날까지 살아남은 판 수(소수 부분은 그 확률로 한 번 더).
- 날이 바뀌면 다음 날 수입(그날 기록의 수입 평균)을 더하고, 다음 날까지 살아남는 비율을 곱한다. 판이 끝난 뒤의 가치는 0.
- 이득은 골드 가치 0으로 돌린 판에서 잰 「골드를 뺀 판 가치 이득」이고, 음수면 사지 않는다.
한계: 카드 이득은 그때 보드에 따라 달라서 이 표는 상점 기록 전체의 평균이다.

사용: python -I report/gold_table.py <결과 이름 ...>   예: ai-tbl-dev-201-300 ai-pyg-tbl-dev-201-300
출력: data/gold-value.tsv (날, 시간, 기록 수, 표본 적음 표시, g=0..300의 값)
"""
import json, math, sys
from collections import defaultdict
from pathlib import Path

import numpy as np

sys.stdout.reconfigure(encoding="utf-8")
G = 300
SPARSE = 20


def load(names):
    recs, days = [], []
    for n in names:
        recs += [json.loads(l) for l in open(Path("local/shoplog") / f"{n}.jsonl", encoding="utf-8")]
        days += [json.loads(l)["Day"] for l in open(Path("local/play") / f"{n}.jsonl", encoding="utf-8")]
    return recs, days


def build(recs, days):
    by = defaultdict(list)
    income = defaultdict(list)
    for r in recs:
        by[(r["day"], r["hour"])].append([(o["price"], o["gain"]) for o in r["offers"] if o["gain"] is not None and o["gain"] > 0])
        income[r["day"]].append(r["income"])
    dmax = max(d for d, _ in by)
    hmax = max(h for _, h in by)
    alive = {d: sum(x >= d for x in days) for d in range(1, dmax + 2)}
    W = np.zeros(G + 1)  # dmax 다음 날 시작의 가치 = 0
    table = {}
    gs = np.arange(G + 1)
    for d in range(dmax, 0, -1):
        # 날 끝: 다음 날까지 살아남으면 다음 날 수입을 받고 다음 날 시작의 가치.
        q = alive[d + 1] / alive[d] if alive[d] else 0.0
        inc = round(np.mean(income[d + 1])) if income.get(d + 1) else 0
        W = q * W[np.minimum(gs + inc, G)]
        table[(d, hmax + 1)] = (W.copy(), 0)
        for h in range(hmax, 0, -1):
            shops = by.get((d, h), [])
            m = len(shops) / alive[d] if alive[d] else 0.0
            whole, frac = int(m), m - int(m)

            def step(W):
                if not shops:
                    return W
                acc = np.zeros(G + 1)
                for offers in shops:
                    best = W.copy()
                    for price, gain in offers:
                        if price > G:
                            continue
                        cand = np.full(G + 1, -np.inf)
                        cand[price:] = gain + W[: G + 1 - price]
                        best = np.maximum(best, cand)
                    acc += best
                return acc / len(shops)

            for _ in range(whole):
                W = step(W)
            if frac > 0:
                W = frac * step(W) + (1 - frac) * W
            table[(d, h)] = (W.copy(), len(shops))
    return table, hmax


def check(table):
    """골드가 늘 때 값이 줄지 않고, 끝없이 늘지 않는지(마지막 50골드의 증가가 처음 50골드의 증가보다 작음)."""
    for (d, h), (v, _) in table.items():
        assert np.all(np.diff(v) >= -1e-12), f"D{d}H{h}: 골드가 늘었는데 값이 줄어듦"
        if v[50] - v[0] > 1e-9:
            assert v[G] - v[G - 50] <= v[50] - v[0] + 1e-12, f"D{d}H{h}: 골드를 많이 모을수록 더 빨리 늘어남"


def main():
    recs, days = load(sys.argv[1:])
    table, hmax = build(recs, days)
    check(table)
    out = Path("data/gold-value.tsv")
    with open(out, "w", encoding="utf-8", newline="\n") as f:
        f.write(f"# 골드 가치 표 V(날, 시간, 골드). 출처: {' '.join(sys.argv[1:])}(상점 기록 {len(recs)}줄, 판 {len(days)}개). "
                f"시간 {hmax + 1}은 그날 상점이 끝난 뒤. 표본 적음 = 그 시간 상점 기록 {SPARSE}줄 미만. 만든 방법: report/gold_table.py\n")
        f.write("day\thour\trecords\tsparse\t" + ",".join(f"g{g}" for g in range(G + 1)) + "\n")
        for (d, h) in sorted(table):
            v, n = table[(d, h)]
            f.write(f"{d}\t{h}\t{n}\t{int(h <= hmax and n < SPARSE)}\t" + ",".join(f"{x:.5f}" for x in v) + "\n")
    print(f"{out}: 칸 {len(table)}개, 표본 적은 칸 {sum(1 for (d, h), (_, n) in table.items() if h <= hmax and n < SPARSE)}개")
    for d in (1, 3, 6, 9):
        if (d, 1) in table:
            v = table[(d, 1)][0]
            print(f"D{d}H1: V(0)={v[0]:.3f} V(10)={v[10]:.3f} V(30)={v[30]:.3f} V(60)={v[60]:.3f} V(120)={v[120]:.3f} V(300)={v[300]:.3f}")


if __name__ == "__main__":
    main()
