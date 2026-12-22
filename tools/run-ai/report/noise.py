"""잡음 확인(RUNAI_NOISE=1로 돌린 판): 고른 행동마다 처음 잰 이득과 다른 시드 묶음으로 다시 잰 이득을 모아 평균을 비교한다.
판단 불가 판은 이유를 「막힌 효과」와 「변신 조합 갈림」으로 나눠 센다.
사용: python -I report/noise.py ai-v5-g3 ai-pyg-v5-g3 ..."""
import json, re, statistics as st, sys
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")
NOISE = re.compile(r"⟨잡음 처음 ([+-][\d.]+) 다시 ([+-][\d.]+)⟩")
print("| 설정 | 행동 | 수 | 처음 잰 이득 평균 | 다시 잰 이득 평균 | 다시 잰 이득이 0 이하 |")
print("|---|---|---|---|---|---|")
und = {}
for name in sys.argv[1:]:
    runs = [json.loads(l) for l in open(Path("local/play") / f"{name}-dev-1-100.jsonl", encoding="utf-8")]
    pairs = {}
    for r in runs:
        for l in r["Log"]:
            m = NOISE.search(l)
            if m:
                kind = "칸 만들기" if "[칸 만들기]" in l else ("보상" if " Pick " in l else "구매")
                pairs.setdefault(kind, []).append((float(m.group(1)), float(m.group(2))))
    for kind, p in sorted(pairs.items()):
        print(f"| {name} | {kind} | {len(p)} | {st.mean(a for a, _ in p):+.4f} | {st.mean(b for _, b in p):+.4f} | {sum(b <= 0 for _, b in p)} |")
    bad = [r["Undecided"] or "?" for r in runs if not r["Decided"]]
    tier = sum("변신 카드에" in b and "등급 없음" in b for b in bad)
    split = sum("승패가 갈림" in b for b in bad)
    single = sum(any("등급 가정 하나" in l for l in r["Log"]) for r in runs)
    und[name] = (len(runs), split, tier, len(bad) - split - tier, single)
print()
print("| 설정 | 판 | 판단 불가: 변신 조합 갈림 | 막힌 효과: 변신 카드에 그 등급 없음 | 막힌 효과: 그 밖 | 판정했지만 변신 등급 가정 하나로 본 전투가 있는 판 |")
print("|---|---|---|---|---|---|")
for name, (n, split, tier, blocked, single) in und.items():
    print(f"| {name} | {n} | {split} | {tier} | {blocked} | {single} |")
