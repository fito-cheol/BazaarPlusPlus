"""만남 고르기 진단(끝난 로그만): python -I report/encounters.py <결과 이름> 
상점 = EventEncounter 중 SelectionContext.Rules에 RerollRules가 있고 SelectionIsFree가 아닌 것(카드 자료 기준).
AI 로그 줄 「DxHy Choice 금G LvL Encounter 고른 것 — 앞보기 A 0.323, B 판단 불가(...), C 0.326」을 읽는다.
사용자 기록(local/decisions-rewards, 시험 갈래 3판 제외)에서는 만남 후보에 상점이 나온 비율만 센다.
"""
import glob
import json
import os
import re
import sqlite3
import statistics as st
import sys
from collections import Counter
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")
ROOT = Path(__file__).resolve().parent.parent
TEST = {"795557ca", "8d016806", "c678065a"}
db = sqlite3.connect(f"file:{ROOT / 'local' / 'GameData.db'}?mode=ro", uri=True)
shop_ids, title_shop = set(), {}
for cid, data in db.execute("select Id, Data from cards"):
    j = json.loads(data)
    if j.get("Type") != "EventEncounter":
        continue
    rules = ((j.get("SelectionContext") or {}).get("Rules") or {})
    is_shop = isinstance(rules.get("RerollRules"), dict) and not rules.get("SelectionIsFree")
    # AI 로그는 InternalName을 적는다(화면 이름 Title과 다른 상점이 98개 중 51개, 예: Karnok (Hero Merchant)).
    title = j.get("InternalName")
    if is_shop:
        shop_ids.add(cid.lower())
    if title:
        title_shop[title] = title_shop.get(title, is_shop) if title_shop.get(title, is_shop) == is_shop else None

CHOICE = re.compile(r"^D(\d+)H(\d+) Choice 금(\d+) Lv\d+ Encounter (.+?) — (?:\[상점 동점\].*? / )?앞보기 (.+)$")
CAND = re.compile(r"(.+?) (-?\d+\.\d+|판단 불가\(.*?\))$")
runs = [json.loads(l) for f in (ROOT / "local" / "play").glob(f"{sys.argv[1]}-dev-*.jsonl") for l in f.open(encoding="utf-8")]
gaps, with_shop, n_choice, picked_shop = [], 0, 0, 0
skip = Counter()
ambiguous = 0
for r in runs:
    for line in r["Log"]:
        m = CHOICE.match(line)
        if not m:
            continue
        day, hour, gold, chosen, rest = int(m[1]), int(m[2]), int(m[3]), m[4], re.sub(r" ⟨.*⟩$", "", m[5])
        cands = []
        for part in rest.split(", "):
            c = CAND.match(part.strip())
            if c:
                cands.append((c[1], None if c[2].startswith("판단") else float(c[2])))
        if len(cands) < 2:
            continue
        n_choice += 1
        flags = [title_shop.get(name) for name, _ in cands]
        if any(f is None and name in title_shop for (name, _), f in zip(cands, flags)):
            ambiguous += 1
        if not any(flags):
            continue
        with_shop += 1
        scored = sorted((v for _, v in cands if v is not None), reverse=True)
        if len(scored) >= 2:
            gaps.append(scored[0] - scored[1])
        if title_shop.get(chosen):
            picked_shop += 1
        else:
            band = "0~9" if gold < 10 else "10~19" if gold < 20 else "20 이상"
            skip[band] += 1
print(f"만남 고르기(후보 2개 이상) {n_choice}번, 상점 후보가 있던 것 {with_shop}번({with_shop / n_choice:.0%}), 그중 상점을 고름 {picked_shop}번")
print(f"상점 후보가 있었는데 안 고름(고를 때 골드): {dict(skip)}")
if gaps:
    q = sorted(gaps)
    print(f"1등−2등 점수 차이(상점 후보 있던 고르기 {len(q)}번): 중앙값 {st.median(q):.4f}, 0.001 미만 {sum(g < 0.001 for g in q) / len(q):.0%}, "
          f"0.005 미만 {sum(g < 0.005 for g in q) / len(q):.0%}, 0.01 미만 {sum(g < 0.01 for g in q) / len(q):.0%}, 0.03 미만 {sum(g < 0.03 for g in q) / len(q):.0%}")
print(f"이름으로 상점 여부가 갈리는 후보가 있던 고르기: {ambiguous}번(이름이 같은 만남이 상점/아님 둘 다 있음)")

# 사용자 기록: 만남 후보에 상점이 나온 비율
tot = sh = 0
for f in glob.glob(str(ROOT / "local" / "decisions-rewards" / "*.jsonl")):
    if os.path.basename(f)[:8] in TEST:
        continue
    seen = set()
    for l in open(f, encoding="utf-8"):
        b = json.loads(l)["before"]
        if not isinstance(b, dict) or b.get("state") != "Choice" or not b.get("selection"):
            continue
        sel = [o for o in b["selection"] if o.get("type") == "EventEncounter" or o.get("type", "").endswith("Encounter")]
        key = (b["day"], b["hour"], tuple(o["template"] for o in sel))
        if len(sel) < 2 or key in seen:
            continue
        seen.add(key)
        tot += 1
        sh += any(o["template"].lower() in shop_ids for o in sel)
print(f"사용자 기록 만남 고르기(후보 2개 이상) {tot}번, 상점 후보가 있던 것 {sh}번({sh / max(tot, 1):.0%})")
