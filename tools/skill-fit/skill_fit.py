"""스킬 조건 뽑기 시제품(2차, 모드에 넣기 전 측정용).

python -I tools/skill-fit/skill_fit.py <GameData.db> <decisions 폴더> [--check 30] [--out <파일.md>]

- GameData.db는 읽기만 합니다(mode=ro).
- 스킬마다 아이템에 걸린 조건(트리거 대상, 효과 대상, 전제 조건)을 뽑아 「맞는 아이템」을 정합니다.
  조건 없음(내 아이템 전부) / 조건 있음 / 판단 불가(읽을 수 없는 조건)로 나눕니다.
- 검증: 기록된 판의 마지막 보드에서 그 판이 가진 스킬과, 같은 영웅이 받을 수 있는 무작위 스킬의
  맞는 아이템 비율을 비교합니다. 판마다 한 번 셉니다. 시험 판 795557ca, 8d016806, c678065a는 뺍니다.
- 전투 결과·승률은 계산하지 않습니다. 아이템이 스킬 조건에 맞는지만 봅니다.
"""

from __future__ import annotations

import argparse
import json
import random
import sqlite3
import statistics
import sys
from collections import Counter
from pathlib import Path

TEST_RUNS = ("795557ca", "8d016806", "c678065a")
# Sections that hold the player's own items.
OWN_SECTIONS = {"SelfHand", "SelfHandAndStash", "SelfBoard", "AbsolutePlayerHandAndStash"}
TARGET_TYPES = {"TTargetCardSection", "TTargetCardRandom", "TTargetCardXMost", "TTargetCardPositional"}


class Unreadable(Exception):
    pass


def text(x):
    return x.decode() if isinstance(x, bytes) else x


def load(db: str):
    c = sqlite3.connect(f"file:{db}?mode=ro", uri=True)
    cards = {}
    for i, d in c.execute("SELECT Id, Data FROM cards"):
        cards[str(i).lower()] = json.loads(text(d))
    return cards


def title(card) -> str:
    return ((card.get("Localization") or {}).get("Title") or {}).get("Text") or "?"


def describe(card) -> str:
    loc = card.get("Localization") or {}
    parts = [((loc.get("Description") or {}).get("Text") or "")]
    parts += [(t.get("Content") or {}).get("Text") or "" for t in loc.get("Tooltips") or []]
    return " / ".join(p for p in parts if p)


def sources(skill):
    """(where, condition tree or None) for every place the skill points at the player's items."""
    out = []

    def target(t, where):
        if not isinstance(t, dict):
            return
        ty = t.get("$type")
        if ty in TARGET_TYPES:
            section = t.get("TargetSection")
            if section is None or section in OWN_SECTIONS:
                out.append((where, t.get("Conditions")))

    def walk(o, where):
        if isinstance(o, dict):
            ty = o.get("$type") or ""
            if ty.startswith("TTrigger") and "Subject" in o:
                target(o["Subject"], "trigger")
            # "only while you have none" asks for the opposite of the card: not a fit.
            if ty == "TPrerequisiteCardCount" and not (o.get("Amount") == 0 and o.get("Comparison") in ("Equal", "LessThanOrEqual")):
                target(o.get("Subject"), "prerequisite")
            if ty == "TReferenceValueCardCount":
                # "for each Weapon you have": the counted cards, apart from the cards that gain.
                target(o.get("Target"), "count")
                return
            for k, v in o.items():
                if k == "Target" and isinstance(v, dict) and v.get("$type") in TARGET_TYPES:
                    target(v, where)
                walk(v, where)
        elif isinstance(o, list):
            for v in o:
                walk(v, where)

    for key in ("Abilities", "Auras"):
        for ab in (skill.get(key) or {}).values():
            walk(ab, "effect")
    return out


def attrs(item):
    for tier in (item.get("Tiers") or {}).values():
        yield (tier or {}).get("Attributes") or {}


def compare(value, op, ref):
    return {
        "GreaterThan": value > ref,
        "GreaterThanOrEqual": value >= ref,
        "LessThan": value < ref,
        "LessThanOrEqual": value <= ref,
        "Equal": value == ref,
        "NotEqual": value != ref,
    }[op]


