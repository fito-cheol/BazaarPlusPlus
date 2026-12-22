"""골드 불일치(판매·구매·새로고침)의 방향과 원인 종류를 센다.

사용: python -I report/gold_gaps.py
원인은 기록에 있는 값으로만 나눈다. 기록 값끼리 맞으면 「확인」, 아니면 「미확인」.
"""
import collections
import glob
import json
import os
import sqlite3
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
LOCAL = os.path.join(ROOT, "local")
TIERS = ["Bronze", "Silver", "Gold", "Diamond", "Legendary"]
TEST = {"795557ca", "8d016806"}


def load_mode():
    db = sqlite3.connect(f"file:{os.path.join(LOCAL, 'GameData.db')}?mode=ro", uri=True)
    cols = [r[1] for r in db.execute("pragma table_info(game_modes)")]
    for row in db.execute("select * from game_modes"):
        for v in row:
            if isinstance(v, bytes):
                v = v.decode("utf-8", "replace")
            if isinstance(v, str) and "StandardPrices" in v:
                return json.loads(v)
    raise SystemExit("game_modes에 StandardPrices 없음: " + ",".join(cols))


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    sp = load_mode()["StandardPrices"]

    def std(kind, size, tier, buy):
        table = sp[("Item" if kind != "Skill" else "Skill") + ("BuyPrices" if buy else "SellPrices")]
        table = table["Medium"] if kind == "Skill" else table.get(size or "Medium", table["Medium"])
        return table.get(tier, 0)

    rows = collections.defaultdict(list)
    for path in sorted(glob.glob(os.path.join(LOCAL, "decisions", "*.jsonl"))):
        run = os.path.basename(path)[:8]
        for line in open(path, encoding="utf-8"):
            d = json.loads(line)
            b, a = d.get("before"), d.get("after")
            if not b or not a:
                continue
            g0, g1 = b["player"]["Gold"], a["player"]["Gold"]
            evs = d.get("event_details") or []
            income = sum(e.get("Amount", 0) for e in evs if e["t"] == "PlayerIncomeGained")
            day_changed = any(e["t"] == "RunDayChanged" for e in evs)
            cmd = d["command"]
            if cmd == "SellCard":
                it = next((i for i in b["items"] if i["id"] == d["args"].get("cardId")), None)
                if not it:
                    continue
                pred = std("Item", it["size"], it["tier"], False)
                actual = g1 - g0
                ev = next((e.get("SellPrice") for e in evs if e["t"] == "CardSold"), None)
                if actual == pred:
                    continue
                if ev is not None and actual == ev and it["sell"] == ev:
                    why = "카드에 기록된 판매가(SellPrice)가 표준표와 다름 — 판매가 자체는 확인, 오른 이유는 미확인"
                elif ev is not None and actual == ev:
                    why = "판매 이벤트 값과 일치, 직전 카드 판매가와 다름 — 판매 순간 값이 바뀜(미확인)"
                elif ev is not None:
                    why = "판매 이벤트 값 외 다른 골드 변화가 같은 응답에 있음(미확인)"
                else:
                    why = "판매 이벤트 없음(미확인)"
                rows["판매"].append((run, actual - pred, why))
            elif cmd == "SelectItem":
                it = next((i for i in b["selection"] if i["id"] == d["args"].get("instanceId")), None)
                free = (b.get("rules") or {}).get("free")
                if not it or free or b.get("state") != "Encounter" or it["type"] not in ("Item", "Skill"):
                    continue
                pred = std(it["type"], it["size"], it["tier"], True)
                paid = g0 - g1
                if paid == pred:
                    continue
                if paid == it["buy"]:
                    why = "상점에 붙은 값(BuyPrice)이 표준표와 다름 — 값은 확인, 다른 이유는 미확인"
                elif paid == 0:
                    why = "돈이 나가지 않음(무료 선택으로 보임, 미확인)"
                else:
                    why = "상점 값과도 다름 — 같은 응답에 다른 골드 변화(미확인)"
                # 판매 예측과 같은 부호: 실제로 쓴 돈이 예측보다 적으면 가상 판이 비싸게 받는 쪽
                rows["구매"].append((run, pred - paid, why))
            elif cmd == "ReRollSelection":
                rr = (b.get("rules") or {}).get("reroll") or {}
                start = rr.get("StartingCost")
                cost = g0 - g1
                if start is None or cost == start:
                    continue
                cur = b.get("reroll_cost")
                if cost == cur:
                    why = "현재 새로고침 값(RerollCost)이 시작 값과 다름 — 값은 확인, 오르는 규칙은 미확인"
                elif cost == 0:
                    why = "무료 새로고침(미확인)"
                else:
                    why = "현재 값과도 다름(미확인)"
                rows["새로고침"].append((run, start - cost, why))
    print("| 종류 | 불일치 | 가상 판이 실제보다 플레이어에게 유리 | 불리 | 판당 골드 차이(합, 개발용 판) | 판당 골드 차이(합, 시험용 판) |")
    print("|---|---|---|---|---|---|")
    for kind, xs in rows.items():
        dev = collections.Counter(); test = collections.Counter()
        for run, gap, _ in xs:
            (test if run in TEST else dev)[run] += gap
        fav = sum(1 for _, g, _ in xs if g < 0) if kind == "판매" else sum(1 for _, g, _ in xs if g > 0)
        unf = len(xs) - fav
        print(f"| {kind} | {len(xs)} | {fav} | {unf} | {dict(dev)} | {dict(test)} |")
    print()
    for kind, xs in rows.items():
        c = collections.Counter(w for _, _, w in xs)
        for w, n in c.most_common():
            print(f"- {kind} {n}건: {w}")
    print()
    print("부호: 판매는 실제 − 표준(양수면 실제가 더 받음), 구매는 표준 − 실제 지불, 새로고침은 시작 값 − 실제 비용.")


main()
