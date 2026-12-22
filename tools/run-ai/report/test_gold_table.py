"""report/gold_table.py 시험. 실행: python -I report/test_gold_table.py (tools/run-ai 에서)"""
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import numpy as np
import gold_table as gt


def rec(day, hour, shop, draw, decision, offers=((4, 0.01),), reroll=2):
    return {"run": 1, "shop": shop, "draw": draw, "decision": decision, "day": day, "hour": hour, "gold": 20, "income": 5,
            "reroll": reroll, "offers": [{"price": p, "gain": g, "room": True} for p, g in offers]}


def test_rerolls_do_not_add_shops():
    few = [rec(1, 2, 1, 0, 0), rec(1, 2, 1, 0, 1)]
    many = few + [rec(1, 2, 1, k, 0) for k in range(1, 8)] + [rec(1, 2, 1, k, 1) for k in range(1, 8)]
    assert gt.shop_counts(few) == gt.shop_counts(many) == {(1, 2): 1}


def test_value_never_drops_and_flattens():
    recs = [rec(d, h, d * 10 + h, 0, 0, offers=((4, 0.01), (8, 0.02), (16, 0.03))) for d in (1, 2, 3) for h in (1, 2, 3)]
    table, _ = gt.build(recs, [3, 3, 2, 1])
    gt.check(table)


def test_reroll_costs_gold():
    # 새로고침 비용이 0골드로 계산되면 골드 0에서도 다시 뽑기로 이득이 생긴다. 비용이 있으면 골드 1에서는 다시 뽑을 수 없다.
    W = np.zeros(gt.G + 1)
    v = gt.visit_value(W, [([(1, 0.01)], 2), ([], 2)])
    assert v[0] == 0 and v[1] == 0.005 and v[3] > v[1]


if __name__ == "__main__":
    for name, f in list(globals().items()):
        if name.startswith("test_"):
            f()
            print("통과", name)