def matches(cond, item, iid) -> bool:
    """Whether an item card meets a condition tree. Conditions decided only in combat raise Unreadable."""
    if cond is None:
        return True
    ty = cond.get("$type")
    neg = bool(cond.get("IsNot"))
    if ty == "TCardConditionalAnd":
        return all(matches(c, item, iid) for c in cond.get("Conditions") or [])
    if ty == "TCardConditionalOr":
        return any(matches(c, item, iid) for c in cond.get("Conditions") or [])
    if ty in ("TCardConditionalTag", "TCardConditionalHiddenTag"):
        have = set(item.get("Tags" if ty == "TCardConditionalTag" else "HiddenTags") or [])
        want = cond.get("Tags") or []
        op = cond.get("Operator", "Any")
        if op == "Any":
            r = any(t in have for t in want)
        elif op == "All":
            r = all(t in have for t in want)
        elif op in ("None", "NotAny"):
            r = not any(t in have for t in want)
        else:
            raise Unreadable(f"tag operator {op}")
        return r != neg
    if ty == "TCardConditionalSize":
        return (item.get("Size") in (cond.get("Sizes") or [])) != neg
    if ty == "TCardConditionalType":
        return (cond.get("CardType") == "Item") != neg
    if ty == "TCardConditionalId":
        return (str(cond.get("Id")).lower() == iid) != neg
    if ty == "TCardConditionalHero":
        return any(h in (item.get("Heroes") or []) for h in cond.get("Heroes") or [])
    if ty == "TCardConditionalAttribute":
        ref = cond.get("ComparisonValue") or {}
        if ref.get("$type") != "TFixedValue":
            raise Unreadable("attribute compared to a non-fixed value")
        name = cond.get("Attribute")
        return any(compare(a.get(name, 0), cond.get("ComparisonOperator"), ref.get("Value")) for a in attrs(item))
    raise Unreadable(ty or "?")


def negative(cond) -> bool:
    if not isinstance(cond, dict):
        return False
    ty = cond.get("$type")
    if ty in ("TCardConditionalAnd", "TCardConditionalOr"):
        parts = cond.get("Conditions") or []
        return bool(parts) and all(negative(c) for c in parts)
    return bool(cond.get("IsNot")) or cond.get("Operator") in ("None", "NotAny")


def generic(cond) -> bool:
    return (
        isinstance(cond, dict)
        and cond.get("$type") == "TCardConditionalAttribute"
        and cond.get("Attribute") == "CooldownMax"
        and cond.get("ComparisonOperator") == "GreaterThan"
        and (cond.get("ComparisonValue") or {}).get("Value") == 0
    )


def classify(skill, items):
    """("none" | "condition" | "unreadable", fitting item ids or None, reasons)."""
    src = sources(skill)
    if not src:
        return "none", None, ["아이템을 가리키는 곳 없음"]
    # "Has a cooldown" alone is true of nearly every item: no condition.
    src = [(where, None if generic(cond) else cond) for where, cond in src]
    # When the skill fires on a kind of item, that kind is what the skill asks for; the effect
    # targets (often other items) would widen the set (hand check: 4 of 30 too wide).
    # Same for "for each Weapon you have": the counted kind (shown on screen) comes before the cards that gain.
    # A trigger on "a non-Burn, non-Poison item" names what the skill does not ask for: dropped.
    src = [(where, cond) for where, cond in src if not (where == "trigger" and negative(cond))]
    for first in ("trigger", "count"):
        if any(where == first and cond is not None for where, cond in src):
            src = [(where, cond) for where, cond in src if where == first]
            break
    fitting, unreadable, conditioned = set(), [], False
    for where, cond in src:
        if cond is None:
            continue
        conditioned = True
        try:
            fitting |= {iid for iid, it in items.items() if matches(cond, it, iid)}
        except Unreadable as e:
            unreadable.append(f"{where}: {e}")
    if not conditioned:
        return "none", None, ["내 아이템 전부"]
    if unreadable and not fitting:
        return "unreadable", None, unreadable
    return "condition", fitting, unreadable


