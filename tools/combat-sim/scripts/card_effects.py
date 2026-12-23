"""cardfx 결과를 모드용 card-effects.json으로 바꾼다(관리 세션이 정한 형식). 이름·계정·판 번호는 넣지 않는다.
인자: cardfx.json 출력.json health_per_percent"""
import json, statistics as st, sys
sys.stdout.reconfigure(encoding='utf-8')
src, out, hpp = sys.argv[1], sys.argv[2], float(sys.argv[3])
cards, unsolved = {}, []
for r in json.load(open(src, encoding='utf-8'))['rows']:
    s = r['samples']
    if not s:
        if r['skipped'].get('엔진 오류'): unsolved.append({'template': r['template'], 'tier': r['tier'], 'why': '엔진 오류'})
        continue
    c = cards.setdefault(r['template'], {'type': r['type'], 'add': {}, 'up': {}})
    c['add'][r['tier']] = {'v': round(st.mean(x['add'] for x in s), 2), 'n': len(s), 'runs': len({x['run'] for x in s})}
    u = [x for x in s if x['up'] is not None]
    if u: c['up'][f"{r['tier']}>{r['to']}"] = {'v': round(st.mean(x['up'] for x in u), 2), 'n': len(u), 'runs': len({x['run'] for x in u})}
json.dump({'unit': '남은 체력 차이 %p', 'health_per_percent': hpp,
           'note': '개발용 6판(봉인 판 제외)의 그 영웅이 쓸 수 있는 보드에서, 하루 안쪽 기록 상대와 짝으로 잰 평균. add: 빈 칸에 새로 넣음(가진 카드는 빼서 비교), up: 한 등급 올림. n: 보드 수, runs: 판 수.',
           'cards': cards, 'unsolved': unsolved}, open(out, 'w', encoding='utf-8'), ensure_ascii=False, indent=1)
print('카드', len(cards), 'add', sum(len(c['add']) for c in cards.values()), 'up', sum(len(c['up']) for c in cards.values()), '못 푼 것', len(unsolved))
