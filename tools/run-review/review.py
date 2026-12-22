"""판이 끝난 뒤 상점 추천과 실제 행동을 잇는 복기 도구.

python -I tools/run-review/review.py <AdviceLog 폴더 또는 .jsonl> <bazaarplusplus.db> <GameData.db> [--run <run_id 앞부분>] [--out <파일.md>]

- 두 DB와 AdviceLog는 읽기만 합니다. DB는 mode=ro로 열어 게임이 켜져 있어도 잠그지 않습니다.
- 추천이 옳았는지는 판정하지 않습니다. 추천과 행동을 나란히 놓고, 물어볼 곳을 고릅니다.
- 행동을 이을 수 없으면 「판단 불가」로 적습니다(짐작하지 않음).
"""

from __future__ import annotations

import argparse
import json
import sqlite3
import statistics
import sys
from collections import Counter
from datetime import datetime
from pathlib import Path

KIND_KO = {
    "Buy": "사기",
    "EconomyBuy": "경제 카드 사기",
    "SaveGold": "돈 모으기",
    "Merge": "같은 카드 합치기",
    "MergeShortGold": "합치기, 골드 부족",
    "ShortGold": "맞는 카드, 골드 부족",
    "NoRoom": "맞는 카드, 칸 부족",
    "Weak": "판단 불가(기준 미달)",
    "HeroFavored": "판단 불가(영웅 전체 인기 카드)",
    "NoMatch": "판단 불가(맞는 카드 없음)",
    "NotSimilar": "판단 불가(비슷한 빌드 없음)",
    "FewCards": "판단 불가(카드 부족)",
    "Unknown": "판단 불가(읽기 실패)",
}
CANNOT_JUDGE = {"Weak", "HeroFavored", "NoMatch", "NotSimilar", "FewCards", "Unknown"}
FITTING = {"Buy", "ShortGold", "NoRoom", "Merge", "MergeShortGold"}


def ro(path: str) -> sqlite3.Connection:
    uri = "file:" + Path(path).resolve().as_posix() + "?mode=ro"
    return sqlite3.connect(uri, uri=True)


def card_names(game_db: str) -> dict[str, str]:
    names = {}
    with ro(game_db) as c:
        for cid, data in c.execute("SELECT Id, Data FROM cards"):
            try:
                j = json.loads(data if isinstance(data, str) else data.decode("utf-8"))
            except (ValueError, UnicodeDecodeError):
                continue
            title = ((j.get("Localization") or {}).get("Title") or {}).get("Text")
            names[str(cid).lower()] = title or j.get("InternalName") or str(cid)
    return names


def ts_ms(text: str) -> int:
    return int(datetime.fromisoformat(text.replace("Z", "+00:00")).timestamp() * 1000)


def load_advice(source: Path, run: str | None) -> tuple[str, list[dict]]:
    files = [source] if source.is_file() else sorted(source.glob("*.jsonl"), key=lambda p: p.stat().st_mtime)
    if run:
        files = [f for f in files if f.stem.startswith(run)]
    if not files:
        sys.exit(f"AdviceLog 파일 없음: {source} (run={run})")
    f = files[-1]
    lines = [json.loads(l) for l in f.read_text(encoding="utf-8").splitlines() if l.strip()]
    lines.sort(key=lambda x: x["t"])
    return f.stem, lines


def load_run(db: str, run_prefix: str):
    with ro(db) as c:
        row = c.execute("SELECT run_id FROM runs WHERE run_id LIKE ? ORDER BY started_at_ms DESC", (run_prefix + "%",)).fetchone()
        if row is None:
            return None, [], set()
        run_id = row[0]
        commands = []
        for seq, payload in c.execute("SELECT seq, payload_json FROM run_events WHERE run_id=? AND kind='stream_command' ORDER BY seq", (run_id,)):
            p = json.loads(payload)
            commands.append({"seq": seq, "t": ts_ms(p["ts"]), "command": p.get("command", "").removeprefix("Send"), "args": p.get("command_args") or {}})
        commands.sort(key=lambda x: (x["t"], x["seq"]))
        board: set[str] = set()
        last = c.execute(
            "SELECT s.player_hand_json FROM battle_snapshots s JOIN battles b USING(battle_id) WHERE b.run_id=? ORDER BY b.recorded_at_ms DESC LIMIT 1",
            (run_id,),
        ).fetchone()
        if last:
            for item in json.loads(last[0]).get("items", []):
                if item.get("section") == "Hand":
                    board.add(str(item.get("template_id", "")).lower())
        return run_id, commands, board


