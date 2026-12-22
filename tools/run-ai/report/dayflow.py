"""하루 흐름 비교: python -I report/dayflow.py <가상 결과 이름>
기록(local/decisions-rewards, 시험 갈래 3판 제외)과 가상 판(local/play/<이름>-dev-*.jsonl)의 날별 평균을 나란히 적는다.
- 수입·골드·레벨·손 칸·최대 체력: 그날 첫 화면(기록) / 「Dn 하루 시작」 줄(가상, 6b8435bc 이후 빌드). 1일은 가상 줄이 없다.
- 상점 후보 비율: 0·1·3·4시 만남 고르기(후보 2개 이상) 중 돈 내는 상점이 있던 비율.
- 상점 방문: 돈 내는 상점 화면에 들어간 수. 기록은 새로고침 비용이 있는 화면, 가상은 Shop 단계 시간.
- 무료 고르기 시간: 상점(새로고침 있는 화면)과 만남 고르기를 뺀 고르기 화면(보상·이벤트 단계·레벨업·받침대)이 있던 (날, 시) 수.
  기록은 그 밖의 모든 화면 상태, 가상은 Pick 단계. 기록의 새로고침 없는 유료 화면도 여기에 들어간다.
전투 시간은 두 쪽 모두 남아 있지 않아 미확인.
"""
import glob
import json
import os
import re
import sqlite3
import sys
from collections import defaultdict
from pathlib import Path

sys.stdout.reconfigure(encoding="utf-8")
ROOT = Path(__file__).resolve().parent.parent
TEST = {"795557ca", "8d016806", "c678065a"}
db = sqlite3.connect(f"file:{ROOT / 'local' / 'GameData.db'}?mode=ro", uri=True)
shop_ids, shop_names = set(), set()
for cid, data in db.execute("select Id, Data from cards"):
    j = json.loads(data)
    r = ((j.get("SelectionContext") or {}).get("Rules") or {})
    if j.get("Type") == "EventEncounter" and isinstance(r.get("RerollRules"), dict) and not r.get("SelectionIsFree"):
        shop_ids.add(cid.lower())
        shop_names.add(j.get("InternalName"))

DAYS = range(1, 11)
rec = defaultdict(lambda: defaultdict(list))  # 항목 -> 날 -> 값들
sim = defaultdict(lambda: defaultdict(list))

for f in glob.glob(str(ROOT / "local" / "decisions-rewards" / "*.jsonl")):
    if os.path.basename(f)[:8] in TEST:
        continue
    first = {}
    choices, shops, free = set(), set(), set()
    maxday = 0
    for line in open(f, encoding="utf-8"):
        b = json.loads(line)["before"]
        if not isinstance(b, dict):
            continue
        d, h = b["day"], b["hour"]
        maxday = max(maxday, d)
        if d not in first:
            first[d] = b
        sel = b.get("selection") or []
        if b.get("state") == "Choice":
            ids = [o["template"].lower() for o in sel if (o.get("type") or "").endswith("Encounter")]
            if h != 2 and len(ids) >= 2:
                choices.add((d, h, tuple(ids)))
        elif b.get("state") == "Encounter" and b.get("reroll_cost") is not None:
            shops.add((d, h, b.get("encounter")))
        elif b.get("state") not in ("Choice", None):
            free.add((d, h))
    for d, b in first.items():
        p = b["player"]
        rec["수입"][d].append(p["Income"])
        rec["골드"][d].append(p["Gold"])
        rec["레벨"][d].append(p["Level"])
        rec["손 칸"][d].append(bin(b.get("unlocked") or 0).count("1"))
        rec["최대 체력"][d].append(p["HealthMax"])
    for d in range(1, maxday + 1):
        cs = [c for c in choices if c[0] == d]
        if cs:
            rec["상점 후보 비율"][d].append(sum(any(t in shop_ids for t in c[2]) for c in cs) / len(cs))
        if d < maxday:
            rec["상점 방문"][d].append(sum(1 for s in shops if s[0] == d))
            rec["무료 고르기 시간"][d].append(sum(1 for s in free if s[0] == d))

START = re.compile(r"^D(\d+) 하루 시작: 수입 (-?\d+), 골드 (\d+), Lv(\d+), 손 칸 (\d+), 최대 체력 (\d+)")
CHOICE = re.compile(r"^D(\d+)H(\d+) Choice .*? — (?:\[상점 동점\].*? / )?앞보기 (.+)$")
STEP = re.compile(r"^D(\d+)H(\d+) (Shop|Pick) ")
for f in (ROOT / "local" / "play").glob(f"{sys.argv[1]}-dev-*.jsonl"):
    for line in f.open(encoding="utf-8"):
        r = json.loads(line)
        shops, free = set(), set()
        cs = defaultdict(list)
        for l in r["Log"]:
            if m := START.match(l):
                d = int(m[1])
                for k, v in zip(["수입", "골드", "레벨", "손 칸", "최대 체력"], m.groups()[1:]):
                    sim[k][d].append(int(v))
            elif m := CHOICE.match(l):
                d, h = int(m[1]), int(m[2])
                names = [re.sub(r" (-?\d+\.\d+|판단 불가\(.*\))$", "", p.strip()) for p in re.sub(r" ⟨.*⟩$", "", m[3]).split(", ")]
                if h != 2 and len(names) >= 2:
                    cs[d].append(any(n in shop_names for n in names))
            elif m := STEP.match(l):
                (shops if m[3] == "Shop" else free).add((int(m[1]), int(m[2])))
        for d, v in cs.items():
            sim["상점 후보 비율"][d].append(sum(v) / len(v))
        for d in range(1, r["Day"]):
            sim["상점 방문"][d].append(sum(1 for s in shops if s[0] == d))
            sim["무료 고르기 시간"][d].append(sum(1 for s in free if s[0] == d))


def avg(x):
    return f"{sum(x) / len(x):.1f}" if x else "-"


print(f"기록 판: {len([f for f in glob.glob(str(ROOT / 'local' / 'decisions-rewards' / '*.jsonl')) if os.path.basename(f)[:8] not in TEST])}, 가상: {sys.argv[1]}")
print("| 항목 | " + " | ".join(f"{d}일" for d in DAYS) + " |")
print("|---|" + "---|" * len(DAYS))
for k in ["수입", "골드", "레벨", "손 칸", "최대 체력", "상점 후보 비율", "상점 방문", "무료 고르기 시간"]:
    for name, src in (("기록", rec), ("가상", sim)):
        cells = []
        for d in DAYS:
            v = src[k][d]
            cells.append(f"{avg(v)}({len(v)})" if k != "상점 후보 비율" else (f"{sum(v) / len(v):.0%}({len(v)})" if v else "-"))
        print(f"| {k} {name} | " + " | ".join(cells) + " |")
