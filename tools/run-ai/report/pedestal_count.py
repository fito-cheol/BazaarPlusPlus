"""가상 판에서 받침대 만남을 고른 횟수를 동작(올림·인챈트)별로 센다.
인챈트 받침대는 지금 아무것도 하지 않는다(07eed3f8). 예전에는 등급 올림으로 처리했다.
사용: python -I -X utf8 report/pedestal_count.py <가상 판 결과 jsonl...>
"""
import collections, json, re, sqlite3, sys

g = sqlite3.connect('file:local/GameData.db?mode=ro', uri=True)
kind = {}
for i, d in g.execute('select Id,Data from cards'):
    j = json.loads(d)
    if j.get('Type') == 'PedestalEncounter':
        b = (j.get('Behavior') or {}).get('$type', '')
        kind[j['InternalName']] = '올림' if b == 'TPedestalBehaviorUpgrade' else '인챈트'
count, runs, by_hero = collections.Counter(), collections.Counter(), collections.Counter()
n = 0
for path in sys.argv[1:]:
    for line in open(path, encoding='utf-8'):
        r = json.loads(line)
        n += 1
        hit = set()
        for x in r['Log']:
            m = re.match(r'^D\d+H\d+ \w+ 금\d+ Lv\d+ (?:Encounter|Pick) (.+?) — ', x)
            if m and m.group(1) in kind:
                count[(kind[m.group(1)], m.group(1))] += 1
                hit.add(kind[m.group(1)])
                by_hero[(r['Hero'], kind[m.group(1)])] += 1
        for k in hit:
            runs[k] += 1
print(f'{n}판')
for k in ('올림', '인챈트'):
    print(f"{k} 받침대: {sum(v for (a, _), v in count.items() if a == k)}번, 고른 판 {runs[k]}")
print('영웅별:', dict(by_hero))
for (a, name), v in count.most_common(12):
    print(f'  {a} {name}: {v}')