def summarize(cond) -> str:
    if cond is None:
        return "전부"
    ty = cond.get("$type", "?").replace("TCardConditional", "")
    if ty in ("And", "Or"):
        return "(" + (" 그리고 " if ty == "And" else " 또는 ").join(summarize(c) for c in cond.get("Conditions") or []) + ")"
    neg = "아님 " if cond.get("IsNot") else ""
    if ty in ("Tag", "HiddenTag"):
        return neg + ty + ":" + "/".join(cond.get("Tags") or []) + f"({cond.get('Operator')})"
    if ty == "Size":
        return neg + "크기:" + "/".join(cond.get("Sizes") or [])
    if ty == "Attribute":
        return f"{cond.get('Attribute')} {cond.get('ComparisonOperator')} {(cond.get('ComparisonValue') or {}).get('Value')}"
    if ty == "Type":
        return neg + "종류:" + str(cond.get("CardType"))
    return neg + ty


def final_states(folder: Path):
    """(run, hero, board item ids, owned skill ids) from the last state of each recorded run."""
    for f in sorted(folder.glob("*.jsonl")):
        if any(t in f.name for t in TEST_RUNS):
            continue
        hero, last = None, None
        for line in f.read_text(encoding="utf-8").splitlines():
            r = json.loads(line)
            if r.get("command") == "InitializeRun":
                hero = (r.get("args") or {}).get("selectedHero") or hero
            a = r.get("after")
            if isinstance(a, dict) and a.get("items"):
                last = a
        if not last or not hero:
            continue
        board = [str(x["template"]).lower() for x in last.get("items") or [] if x.get("type") == "Item" and x.get("owner") == "Player"]
        skills = [str(x["template"]).lower() for x in last.get("skills") or [] if x.get("owner") == "Player"]
        yield f.stem, hero, board, skills


def boards(db: str):
    """(opponent account, hero, day, item ids, skill ids) once per opponent, test runs left out."""
    c = sqlite3.connect(f"file:{db}?mode=ro", uri=True)
    seen = set()
    q = "select b.run_id, b.opponent_account_id, b.opponent_hero, b.day, s.opponent_hand_json, s.opponent_skills_json from battles b join battle_snapshots s using(battle_id) order by b.recorded_at_ms"
    for run, acc, hero, day, hand, sk in c.execute(q):
        if any((run or "").startswith(t) for t in TEST_RUNS) or acc in seen:
            continue
        hand, sk = json.loads(hand), json.loads(sk)
        its = [str(x["template_id"]).lower() for x in hand.get("items", []) if x.get("type") == "Item"]
        sks = [str(x["template_id"]).lower() for x in sk.get("items", [])]
        if not its or not sks:
            continue
        seen.add(acc)
        yield acc, ("TheDragons" if hero == "Hero8" else hero), day, its, sks


def boot(values, n=4000, seed=7):
    rng = random.Random(seed)
    means = sorted(statistics.mean(rng.choice(values) for _ in values) for _ in range(n))
    return means[int(n * 0.025)], means[int(n * 0.975)]


