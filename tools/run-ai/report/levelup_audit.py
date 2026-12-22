"""기록의 레벨업 화면을 레벨업 규칙(level_ups 표)과 대조한다.

화면마다 「나온 후보가 모두 규칙이 허용하는 묶음 안에 있나」를 두 기준으로 센다.
- 넓은 기준: 조건을 통과하는 모든 묶음의 카드 안.
- 좁은 기준: 표의 Sequential 순서로 조건을 통과하는 앞쪽 Limit개 묶음의 카드 안(한 번에 Limit개만 보이는 순서까지 맞는지).
규칙 두 가지:
- 전: 고치기 전 코드(표 N번을 N레벨에, 영웅 조건의 Operator 무시, 영웅 이름 변환 없음).
- 후: 고친 코드(표 N-1번, Operator 반영, TheDragons→Hero8).
- 후+카드 영웅: 후에 더해, 카드의 영웅 칸(Heroes)이 그 영웅이나 Common인 카드만 후보(빈 묶음은 건너뜀).
판에서 실제 상태로 판정할 수 없는 조건(음표 자리)은 통과로 보고 화면에 「모름」을 단다.
사용: python report/levelup_audit.py  (local/GameData.db, local/decisions-rewards/*.jsonl을 읽기만 한다)
"""
import json, sqlite3, sys
from pathlib import Path

TEST_RUNS = {'795557ca', '8d016806', 'c678065a'}   # 시험 갈래 판: 규칙을 정할 때 보지 않은 판
db = sqlite3.connect('file:local/GameData.db?mode=ro', uri=True)
cards = {i.lower(): json.loads(d) for i, d in db.execute('select Id,Data from cards')}
LU = {int(i): json.loads(d) for i, d in db.execute('select Id,Data from level_ups')}
TIERS = ['Bronze', 'Silver', 'Gold', 'Diamond', 'Legendary']
N = lambda t: (cards.get((t or '').lower()) or {}).get('InternalName', t)
ALL = {x.lower() for j in LU.values() for g in j['Rewards']['Groups'] for f in g['Filters'] for x in f.get('Ids', [])}


def card_cond(c, card):
    if not c:
        return True
    t = c['$type']
    if t == 'TCardConditionalAnd':
        return all(card_cond(x, card) for x in c['Conditions'])
    if t == 'TCardConditionalOr':
        return any(card_cond(x, card) for x in c['Conditions'])
    d = cards.get(card['template'].lower(), {})
    if t == 'TCardConditionalId':
        hit = c['Id'].lower() == card['template'].lower()
    elif t == 'TCardConditionalTier':
        hit = card.get('tier') in c['Tiers']
    elif t == 'TCardConditionalHiddenTag':
        hit = bool(set(c['Tags']) & set(d.get('HiddenTags') or []))
    elif t == 'TCardConditionalTag':
        hit = bool(set(c['Tags']) & set(d.get('Tags') or []))
    else:
        raise KeyError(t)
    return hit != bool(c.get('IsNot'))


def cmp(a, op, b):
    return {'Equal': a == b, 'NotEqual': a != b, 'GreaterThan': a > b, 'GreaterThanOrEqual': a >= b,
            'LessThan': a < b, 'LessThanOrEqual': a <= b}[op]


def eligible(g, hero, state, fixed):
    """(통과 여부, 모르는 조건이 있었나)"""
    unknown = False
    for p in g.get('Prerequisites') or []:
        if p['$type'] == 'TPrerequisiteRun':
            c = p['Conditions']
            if c['$type'] == 'TRunConditionalPlayerHero':
                h = ('Hero8' if hero == 'TheDragons' else hero) if fixed else hero
                listed = h in c['Heroes']
                ok = (not listed) if (fixed and c.get('Operator') == 'None') else listed
                if not ok:
                    return False, unknown
            else:
                unknown = True
        elif p['$type'] == 'TPrerequisiteCardCount':
            s = p['Subject']
            sec = s['TargetSection']
            pool = state['skills'] if 'Skill' in sec else [i for i in state['items'] if sec != 'SelfBoard' or i.get('section') == 'Hand']
            n = sum(1 for x in pool if card_cond(s.get('Conditions'), x))
            if not cmp(n, p['Comparison'], p.get('Amount', 1)):
                return False, unknown
        else:
            unknown = True
    return True, unknown


