"""추천으로 사는 AI(RUNAI_ADVISOR=1) 갈래에서 추천이 정한 상점 결정과 규칙별 횟수.

사용: python -I -X utf8 report/advisor_stats.py <local 폴더> <태그>
- <local>/<태그>-*.out의 「상점 결정」「추천 규칙」 줄을 더한다(무료 상점은 추천을 쓰지 않아 빠짐).
- <local>/play/ai-<태그>-dev-*.jsonl에서 추천이 정한 결정의 종류와 그때 골드·날을 센다.
- 「S40후보 S24」 같은 줄은 RUNAI_GOLDCHECK가 꺼져 있을 때 c674e08c 돈 모으기 확인으로 바뀔 곳 수(결정은 그대로).
- 사기 추천인데 이어진 빈칸이 없으면 먼저 빈칸을 모은다(로그 「칸 모으기」. 그 뒤 같은 상점에서 추천을 한 번 더 물어 규칙 횟수가 1 늘므로 뺀다). 그래도 못 산 경우는 「규칙 횟수 − 로그의 사기 결정」.
"""
import collections, glob, json, os, re, statistics, sys

local, tag = sys.argv[1], sys.argv[2]
adv = ai = 0
rules = collections.Counter()
for f in glob.glob(os.path.join(local, f'{tag}-*.out')) + glob.glob(os.path.join(local, f'{tag}.out')):
    raw = open(f, 'rb').read()
    try:
        text = raw.decode('utf-8')
    except UnicodeDecodeError:
        text = raw.decode('cp949', errors='replace')
    for l in text.splitlines():
        m = re.search(r'상점 결정: 추천이 정함 (\d+), 지금 AI가 정함 (\d+)', l)
        if m:
            adv += int(m.group(1)); ai += int(m.group(2))
        m = re.search(r'추천 규칙\s+(\d+) (\S+) (\S+)', l)
        if m:
            rules[(m.group(2), m.group(3))] += int(m.group(1))
logged = collections.Counter()
gold = collections.defaultdict(list)
runs = 0
gathered = 0
rerolls = 0
reroll_visits = collections.Counter()
for f in glob.glob(os.path.join(local, 'play', f'ai-{tag}-dev-*.jsonl')):
    if '.partial-' in f:
        continue
    for l in open(f, encoding='utf-8'):
        runs += 1
        rec = json.loads(l)
        per_visit = collections.Counter()
        for x in rec['Log']:
            mr = re.match(r'D(\d+)H(\d+) Shop 금\d+ .*? Reroll', x)
            if mr:
                rerolls += 1
                per_visit[(mr.group(1), mr.group(2))] += 1
            m = re.match(r'D(\d+)H\d+ Shop 금(\d+) .*\[추천 (\S+)\] (\w+)', x)
            if m and '칸 모으기' in x:
                gathered += 1
            elif m:
                logged[(m.group(3), m.group(4))] += 1
                gold[m.group(4)].append((int(m.group(1)), int(m.group(2))))
        for n in per_visit.values():
            reroll_visits[n] += 1
total = adv + ai
print(f'판 {runs}, 유료 상점 결정 {total}: 추천이 정함 {adv}({adv / max(1, total):.0%}), 지금 AI가 정함 {ai}')
print('| 규칙 | 종류 | 추천 횟수 | 추천대로 한 결정 |')
print('|---|---|---|---|')
for (rid, kind), n in rules.most_common():
    if '후보' in rid:
        continue
    print(f'| {rid} | {kind} | {n} | {logged[(rid, kind)]} |')
buy = sum(n for (r, k), n in rules.items() if k in ('Buy', 'Merge', 'EconomyBuy'))
buy_done = sum(n for (r, k), n in logged.items() if k in ('Buy', 'Merge', 'EconomyBuy'))
rare = sum(n for (r, k), n in rules.items() if k in ('NoMatch', 'Weak', 'FewCards', 'HeroFavored'))
blocked = sum(n for (r, k), n in rules.items() if k in ('ShortGold', 'NoRoom', 'MergeShortGold'))
print(f'사기 추천 {buy}번 중 산 것 {buy_done}번(그중 빈칸을 모은 뒤 산 것 {gathered}번), 사지 못해 지금 AI에게 넘긴 것 {buy - buy_done - gathered}번(칸 모으기 뒤 다시 물은 것은 뺌). 맞는 카드가 없거나 기준 미달 {rare}번, 골드·칸에 막힘 {blocked}번.')
save = sum(n for (r, k), n in rules.items() if k == 'SaveGold')
cand = collections.Counter()
for (r, k), n in rules.items():
    if '후보' in r:
        cand[r.replace('후보', '')] += n
s41 = cand['S41-확률0'] + cand['S41-새로고침없음']
print(f'돈 모으기 {save}번 중 c674e08c 확인(RUNAI_GOLDCHECK)으로 바뀔 곳: S40(새로고침 가능) {cand["S40"]}번, S41(사지 않고 다음으로) {s41}번'
      f'(새로고침 확률 0: {cand["S41-확률0"]}, 새로고침 없음·상점 풀 밖: {cand["S41-새로고침없음"]}).')
print(f'새로고침 {rerolls}번(판당 {rerolls / max(1, runs):.2f}), 상점 방문별 횟수 {dict(sorted(reroll_visits.items()))}')
for kind, xs in sorted(gold.items()):
    g = [x[1] for x in xs]
    by_day = collections.Counter(d for d, _ in xs)
    print(f'{kind}: {len(xs)}번, 골드 중앙값 {statistics.median(g)}, 최소 {min(g)}, 최대 {max(g)}, 날별 {dict(sorted(by_day.items()))}')
