"""raw/*.jsonl(게임 DLL로 푼 메시지)에서 결정 기록을 복원한다.

결정 하나 = 명령 하나. 명령 직전 상태(before), 고를 수 있던 선택지(selection),
실제 명령(command), 그 명령에 응답한 마지막 메시지 뒤 상태(after)를 남긴다.
봉인 판(c678065a, 81be19e1)은 raw 단계에서 이미 빠져 있고, 여기서도 다시 거른다.

실행: python -I decode/decisions.py   (tools/run-ai 에서)
      python -I decode/decisions.py --rewards   (몬스터 전투 보상을 넣은 기록을 local/decisions-rewards에)
"""
import json
import glob
import os
import sqlite3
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
            # 이벤트에 없는 칸(null)은 「바뀌지 않음」이다. 카드 목록(Cards)이 이미 채운 값을 덮지 않는다.
            # 고친 것(2026-12-23): 스킬을 살 때 CardPurchased에는 CombatantId가 없어, Cards의 Owner: Player를 None으로 덮어 스킬이 상태에서 빠졌다.
            if t == "GameSimEventCardMoved" and e.get("InstanceId") in self.cards:
                self.place(e["InstanceId"], e.get("Owner"), e.get("ToInventory"), e.get("ToSocket"))
            elif t == "GameSimEventCardPurchased" and e.get("InstanceId") in self.cards:
                self.place(e["InstanceId"], e.get("CombatantId"), e.get("Section"), e.get("LeftSocketId"))
            elif t == "GameSimEventCardSpawned" and e.get("InstanceId") in self.cards and e.get("Section"):
                self.place(e["InstanceId"], e.get("CombatantId"), e.get("Section"), e.get("Socket"))
            elif t == "GameSimEventPlayerSkillEquipped" and e.get("InstanceId") in self.cards:
                self.place(e["InstanceId"], e.get("Owner") or "Player", None, None)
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

    def place(self, iid, owner, section, socket):
        pl = dict(self.cards[iid].get("placement") or {})
        for k, v in (("Owner", owner), ("Section", section), ("Socket", socket)):
            if v is not None:
                pl[k] = v
        self.cards[iid]["placement"] = pl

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
            # 상태 대조용(2026-12-23): 카드 능력치 전체와 태그. 판매가·구매가도 attrs 안에 함께 있다.
            "attrs": dict(sorted(a.items())),
            "tags": c.get("tags"),
            "hidden_tags": c.get("hiddentags"),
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


def combat_rewards():
    """몬스터 만남 카드(TCardEncounterCombat) → (RewardCombatGold, RewardCombatXp). GameData.db는 읽기 전용으로 연다."""
    db = sqlite3.connect("file:" + os.path.join(LOCAL, "GameData.db").replace("\\", "/") + "?mode=ro", uri=True)
    out = {}
    for cid, body in db.execute("select * from cards"):
        j = json.loads(body)
        if j.get("$type") == "TCardEncounterCombat":
            out[cid] = (j.get("RewardCombatGold") or 0, j.get("RewardCombatXp") or 0)
    return out


REWARDS = None


def run_file(path, fix_rewards=False):
    """fix_rewards: 몬스터 전투 보상을 전투가 끝난 메시지에 넣는다.
    근거: 전투 뒤 메시지에 Gold·Experience가 없고, 다음 골드 변화에 보상이 한꺼번에 붙어 나온다
    (관리 세션 집계: 몬스터 전투 뒤 첫 골드 변화 41번 중 35번의 차이가 RewardCombatGold와 같음).
    서버 메시지에 값이 있으면 그 값을 쓰고, 없을 때만 이긴 전투(전투 뒤 상태가 Loot)에 보상을 더한다. 진 전투에는 더하지 않는다.
    더한 값은 결정의 combat_reward에 「추정」으로 남긴다."""
    global REWARDS
    run = os.path.basename(path)[:8]
    if run in SEALED:
        return []
    if fix_rewards and REWARDS is None:
        REWARDS = combat_rewards()
    state = State()
    decisions = []
    pending = None
    fight = None  # 고른 몬스터 만남의 (gold, xp, 이름 대신 카드 id)
    for line in open(path, encoding="utf8"):
        x = json.loads(line)
        if "command" in x:
            if pending is not None:
                decisions.append(pending)
            if fix_rewards and x["command"] == "SendSelectEncounter":
                pick = next((v for v in (state.snapshot().get("selection") or []) if v["id"] == (x.get("command_args") or {}).get("id")), None)
                fight = (REWARDS.get(pick["template"]), pick["template"]) if pick and pick["template"] in REWARDS else None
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
            was_combat = (state.current or {}).get("StateName") == "Combat"
            state.apply_sim(data or {})
            now = (state.current or {}).get("StateName")
            if fix_rewards and fight and was_combat and now != "Combat":
                attrs = ((data or {}).get("Player") or {}).get("Attributes") or {}
                (gold, xp), template = fight
                won = now == "Loot"
                added = {}
                if won and "Gold" not in attrs and gold:
                    state.player["Gold"] = (state.player.get("Gold") or 0) + gold
                    added["gold"] = gold
                if won and "Experience" not in attrs and "Level" not in attrs and xp:
                    state.player["Experience"] = (state.player.get("Experience") or 0) + xp
                    added["xp"] = xp
                if pending is not None:
                    pending["combat_reward"] = {"template": template, "won": won, "next_state": now,
                                                "server_gold": attrs.get("Gold"), "server_xp": attrs.get("Experience"),
                                                "added": added, "estimated": bool(added)}
                fight = None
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
    # --rewards: 몬스터 전투 보상을 넣은 기록을 새 폴더(decisions-rewards)에 만든다. 원래 기록(decisions)은 그대로 둔다.
    fix = "--rewards" in sys.argv
    # --out 폴더: 옛 기록을 덮지 않고 새 폴더에 쓴다(예: decisions-v2).
    out = os.path.join(LOCAL, sys.argv[sys.argv.index("--out") + 1]) if "--out" in sys.argv else os.path.join(LOCAL, "decisions-rewards" if fix else "decisions")
    if fix and os.path.exists(out) and os.listdir(out):
        print(f"{out}이 이미 있습니다. 덮어쓰지 않습니다.")
        return 3
    os.makedirs(out, exist_ok=True)
    total = 0
    for path in sorted(glob.glob(os.path.join(LOCAL, "raw", "*.jsonl"))):
        ds = run_file(path, fix_rewards=fix)
        total += len(ds)
        with open(os.path.join(out, os.path.basename(path)), "w", encoding="utf8") as f:
            for d in ds:
                f.write(json.dumps(d, ensure_ascii=False) + "\n")
    print(f"결정 {total}건")


if __name__ == "__main__":
    sys.exit(main())