def hero_card(t, hero):
    hs = cards.get(t, {}).get('Heroes') or []
    return 'Common' in hs or ('Hero8' if hero == 'TheDragons' else hero) in hs


def allowed(level, hero, state, fixed, hero_cards=False):
    row = LU.get(level - 1 if fixed else level)
    if not row:
        return set(), set(), False
    r = row['Rewards']
    limit = int(r['Limit']['Value'])
    wide, narrow, unknown, taken = set(), set(), False, 0
    for g in r['Groups']:
        ok, u = eligible(g, hero, state, fixed)
        unknown |= u
        if not ok:
            continue
        ids = {x.lower() for f in g['Filters'] for x in f.get('Ids', [])}
        if hero_cards:
            ids = {t for t in ids if hero_card(t, hero)}
            if not ids:
                continue
        wide |= ids
        if r['SelectionMethod'] == 'Sequential' and taken < limit:
            narrow |= ids
            taken += 1
    if r['SelectionMethod'] != 'Sequential':
        narrow = wide
    return wide, narrow, unknown


screens = []
for path in sorted(Path('local/decisions-rewards').glob('*.jsonl')):
    run = path.stem
    hero, seen = None, set()
    for line in open(path, encoding='utf-8'):
        d = json.loads(line)
        if d['command'] == 'InitializeRun':
            hero = d['args']['selectedHero']
        b = d.get('before') or {}
        if b.get('state') != 'LevelUp':
            continue
        sel = [x['template'].lower() for x in b.get('selection') or []]
        lvl = b['player']['Level']
        key = (lvl, tuple(sel))
        if not sel or key in seen:
            continue
        seen.add(key)
        top = all(t in ALL for t in sel)
        state = {'skills': [{'template': s['template'], 'tier': s.get('tier')} for s in b.get('skills') or []],
                 'items': [{'template': i['template'], 'tier': i.get('tier'), 'section': i.get('section')} for i in b.get('items') or []]}
        screens.append(dict(run=run, hero=hero, level=lvl, day=b['day'], sel=sel, top=top, state=state))

top = [s for s in screens if s['top']]
print(f'레벨업 화면 {len(screens)}개(중복 제거), 그중 레벨업 표에서 바로 나온 첫 화면 {len(top)}개, 이어진 고르기 화면 {len(screens) - len(top)}개(대조 제외)')
for label, group in (('규칙을 찾을 때 본 판', [s for s in top if s['run'] not in TEST_RUNS]),
                     ('규칙을 찾을 때 안 본 판(시험 갈래)', [s for s in top if s['run'] in TEST_RUNS])):
    print(f'\n## {label}: 화면 {len(group)}개, 판 {sorted({s["run"] for s in group})}')
    for fixed, hc, name in ((False, False, '전'), (True, False, '후'), (True, True, '후+카드 영웅')):
        w = n = unk = 0
        bad = []
        for s in group:
            wide, narrow, u = allowed(s['level'], s['hero'], s['state'], fixed, hc)
            okw = all(t in wide for t in s['sel'])
            okn = all(t in narrow for t in s['sel'])
            w += okw
            n += okn
            unk += u
            if not okn:
                extra = [N(t) for t in s['sel'] if t not in narrow]
                missing = [N(t) for t in narrow if t not in s['sel']]
                bad.append(f"{s['run']} {s['hero']} D{s['day']} Lv{s['level']}: 규칙 밖 {extra} / 규칙은 냈는데 없는 것 {missing[:6]}")
        print(f"  {name}: 넓은 기준 {w}/{len(group)}, 좁은 기준(앞 Limit개 묶음) {n}/{len(group)}, 판정 못 한 조건이 있던 화면 {unk}")
        if hc:
            for x in bad:
                print('    안 맞음', x)
