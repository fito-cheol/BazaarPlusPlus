"""raw/*.jsonl(게임 DLL로 푼 메시지)에서 결정 기록을 복원한다.

결정 하나 = 명령 하나. 명령 직전 상태(before), 고를 수 있던 선택지(selection),
실제 명령(command), 그 명령에 응답한 마지막 메시지 뒤 상태(after)를 남긴다.
봉인 판(c678065a, 81be19e1)은 raw 단계에서 이미 빠져 있고, 여기서도 다시 거른다.

실행: python -I decode/decisions.py   (tools/run-ai 에서)
"""
import json
import glob
import os
import sys

SEALED = {"c678065a", "81be19e1"}
HERE = os.path.dirname(os.path.abspath(__file__))
LOCAL = os.path.join(HERE, "..", "local")
PLAYER_KEYS = ["Gold", "Income", "Experience", "Level", "Prestige", "Health", "HealthMax"]


SIZE = {"Small": 1, "Medium": 2, "Large": 3}


def short(t):
    return (t or "?").split(",")[0].split(".")[-1]


class State:
    def __init__(self):
        self.day = None
        self.hour = None
        self.victories = 0
        self.defeats = 0
        self.player = {}
        self.cards = {}
        self.current = {}
        self.unlocked = None

    def apply_sync(self, data):
        run = data.get("Run") or {}
        self.day, self.hour = run.get("Day"), run.get("Hour")
        self.victories, self.defeats = run.get("Victories", 0), run.get("Defeats", 0)
        p = data.get("Player") or {}
        self.player = dict(p.get("Attributes") or {})
        self.unlocked = p.get("UnlockedSlots")
        self.current = data.get("CurrentState") or {}
        cards = data.get("Cards") or []
        if cards:
            # 동기화는 전체 상태다. 목록에 없는 카드는 떠난 카드라 지운다.
            keep = {c.get("InstanceId") for c in cards}
            self.cards = {k: v for k, v in self.cards.items() if k in keep}
        for c in cards:
            iid = c.get("InstanceId")
            if iid:
                self.cards[iid] = {"template": c.get("TemplateId"), "type": c.get("Type")}
                self.merge_card(iid, c)

    def merge_card(self, iid, c):
        card = self.cards.setdefault(iid, {"template": None, "type": None})
        for k in ("Tier", "Size", "Tags", "HiddenTags", "Heroes", "State", "Enchantment"):
            if k in c:
                card[k.lower()] = c[k]
        if "TemplateId" in c and c["TemplateId"]:
            card["template"] = c["TemplateId"]
        if c.get("Placement"):
            # 빈 Placement는 "바뀌지 않음"이다(null 필드는 직렬화에서 빠진다).
            card["placement"] = (card.get("placement") or {}) | c["Placement"]
        attrs = card.setdefault("attrs", {})
        for k, v in (c.get("Attributes") or {}).items():
            if isinstance(v, dict):
                if v.get("DeltaType") == "Delete":
                    attrs.pop(k, None)
                else:
                    attrs[k] = v.get("Value")
            else:
                attrs[k] = v

    def apply_sim(self, data):
        events = data.get("Events") or []
        for e in events:
            t = short(e.get("$type"))
            if t in ("GameSimEventCardDealt", "GameSimEventCardSpawned"):
                card = self.cards.setdefault(e["InstanceId"], {})
                card["template"] = e.get("TemplateId")
                card["type"] = e.get("Type")
                card.pop("disposed", None)
            elif t == "GameSimEventCardTransformed":
                for tc in e.get("TransformedCards") or []:
                    card = self.cards.setdefault(tc.get("InstanceId"), {})
                    card["template"] = tc.get("TemplateId")
                    card["type"] = tc.get("Type")
        for iid, c in (data.get("Cards") or {}).items():
            self.merge_card(iid, c)
        placed = []
        for e in events:
            t = short(e.get("$type"))
            if t in ("GameSimEventCardMoved", "GameSimEventCardPurchased", "GameSimEventCardSpawned"):
                placed.append(e.get("InstanceId"))
            if t == "GameSimEventCardMoved" and e.get("InstanceId") in self.cards:
                self.cards[e["InstanceId"]]["placement"] = {
                    "Owner": e.get("Owner"), "Section": e.get("ToInventory"), "Socket": e.get("ToSocket")}
            elif t == "GameSimEventCardPurchased" and e.get("InstanceId") in self.cards:
                self.cards[e["InstanceId"]]["placement"] = {
                    "Owner": e.get("CombatantId"), "Section": e.get("Section"), "Socket": e.get("LeftSocketId")}
            elif t == "GameSimEventCardSpawned" and e.get("InstanceId") in self.cards and e.get("Section"):
                self.cards[e["InstanceId"]]["placement"] = {
                    "Owner": e.get("CombatantId"), "Section": e.get("Section"), "Socket": e.get("Socket")}
        for e in events:
            if short(e.get("$type")) == "GameSimEventCardDisposed":
                if e["InstanceId"] in self.cards:
                    self.cards[e["InstanceId"]]["disposed"] = e.get("Reason")
        self.push_aside(placed)
        run = data.get("Run") or {}
        if run:
            self.day = run.get("Day", self.day)
            self.hour = run.get("Hour", self.hour)
            self.victories = run.get("Victories", self.victories)
            self.defeats = run.get("Defeats", self.defeats)
        for k, v in ((data.get("Player") or {}).get("Attributes") or {}).items():
            self.player[k] = v
        if data.get("CurrentState") is not None:
            self.current = data["CurrentState"]

    @staticmethod
    def span(c):
        pl = c.get("placement") or {}
        sock = pl.get("Socket")
        if not sock or not str(sock).startswith("Socket_"):
            return set()
        start = int(str(sock)[len("Socket_"):])
        return set(range(start, start + SIZE.get(c.get("size"), 1)))

    def push_aside(self, placed):
        """새로 놓인 카드와 칸이 겹치는 기존 아이템은 게임이 다른 칸으로 밀어낸 것이다.
        메시지(BoardOverridden)에 새 위치가 없어 칸을 「모름」(None)으로 둔다. 다음 이동·동기화가 채운다."""
        for iid in placed:
            c = self.cards.get(iid)
            if not c or c.get("disposed") or c.get("type") != "Item":
                continue
            pl = c.get("placement") or {}
            mine = self.span(c)
            for oid, o in self.cards.items():
                op = o.get("placement") or {}
                if oid == iid or o.get("disposed") or o.get("type") != "Item":
                    continue
                if op.get("Owner") == pl.get("Owner") and op.get("Section") == pl.get("Section") and mine & self.span(o):
                    o["placement"] = op | {"Socket": None}
                    o["pushed"] = o.get("pushed", 0) + 1

    def card_view(self, iid):
        c = self.cards.get(iid) or {}
        a = c.get("attrs") or {}
        pl = c.get("placement") or {}
        return {
            "id": iid,
            "template": c.get("template"),
            "type": c.get("type"),
            "tier": c.get("tier"),
            "size": c.get("size"),
            "enchant": c.get("enchantment"),
            "buy": a.get("BuyPrice"),
            "sell": a.get("SellPrice"),
            "section": pl.get("Section"),
            "socket": pl.get("Socket"),
            "owner": pl.get("Owner"),
        }

    def snapshot(self):
        cur = self.current or {}
        rules = cur.get("SelectionContextRules") or {}
        owned = []
        for iid, c in self.cards.items():
            pl = c.get("placement") or {}
            if c.get("disposed") or pl.get("Owner") != "Player":
                continue
            if pl.get("Section") in ("Hand", "Stash") or c.get("type") == "Skill":
                owned.append(self.card_view(iid))
        skills = [v for v in owned if v["type"] == "Skill"]
        # 칸 효과(SocketEffect)는 칸에 붙는 표시라 아이템과 칸을 나눠 쓴다. 아이템 목록에서 뺀다.
        effects = [v for v in owned if v["type"] == "SocketEffect"]
        items = [v for v in owned if v["type"] not in ("Skill", "SocketEffect")]
        return {
            "day": self.day,
            "hour": self.hour,
            "victories": self.victories,
            "defeats": self.defeats,
            "player": {k: self.player.get(k) for k in PLAYER_KEYS},
            "unlocked": self.unlocked,
            "state": cur.get("StateName"),
            "encounter": cur.get("CurrentEncounterId"),
            "reroll_cost": cur.get("RerollCost"),
            "rerolls_remaining": cur.get("RerollsRemaining"),
            "rules": {
                "multiple": rules.get("CanSelectMultiple"),
                "free": rules.get("SelectionIsFree"),
                "exit": rules.get("CanExit"),
                "reroll": rules.get("RerollRules"),
                "autosell": rules.get("WillAutoSellOnExit"),
            },
            "selection": [self.card_view(i) for i in (cur.get("SelectionSet") or [])],
            "items": sorted(items, key=lambda v: (v["section"] or "", v["socket"] or "")),
            "skills": skills,
            "effects": effects,
        }


