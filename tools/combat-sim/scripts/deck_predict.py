"""덱별 카드 값으로 예측(모드 DeckCardEffects와 같은 계산). 예시 검사: deck_predict.py check <deck-effects-example.json>"""
import json, math, sys
from collections import defaultdict
sys.stdout.reconfigure(encoding='utf-8')
class Predictor:
    def __init__(self, table, top=10):
        self.top = top; self.decks = table['decks']
        self.by_hero = defaultdict(list)
        for d, v in self.decks.items(): self.by_hero[v['hero']].append(d)
        self.holders = defaultdict(lambda: defaultdict(int))
        for d, v in self.decks.items():
            for c in set(v['cards']): self.holders[v['hero']][c] += 1
        vals = defaultdict(list)   # (template, kind, tier) -> deck -> [values]
        for r in table['rows']:
            if r.get('margin_pp') is None or (r.get('n') or 0) < 3: continue
            tier = r['to'] if r['kind'] == 'insert' else r['from']
            vals[(r['template'], r['kind'], tier, r['deck'])].append(r['margin_pp'])
        self.vals = defaultdict(dict)
        for (t, k, tr, d), v in vals.items(): self.vals[(t, k, tr)][d] = sum(v) / len(v)
    def predict(self, hero, board, cand, kind, tier):
        decks = self.by_hero.get(hero, []); N = len(decks)
        have = {d: v for d, v in self.vals.get((cand, kind, tier), {}).items() if self.decks[d]['hero'] == hero}
        if len(have) < 3: return None
        mine = set(board) - {cand}
        def score(d):
            cs = set(self.decks[d]['cards'])
            return sum(math.log(N / self.holders[hero][c]) for c in mine if c in cs and self.holders[hero][c])
        sc = sorted(((score(d), d) for d in have), key=lambda x: (-x[0], x[1]))[:self.top]
        tot = sum(s for s, _ in sc)
        if tot <= 0: return None
        return sum(s * have[d] for s, d in sc) / tot
if __name__ == '__main__' and sys.argv[1] == 'check':
    ex = json.load(open(sys.argv[2], encoding='utf-8'))
    p = Predictor(ex['table']); bad = 0
    for e in ex['examples']:
        got = p.predict(e['hero'], e['board'], e['candidate'], e['kind'], e['tier'])
        same = (got is None and e['expected'] is None) or (got is not None and e['expected'] is not None and abs(got - e['expected']) < 1e-9)
        bad += not same; print(e['name'], '기대', e['expected'], '계산', got, '같음' if same else '다름')
    print('다른 예시', bad)
