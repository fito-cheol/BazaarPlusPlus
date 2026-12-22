"""설정별로 평균 승수, 끝 지갑 골드 중앙값, 30골드 넘게 남긴 판, 5일차부터 상점에서 산 횟수·나간 횟수를 센다.
사용: python -I report/shop_actions.py ai-sp0 ai-v4-sp0 ..."""
import json, re, statistics as st, sys
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")
LINE = re.compile(r"^D(\d+)H\d+ (Shop|Pick) 금\d+ Lv\d+ (\w+)")
print("| 설정 | 영웅 | 판(판단 불가) | 평균 승수 | 끝 지갑 중앙값 | 30골드 넘게 남긴 판 | 5일차부터 상점 사기 | 5일차부터 상점 나가기 | 그중 「살 수 있는 것이 없음」·「칸을 만들어 사도 안 오름」 | 칸 만들기 판매 | 5일차부터 새로고침 | 새로고침 상한 도달 |")
print("|---|---|---|---|---|---|---|---|---|---|---|---|")
for name in sys.argv[1:]:
    runs = [json.loads(l) for l in open(Path("local/play") / f"{name}-dev-1-100.jsonl", encoding="utf-8")]
    for hero in sorted({r["Hero"] for r in runs}):
        rs = [r for r in runs if r["Hero"] == hero]
        buy = exit_ = full = room = rr = cap = 0
        for r in rs:
            for l in r["Log"]:
                m = LINE.match(l)
                if not m or int(m.group(1)) < 5:
                    continue
                if m.group(2) == "Shop" and m.group(3) == "Buy":
                    buy += 1
                if m.group(2) == "Shop" and m.group(3) == "Exit":
                    exit_ += 1
                    full += ("살 수 있는 것이 없음" in l or "칸을 만들어 사도" in l)
                if m.group(2) == "Shop" and m.group(3) == "Reroll":
                    rr += 1
                cap += "새로고침 상한 도달" in l
                if "[칸 만들기]" in l and " Sell " in l:
                    room += 1
        und = sum(1 for r in rs if not r.get("Decided", True))
        print(f"| {name} | {hero} | {len(rs)}({und}) | {st.mean(r['Victories'] for r in rs):.2f} | {st.median(r['GoldEnd'] for r in rs):.1f} | {sum(r['GoldEnd'] > 30 for r in rs)} | {buy} | {exit_} | {full} | {room} | {rr} | {cap} |")
