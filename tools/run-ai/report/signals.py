"""성공 신호 집계: python -I report/signals.py <기준 이름> <비교 이름...> (local/play/<이름>-dev-*.jsonl)
설정마다: 판, 판정 판, 평균 승수(판정 판), 그날 마지막 상점 골드 중앙값(1~8일), 3~7일차 칸 만들기 구매 수(판당),
하루 돈 내는 상점 방문 수, 끝 골드 중앙값. 같은 시드 짝 비교는 spend_compare.py가 낸다.
"""
import json
import re
import statistics as st
import sys
from collections import defaultdict
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")
PLAY = Path(__file__).resolve().parent.parent / "local" / "play"
SHOP = re.compile(r"^D(\d+)H(\d+) Shop 금(\d+) ")


def load(name):
    runs = []
    for f in PLAY.glob(f"{name}-dev-*.jsonl"):
        runs += [json.loads(l) for l in f.open(encoding="utf-8")]
    return runs


print("| 설정 | 판 | 판정 | 평균 승수(판정) | 마지막 상점 골드 중앙값 1~8일 | 3~7일 칸 만들기 구매/판 | 상점 방문/일 | 끝 골드 중앙값 |")
print("|---|---|---|---|---|---|---|---|")
for name in sys.argv[1:]:
    runs = load(name)
    dec = [r for r in runs if r["Decided"]]
    last = defaultdict(list)
    room = 0
    visits = days = 0
    for r in runs:
        lastgold = {}
        seen = set()
        for l in r["Log"]:
            m = SHOP.match(l)
            if m:
                d, h, g = map(int, m.groups())
                lastgold[d] = g
                seen.add((d, h))
                if 3 <= d <= 7 and "[칸 만들기] 만든 칸에" in l:
                    room += 1
        for d, g in lastgold.items():
            last[d].append(g)
        visits += len(seen)
        days += r["Day"]
    med = " / ".join(f"{st.median(last[d]):.0f}" if last[d] else "-" for d in range(1, 9))
    print(f"| {name} | {len(runs)} | {len(dec)} | {st.mean(r['Victories'] for r in dec):.2f} | {med} | {room / len(runs):.2f} | {visits / days:.2f} | {st.median(r['GoldEnd'] for r in runs):.0f} |")