def action_after(line: dict, next_t: int | None, commands: list[dict]) -> tuple[str, str | None]:
    """The first shop decision after this advice line and before the next one."""
    shop = {s.get("instance"): s.get("template") for s in line.get("shop", []) if s.get("instance")}
    for cmd in commands:
        if cmd["t"] <= line["t"]:
            continue
        if next_t is not None and cmd["t"] >= next_t:
            break
        name = cmd["command"]
        if name == "SelectItem":
            inst = cmd["args"].get("instanceId")
            if inst in shop:
                return "산 카드", shop[inst]
            return "판단 불가(상점에 없던 카드 선택)", None
        if name == "ReRollSelection":
            return "새로고침", None
        if name in ("ExitCurrentState", "SelectEncounter"):
            return "안 삼(떠남)", None
        # 팔기·옮기기·스킬은 상점 결정이 아니므로 다음 명령을 봅니다.
    return "판단 불가(다음 추천 전 행동 없음)", None


SHOP_COMMANDS = {"SelectItem", "ReRollSelection", "ExitCurrentState", "SelectEncounter"}


def merge_repeats(lines: list[dict], commands: list[dict]) -> tuple[list[dict], int, int]:
    """The game writes a shop again when its next-shop result arrives (a new key, same shop).
    Consecutive lines with no shop command between them become the last one. Lines of kind
    "none" are counted apart and left out."""
    none = sum(1 for l in lines if l.get("kind") == "none")
    kept = [l for l in lines if l.get("kind") != "none"]
    times = sorted(c["t"] for c in commands if c["command"] in SHOP_COMMANDS)
    import bisect
    out: list[dict] = []
    merged = 0
    for line in kept:
        if out:
            prev = out[-1]
            between = bisect.bisect_right(times, prev["t"]) != bisect.bisect_left(times, line["t"])
            same_shop = {s.get("instance") for s in prev.get("shop", [])} == {s.get("instance") for s in line.get("shop", [])}
            if not between and same_shop:
                out[-1] = line
                merged += 1
                continue
        out.append(line)
    return out, merged, none


def split_drawn(lines: list[dict]) -> tuple[list[dict], list[dict]]:
    """Lines of kind "drawn" say a suggestion reached the screen; they are not suggestions."""
    return [l for l in lines if l.get("kind") != "drawn"], [l for l in lines if l.get("kind") == "drawn"]


def attach_drawn(lines: list[dict], drawn: list[dict]) -> list[dict]:
    """Marks each suggestion with "shown": 화면에 나옴 when a drawn line follows it before the next
    suggestion, 나온 기록 없음 otherwise, 기록 없음 when the log has no drawn line at all (old logs)."""
    out = []
    for i, line in enumerate(lines):
        if not drawn:
            shown = "기록 없음"
        else:
            end = lines[i + 1]["t"] if i + 1 < len(lines) else None
            hit = any(d["t"] >= line["t"] and (end is None or d["t"] < end) for d in drawn)
            shown = "화면에 나옴" if hit else "나온 기록 없음"
        out.append({**line, "shown": shown})
    return out


def bought_in_visit(line: dict, commands: list[dict]) -> list[str]:
    """Templates of this line's shop cards bought before leaving the shop (any order)."""
    shop = {s.get("instance"): s.get("template") for s in line.get("shop", []) if s.get("instance")}
    got = []
    for cmd in commands:
        if cmd["t"] <= line["t"]:
            continue
        if cmd["command"] in ("ExitCurrentState", "SelectEncounter"):
            break
        if cmd["command"] == "SelectItem" and cmd["args"].get("instanceId") in shop:
            got.append(shop[cmd["args"]["instanceId"]])
    return got


