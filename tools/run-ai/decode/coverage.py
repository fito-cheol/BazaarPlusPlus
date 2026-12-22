"""결정 기록이 얼마나 복원됐는지 항목별 비율을 낸다(1단계 보고용)."""
import collections
import glob
import json
import os

HERE = os.path.dirname(os.path.abspath(__file__))


def main():
    st = collections.defaultdict(collections.Counter)
    for f in sorted(glob.glob(os.path.join(HERE, "..", "local", "decisions", "*.jsonl"))):
        for line in open(f, encoding="utf8"):
            d = json.loads(line)
            c = d["command"]
            s = st[c]
            s["n"] += 1
            b = d["before"]
            if b is None:
                s["no_before"] += 1
                continue
            s["before"] += 1
            s["after"] += d.get("after") is not None
            a = d["args"]
            if c in ("SelectItem", "SelectSkill", "SelectEncounter"):
                iid = a.get("instanceId") or a.get("id")
                hit = [x for x in b["selection"] if x["id"] == iid]
                s["target"] += bool(hit)
                s["template"] += bool(hit and hit[0]["template"])
            elif c in ("MoveItem", "SellCard"):
                iid = a.get("instanceId") or a.get("cardId")
                hit = [x for x in b["items"] + b["skills"] if x["id"] == iid]
                s["target"] += bool(hit)
                s["template"] += bool(hit and hit[0]["template"])
            s["gold"] += b["player"]["Gold"] is not None
    print("| 명령 | 건수 | 직전 상태 | 응답 뒤 상태 | 대상 카드 찾음 | 카드 종류 앎 | 골드 앎 |")
    print("|---|---|---|---|---|---|---|")
    tot = collections.Counter()
    for c, s in sorted(st.items(), key=lambda kv: -kv[1]["n"]):
        tgt = f"{s['target']}/{s['before']}" if c in ("SelectItem", "SelectSkill", "SelectEncounter", "MoveItem", "SellCard") else "-"
        tpl = f"{s['template']}/{s['before']}" if tgt != "-" else "-"
        print(f"| {c} | {s['n']} | {s['before']} | {s['after']} | {tgt} | {tpl} | {s['gold']} |")
        tot.update(s)
    print(f"| 합계 | {tot['n']} | {tot['before']} | {tot['after']} | | | {tot['gold']} |")


if __name__ == "__main__":
    main()
