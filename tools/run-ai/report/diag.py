"""왜 안 사는지 진단(RUNAI_DIAG=1 기록). 사용법: python -I report/diag.py <local/diag 파일...>
3~7일차·골드 20 이상으로 나간 상점마다 카드별 값을 읽어, 상점을 원인 하나로 나누고(위 원인부터 먼저 맞춤) 카드 단위 숫자를 낸다.
기준: 판 가치가 0.0005보다 오르면 「오름」(AI가 사는 기준과 같음).
"""
import json
import sys
from collections import Counter

sys.stdout.reconfigure(encoding="utf-8")
UP = 0.0005
recs = [json.loads(l) for f in sys.argv[1:] for l in open(f, encoding="utf-8")]
recs = [r for r in recs if "error" not in r]
print(f"상점 {len(recs)}곳 (오류 기록은 뺌)")
cause = Counter()
cards = Counter()
for r in recs:
    offs = [o for o in r["offers"] if o["kind"] == "Item" or o["legal"]]
    legal = [o for o in offs if o["legal"]]
    hand = [o for o in legal if o["landed"] in ("Hand", "합치기")]
    for o in offs:
        cards["카드"] += 1
        if not o["afford"]:
            cards["돈 부족"] += 1
        elif not o["legal"]:
            cards["칸 막힘(손·보관함 모두 없음, 합치기 아님)"] += 1
        else:
            cards["살 수 있음"] += 1
            cards[f"산다면 놓일 곳: {o['landed']}"] += 1
            if o["fuse"]:
                cards["합치기 가능"] += 1
            g, w, n = o["gain"], o["gainWide"], o["near"]
            if g is not None and g <= UP:
                cards["살 수 있으나 판 가치 안 오름"] += 1
                if n and n["margin"] > 0.02:
                    cards["  그중 체력 차이는 0.02 넘게 나아짐"] += 1
                if n and n["win"] > 0:
                    cards["  그중 승 비율은 오름"] += 1
                if w is not None and w > UP:
                    cards["  그중 상대 12명·시드 4개로 재면 오름"] += 1
    wide_up = any(o["gainWide"] is not None and o["gainWide"] > UP for o in legal)
    margin_up = any(o["near"] and o["near"]["margin"] > 0.02 for o in legal)
    pair_up = r["bestPair"] is not None and r["bestPair"] > UP
    room_up = r["room"] is not None and r["room"]["gain"] > UP
    if not legal:
        c = "1 살 수 있는 카드가 없음(돈 또는 칸)"
    elif not hand:
        c = "2 살 수 있는 카드가 모두 보관함으로만 감(전투에 안 들어감)"
    elif r["baseNear"]["Win"] == 0 and margin_up and not wide_up:
        c = "3 지금 보드가 앞보기 상대를 하나도 못 이김: 체력 차이는 나아지나 점수(버틴 시간×0.3)는 거의 안 오름"
    elif wide_up:
        c = "4 상대 4명·시드 2개의 흔들림: 넓혀 재면 오르는 카드가 있음"
    elif pair_up:
        c = "5 한 장으론 안 오르고 두 장이면 오름"
    elif room_up:
        c = "6 팔고 사면 오름(그런데 안 함)"
    else:
        c = "7 어느 쪽으로 재도 나아지지 않음"
    cause[c] += 1
print("\n| 원인(상점 단위, 위부터 먼저 맞춤) | 상점 | 비율 |\n|---|---|---|")
for c, n in sorted(cause.items()):
    print(f"| {c} | {n} | {n / len(recs):.0%} |")
print("\n| 카드 단위 | 수 |\n|---|---|")
for k, n in cards.items():
    print(f"| {k} | {n} |")
wins = [r["baseNear"]["Win"] for r in recs]
print(f"\n지금 보드의 앞보기 승 비율: 0인 상점 {sum(w == 0 for w in wins)}/{len(recs)}, 중앙값 {sorted(wins)[len(wins) // 2]:.2f}")
print(f"넓힌 상대(12명×4) 승 비율: 0인 상점 {sum(r['baseWideM']['Win'] == 0 for r in recs)}/{len(recs)}")
print(f"두 장이면 오르는 상점: {sum(r['bestPair'] is not None and r['bestPair'] > UP for r in recs)}/{len(recs)}")