def pct(x) -> str:
    return "-" if x is None else f"{x:g}%"


def reason(line: dict, name) -> str:
    kind = line.get("kind")
    card = name(line.get("card")) if line.get("card") else None
    cp, thr, hp = line.get("card_percent"), line.get("threshold_percent"), line.get("hero_percent")
    n, k = line.get("samples"), line.get("owned_kinds")
    if kind in FITTING:
        why = f"1순위 {card}: 비슷한 10승 빌드 {n}개 중 {cp}%가 씀(기준 {pct(thr)}, 영웅 전체 {hp}%), 가진 카드 {k}종"
        if kind == "ShortGold":
            why += ", 골드 부족"
        if kind == "NoRoom":
            why += ", 칸 부족"
        return why
    if kind in ("Merge", "MergeShortGold"):
        m = line.get("merge") or {}
        return f"같은 카드 {card} {m.get('tier', '?')} → {m.get('next_tier', '?')}, 그 카드를 빼고 찾은 비슷한 빌드 {cp}%(기준 {pct(thr)}, 영웅 전체 {hp}%), 칸 안 씀"
    if kind == "SaveGold":
        nx = line.get("next_shops") or {}
        w = nx.get("within_save_shops")
        return f"이 상점에 기준을 넘는 카드 없음, 앞으로 상점 {nx.get('save_shops', 3)}곳 안에 맞는 카드가 나올 확률 약 {round(w * 100) if w is not None else '?'}%"
    if kind == "Weak":
        return f"1순위 {card}도 비슷한 빌드 {cp}%(기준 {pct(thr)})"
    if kind == "HeroFavored":
        return f"1순위 {card}: 비슷한 빌드 {cp}%가 영웅 전체 {hp}%보다 낮음"
    if kind == "FewCards":
        return f"가진 카드 {k}종: 비슷한 빌드를 찾기에 부족"
    if kind == "EconomyBuy":
        return f"경제 카드 {card}"
    return KIND_KO.get(kind, kind or "?")


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("advice")
    ap.add_argument("db")
    ap.add_argument("game_db")
    ap.add_argument("--run")
    ap.add_argument("--out")
    a = ap.parse_args()

    names = card_names(a.game_db)

    def name(tid):
        return names.get(str(tid).lower(), str(tid)) if tid else "-"

    stem, lines = load_advice(Path(a.advice), a.run)
    # "Where to go" lines (screen = encounter) have their own section; the shop review skips them.
    encounter_lines = [l for l in lines if l.get("screen") == "encounter"]
    lines = [l for l in lines if l.get("screen") != "encounter"]
    lines, drawn = split_drawn(lines)
    run_id, commands, board = load_run(a.db, a.run or stem)
    test = any(l.get("test_input") for l in lines)

    merged = none = 0
    if run_id:
        lines, merged, none = merge_repeats(lines, commands)
    lines = attach_drawn(lines, drawn)
    rows = []
    for i, line in enumerate(lines):
        next_t = lines[i + 1]["t"] if i + 1 < len(lines) else None
        did, bought = action_after(line, next_t, commands) if run_id else ("판단 불가(DB에 이 판 없음)", None)
        later = bought_in_visit(line, commands) if run_id else []
        owned = {str(o).lower() for o in line.get("owned", [])}
        merge = bool(bought) and bought.lower() in owned
        if merge:
            did = "같은 카드 합치기"
        rows.append({**line, "did": did, "bought": bought, "later": later, "merge": merge})

    out: list[str] = []
    w = out.append
    w(f"# 판 복기: {run_id or stem}")
    w("")
    if test:
        w("> 시험용 자료: AdviceLog를 결정 기록으로 만든 입력입니다(게임이 쓴 기록 아님).")
        w("")
    w(f"같은 상점을 다시 쓴 줄 {merged}개는 마지막 줄로 합쳤고, kind \"none\" 줄 {none}개는 뺐습니다.")
    w("")
    w(f"추천 {len(rows)}줄, 영웅 {lines[0].get('hero')}, 끝 보드 {len(board)}장(마지막 전투 기준). 추천이 맞았는지는 판정하지 않습니다.")
    w("")

    # ---- 2. 물어볼 곳
    cands = []
    for r in rows:
        k = r.get("kind")
        known = not r["did"].startswith("판단 불가")
        if k in ("Buy", "Merge") and known and r.get("card") not in r["later"] and r.get("card_percent") is not None:
            cands.append((0, -(r["card_percent"] - (r.get("threshold_percent") or 0)), "추천한 카드를 사지 않음", r))
        elif k in CANNOT_JUDGE and r["merge"] and r["bought"].lower() in board:
            cands.append((1, 1, "판단 불가였는데 같은 카드 합치기, 끝 보드에 남음", r))
        elif k in CANNOT_JUDGE and r["bought"] and r["bought"].lower() in board:
            cands.append((1, 0, "판단 불가였는데 산 카드가 끝 보드에 남음", r))
        elif k == "SaveGold" and r["bought"]:
            cands.append((2, 0, "돈 모으기였는데 삼", r))
    cands.sort(key=lambda c: (c[0], c[1], c[3]["t"]))
    # 비슷한 상황(같은 종류에서 같은 날·시 또는 같은 카드)은 하나만 남깁니다. 세 종류가 모두 보이도록
    # 종류마다 2곳까지 먼저 고르고, 남는 자리는 순서대로 채웁니다(최대 5곳).
    picked, places, cards = [], set(), set()
    def fresh(c):
        r = c[3]
        return (c[0], r.get("day"), r.get("hour")) not in places and (c[0], r.get("card") or r["bought"]) not in cards
    def take(c):
        r = c[3]
        places.add((c[0], r.get("day"), r.get("hour")))
        cards.add((c[0], r.get("card") or r["bought"]))
        picked.append(c)
    for group in (0, 1, 2):
        for c in [c for c in cands if c[0] == group]:
            if sum(1 for p in picked if p[0] == group) == 2 or len(picked) >= 5:
                break
            if fresh(c):
                take(c)
    for c in cands:
        if len(picked) >= 5:
            break
        if c not in picked and fresh(c):
            take(c)
    picked.sort(key=lambda c: (c[0], c[1], c[3]["t"]))
    w(f"## 물어볼 곳 {len(picked)}곳")
    w("")
    if not picked:
        w("추천과 다르게 고른 곳이 없습니다.")
    for n, (_, _, why, r) in enumerate(picked, 1):
        w(f"### {n}. {r.get('day')}일차 {r.get('hour')}시 — {why}")
        w("")
        w(f"- 골드: {r.get('gold')} (수입 {r.get('income')})")
        w(f"- 가진 카드: {', '.join(name(o) for o in r.get('owned', []))}")
        shop_text = ", ".join(name(s.get("template")) + " " + pct(s.get("percent")) for s in r.get("shop", []))
        w(f"- 상점 카드(비슷한 빌드 비율): {shop_text}")
        w(f"- 추천: {KIND_KO.get(r.get('kind'), r.get('kind'))} [{r.get('rule')}] · {reason(r, name)}")
        w(f"- 실제: {r['did']}{' ' + name(r['bought']) if r['bought'] else ''}")
        w("")

    # ---- 1. 상점마다 추천과 행동
    w("## 상점마다 추천과 행동")
    w("")
    w("| 날 | 시 | 골드 | 추천 | 규칙 | 카드 | 비슷한 빌드 | 기준 | 영웅 전체 | 실제 행동 | 산 카드 | 끝 보드에 남음 | 화면 |")
    w("|---|---|---|---|---|---|---|---|---|---|---|---|---|")
    for r in rows:
        b = r["bought"]
        w(
            f"| {r.get('day')} | {r.get('hour')} | {r.get('gold')} | {KIND_KO.get(r.get('kind'), r.get('kind'))} | {r.get('rule')} | {name(r.get('card'))} | {pct(r.get('card_percent'))} | {pct(r.get('threshold_percent'))} | {pct(r.get('hero_percent'))} | {r['did']} | {name(b) if b else '-'} | {('Y' if b.lower() in board else 'N') if b and board else '-'} | {r['shown']} |"
        )
    w("")

    # ---- 3. 기준 확인
    w("## 기준 확인")
    w("")
    w("### 돈 모으기 예측과 그 뒤 상점 3곳")
    w("")
    w("「맞는 카드」 = 그 뒤 상점의 추천이 사기·골드 부족·칸 부족인 경우(모드가 기준을 넘는 카드를 본 곳).")
    w("")
    w("| 날 | 시 | 3곳 안 확률(예측) | 뒤 상점 수 | 맞는 카드 나옴 |")
    w("|---|---|---|---|---|")
    visits: list[tuple] = []
    for r in rows:
        v = (r.get("day"), r.get("hour"), r.get("encounter"))
        if not visits or visits[-1][0] != v:
            visits.append((v, []))
        visits[-1][1].append(r)
    saves = 0
    for vi, (v, group) in enumerate(visits):
        s = next((r for r in group if r.get("kind") == "SaveGold"), None)
        if s is None:
            continue
        saves += 1
        later = visits[vi + 1 : vi + 4]
        hit = any(r.get("kind") in FITTING for _, g in later for r in g)
        within = (s.get("next_shops") or {}).get("within_save_shops")
        w(f"| {v[0]} | {v[1]} | {round(within * 100) if within is not None else '?'}% | {len(later)} | {'Y' if hit else ('N' if len(later) == 3 else 'N(상점 부족)')} |")
    if saves == 0:
        w("| - | - | 돈 모으기 없음 | - | - |")
    w("")
    times = [r["read_ms"] for r in rows if isinstance(r.get("read_ms"), (int, float))]
    w("### 읽기 시간(read_ms)")
    w("")
    if times:
        w(f"- 중간값 {statistics.median(times):.1f}ms, 최대 {max(times):.1f}ms ({len(times)}줄)")
        if test:
            w("- 시험용 자료의 값은 게임 밖 재생 계산 시간입니다.")
    else:
        w("- 기록 없음")
    w("")
    w("### 규칙 id별 건수")
    w("")
    w("| 규칙 | 추천 | 건수 |")
    w("|---|---|---|")
    for (rule, kind), cnt in sorted(Counter((r.get("rule"), r.get("kind")) for r in rows).items(), key=lambda x: -x[1]):
        w(f"| {rule} | {KIND_KO.get(kind, kind)} | {cnt} |")
    w("")
    did = Counter(r["did"] for r in rows)
    w("### 행동 이은 결과")
    w("")
    for k, cnt in did.most_common():
        w(f"- {k}: {cnt}")

    # "Where to go" screens: suggestion and the player's next SelectEncounter (reference only).
    w("")
    w("### 어디로 갈지(만남 후보)")
    w("")
    if not encounter_lines:
        w("- 기록 없음")
    else:
        w("| 시각 | 규칙 | 추천 | 사용자 선택 | 같음 |")
        w("|---|---|---|---|---|")
        same = known = 0
        for l in encounter_lines:
            ids = {c.get("instance"): c.get("template") for c in l.get("choices", [])}
            went = next((c for c in commands if c["t"] >= l["t"] and c["command"] == "SelectEncounter"), None)
            picked = ids.get((went or {}).get("args", {}).get("id")) if went else None
            if picked:
                known += 1
                same += picked == l.get("card")
            w(f"| {l.get('t')} | {l.get('rule')} | {name(l.get('card')) if l.get('card') else '판단 불가'} | {name(picked) if picked else '-'} | {'예' if picked and picked == l.get('card') else '-'} |")
        w("")
        w(f"- 사용자 선택을 맞춘 화면 {known}곳 중 추천과 같음 {same}곳(정답이 아니라 참고)")

    text = "\n".join(out) + "\n"
    if a.out:
        Path(a.out).write_text(text, encoding="utf-8")
        print(f"wrote {a.out}")
    else:
        sys.stdout.reconfigure(encoding="utf-8")
        print(text)
    return 0


if __name__ == "__main__":
    sys.exit(main())