def battle_check(db, skills, items, result):
    w = []
    bs = list(boards(db))
    w.append("")
    w(f"## 상대 보드 검증 (상대 {len(bs)}명, 상대마다 1번, 시험 판 제외)") if False else w.append(f"## 상대 보드 검증 (상대 {len(bs)}명, 상대마다 1번, 시험 판 제외)")
    w.append("")
    w.append("가진 스킬과 비교 스킬의 「맞는 아이템 비율」 차이. 비교 A = 같은 영웅·날 ±2인 다른 상대 보드가 가진 스킬, 비교 B = 그 영웅과 공용 스킬 전체(등급은 반영 못 함).")
    w.append("")
    w.append("| 상대 | 영웅 | 날 | 아이템 | 조건 스킬 | 가진 스킬 비율 | 비교 A 비율(스킬 수) | 비교 B 비율 |")
    w.append("|---|---|---|---|---|---|---|---|")

    def share(i, board):
        return sum(1 for b in board if b in result[i][1]) / len(board)

    da, db_, by_hero = [], [], {}
    for n, (acc, hero, day, board, sks) in enumerate(bs, 1):
        mine = [i for i in sks if i in result and result[i][0] == "condition"]
        if not mine:
            continue
        others = [i for (a2, h2, d2, _, s2) in bs if a2 != acc and h2 == hero and abs((d2 or 0) - (day or 0)) <= 2 for i in s2 if i in result and result[i][0] == "condition"]
        pool = [i for i, s in skills.items() if result[i][0] == "condition" and (hero in (s.get("Heroes") or []) or "Common" in (s.get("Heroes") or []))]
        m = statistics.mean(share(i, board) for i in mine)
        a_ = statistics.mean(share(i, board) for i in others) if others else None
        b_ = statistics.mean(share(i, board) for i in pool)
        if a_ is not None:
            da.append(m - a_)
        db_.append(m - b_)
        by_hero.setdefault(hero, []).append(m - b_)
        w.append(f"| {n} | {hero} | {day} | {len(board)} | {len(mine)} | {m:.0%} | {'-' if a_ is None else f'{a_:.0%} ({len(others)})'} | {b_:.0%} |")
    w.append("")
    for label, d in (("비교 A(같은 영웅·비슷한 날 다른 보드의 스킬)", da), ("비교 B(영웅·공용 스킬 전체)", db_)):
        if len(d) >= 2:
            lo, hi = boot(d)
            w.append(f"- {label}: 상대 {len(d)}명, 차이 평균 {statistics.mean(d):+.0%}p, 95% 구간 {lo:+.0%}p ~ {hi:+.0%}p")
    w.append("- 영웅별 방향(비교 B): " + ", ".join(f"{h} {sum(x > 0 for x in v)}/{len(v)} 위" for h, v in sorted(by_hero.items())))

    # Item pairs: board items that another board item asks for (an item's own conditions), days 1-3 apart.
    icls = {i: classify(it, items) for i, it in items.items()}
    w.append("")
    w.append("## 아이템끼리 맞는 쌍 (상대 보드 대 같은 영웅의 무작위 보드)")
    w.append("")
    w.append("한 아이템의 조건(예: Beach Ball → Aquatic·Toy)에 맞는 다른 아이템이 보드에 있으면 그 아이템을 「짝 있음」으로 셉니다. 무작위 보드 = 같은 영웅·공용 아이템에서 같은 수를 뽑은 보드 200개.")
    w.append("")
    w.append("| 날 | 상대 | 실제 보드: 짝 있는 아이템 비율 | 무작위 보드 | 차이 평균(95% 구간) |")
    w.append("|---|---|---|---|---|")
    rng = random.Random(11)

    def paired(board):
        hits = 0
        for x in board:
            k, fit, _ = icls.get(x, ("none", None, []))
            if k == "condition" and any(y != x and y in fit for y in board):
                hits += 1
        return hits / len(board)

    groups = {"1~3일": [b for b in bs if (b[2] or 0) <= 3], "4일 이후": [b for b in bs if (b[2] or 0) > 3]}
    for label, g in groups.items():
        diffs, real, rand = [], [], []
        for acc, hero, day, board, _ in g:
            pool = [i for i, it in items.items() if hero in (it.get("Heroes") or []) or "Common" in (it.get("Heroes") or [])]
            r_ = statistics.mean(paired(rng.sample(pool, len(board))) for _ in range(200))
            p_ = paired(board)
            real.append(p_)
            rand.append(r_)
            diffs.append(p_ - r_)
        if len(diffs) >= 2:
            lo, hi = boot(diffs)
            w.append(f"| {label} | {len(diffs)} | {statistics.mean(real):.0%} | {statistics.mean(rand):.0%} | {statistics.mean(diffs):+.0%}p ({lo:+.0%}p ~ {hi:+.0%}p) |")
    w.append("")
    w.append("이 비교는 「사람들이 자기 덱에 맞는 카드·스킬을 고른다」까지만 말합니다. 승패와는 잇지 않습니다.")
    return w


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("db")
    ap.add_argument("decisions")
    ap.add_argument("--check", type=int, default=30)
    ap.add_argument("--out")
    ap.add_argument("--seed", type=int, default=23)
    ap.add_argument("--dump", help="json file of every skill's result, for the Core cross-check")
    ap.add_argument("--battles", help="bazaarplusplus.db: opponent boards for the check")
    a = ap.parse_args()
    cards = load(a.db)
    items = {i: c for i, c in cards.items() if c.get("$type") == "TCardItem"}
    skills = {i: c for i, c in cards.items() if c.get("$type") == "TCardSkill"}
    result = {i: classify(s, items) for i, s in skills.items()}

    out = []
    w = out.append
    w("# 스킬 조건 뽑기 결과(시제품)")
    w("")
    kinds = Counter(r[0] for r in result.values())
    w("| 분류 | 스킬 수 |")
    w("|---|---|")
    for k, label in (("condition", "조건 있음"), ("none", "조건 없음(내 아이템 전부·아이템 안 가리킴)"), ("unreadable", "판단 불가(전투 중에만 정해지는 조건)")):
        w(f"| {label} | {kinds.get(k, 0)} |")
    partial = sum(1 for r in result.values() if r[0] == "condition" and r[2])
    w("")
    w(f"조건 있음 중 일부 조건을 못 읽은 스킬 {partial}개(읽은 조건만으로 셈).")
    why = Counter(x.split(": ", 1)[-1] for r in result.values() if r[0] == "unreadable" for x in r[2])
    w("")
    w("못 읽은 조건 종류: " + ", ".join(f"{k} {v}" for k, v in why.most_common()))

    # ---- validation: owned skills vs random skills of the same hero, one count per run
    w("")
    w("## 검증: 판이 가진 스킬 대 무작위 스킬 (마지막 보드 기준, 판마다 1번)")
    w("")
    w("| 판 | 영웅 | 보드 아이템 | 가진 조건 스킬 | 가진 스킬: 맞는 아이템 비율 | 무작위 스킬: 맞는 아이템 비율 | 가진 스킬: 1개 이상 맞음 | 무작위: 1개 이상 맞음 |")
    w("|---|---|---|---|---|---|---|---|")
    diffs = []
    for run, hero, board, owned in final_states(Path(a.decisions)):
        h = "TheDragons" if hero == "Hero8" else hero
        pool = [i for i, s in skills.items() if result[i][0] == "condition" and (h in (s.get("Heroes") or []) or "Common" in (s.get("Heroes") or []))]
        mine = [i for i in owned if i in result and result[i][0] == "condition"]
        if not board or not mine or not pool:
            continue

        def share(i):
            return sum(1 for b in board if b in result[i][1]) / len(board)

        def any_fit(i):
            return any(b in result[i][1] for b in board)

        m, r = statistics.mean(share(i) for i in mine), statistics.mean(share(i) for i in pool)
        m1, r1 = statistics.mean(any_fit(i) for i in mine), statistics.mean(any_fit(i) for i in pool)
        diffs.append(m - r)
        w(f"| {run} | {hero} | {len(board)} | {len(mine)} | {m:.0%} | {r:.0%} | {m1:.0%} | {r1:.0%} |")
    if diffs:
        w("")
        w(f"가진 스킬이 무작위보다 맞는 아이템 비율이 높은 판 {sum(d > 0 for d in diffs)}/{len(diffs)}, 차이 평균 {statistics.mean(diffs):+.0%}.")

    # ---- hand check list
    w("")
    w(f"## 손 확인용 무작위 스킬 {a.check}개 (설명 대 뽑은 조건)")
    w("")
    rng = random.Random(a.seed)
    for i in rng.sample(sorted(skills), a.check):
        s = skills[i]
        k, fit, notes = result[i]
        conds = "; ".join(f"{where}: {summarize(c)}" for where, c in sources(s)) or "-"
        names = sorted(title(items[x]) for x in fit)[:6] if fit else []
        w(f"- {title(s)} [{k}] — 설명: {describe(s)[:160]}")
        w(f"  - 뽑은 조건: {conds}" + (f" · 못 읽음: {', '.join(notes)}" if k != 'none' and notes else ""))
        if fit is not None:
            w(f"  - 맞는 아이템 {len(fit)}개, 예: {', '.join(names)}")
    if a.dump:
        # For the Core cross-check (shop-replay "skills"): kind, partial, fitting item ids per skill.
        Path(a.dump).write_text(json.dumps({i: [k, bool(n) if k == "condition" else k == "unreadable", sorted(f or [])] for i, (k, f, n) in result.items()}), encoding="utf-8")
    if a.battles:
        out.extend(battle_check(a.battles, skills, items, result))
    text_out = "\n".join(out) + "\n"
    if a.out:
        Path(a.out).write_text(text_out, encoding="utf-8")
    else:
        sys.stdout.buffer.write(text_out.encode("utf-8"))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