def run_file(path):
    run = os.path.basename(path)[:8]
    if run in SEALED:
        return []
    state = State()
    decisions = []
    pending = None
    for line in open(path, encoding="utf8"):
        x = json.loads(line)
        if "command" in x:
            if pending is not None:
                decisions.append(pending)
            pending = {
                "run": run,
                "seq": x["seq"],
                "command": x["command"].replace("Send", ""),
                "args": x.get("command_args") or {},
                "before": state.snapshot() if state.day is not None else None,
                "responses": 0,
                "events": [],
            }
            continue
        t = x.get("type")
        data = (x.get("data") or {}).get("Data") if t == "NetMessageGameSim" else (x.get("data") or {}).get("Data")
        if t == "NetMessageGameStateSync":
            state.apply_sync(data or {})
        elif t == "NetMessageGameSim":
            state.apply_sim(data or {})
            if pending is not None and x.get("responds_to_seq") == pending["seq"]:
                pending["events"] += [short(e.get("$type"))[len("GameSimEvent"):] for e in (data or {}).get("Events") or []]
                pending["event_details"] = pending.get("event_details", []) + [
                    {k: v for k, v in e.items() if k != "$type"} | {"t": short(e.get("$type"))[len("GameSimEvent"):]}
                    for e in (data or {}).get("Events") or []
                    if short(e.get("$type")) in (
                        "GameSimEventPlayerExperienceGained", "GameSimEventPlayerIncomeGained",
                        "GameSimEventPlayerPrestigeChanged", "GameSimEventCardPurchased", "GameSimEventCardSold",
                        "GameSimEventCardFused", "GameSimEventCardUpgraded", "GameSimEventRunDayChanged",
                        "GameSimEventRunHourChanged", "GameSimEventSocketsUnlocked", "GameSimEventStateTransitioned",
                        "GameSimEventCardEnchanted")
                ]
        if pending is not None and x.get("responds_to_seq") == pending["seq"]:
            pending["responses"] += 1
            pending["after"] = state.snapshot()
    if pending is not None:
        decisions.append(pending)
    return decisions


def main():
    out = os.path.join(LOCAL, "decisions")
    os.makedirs(out, exist_ok=True)
    total = 0
    for path in sorted(glob.glob(os.path.join(LOCAL, "raw", "*.jsonl"))):
        ds = run_file(path)
        total += len(ds)
        with open(os.path.join(out, os.path.basename(path)), "w", encoding="utf8") as f:
            for d in ds:
                f.write(json.dumps(d, ensure_ascii=False) + "\n")
    print(f"결정 {total}건")


if __name__ == "__main__":
    sys.exit(main())
