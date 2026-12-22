"""2C: does weighting ten-win boards by run counts help shop picks? Can card makeup predict ten-win rate?

usage: python weights_eval.py <builds.json> [--seeds 5] [--no-model]
Only numpy. Every comparison is paired per seed against the current statistics (each board counts once).
"""
import argparse, json, math, sys
import numpy as np

sys.path.insert(0, __file__.rsplit("/", 1)[0] if "/" in __file__ else ".")
from train import Model  # noqa: E402

T95 = {2: 12.71, 3: 4.30, 4: 3.18, 5: 2.78, 6: 2.57, 7: 2.45, 8: 2.36, 9: 2.31, 10: 2.26}
OWNED = (1, 2, 3, 4)
WEIGHTS = {
    "once": lambda tw: np.ones_like(tw),
    "tw": lambda tw: tw,
    "sqrt": np.sqrt,
    "log": lambda tw: np.log1p(tw),
}


def load(path):
    d = json.load(open(path, encoding="utf-8"))
    rows = []
    for hero, v in d["heroes"].items():
        for b in v["builds"]:
            items = sorted(set(b[0]))
            st = b[2]
            if len(items) >= 2:
                rows.append(dict(hero=hero, items=items, done=st[0], tw=st[1]))
    return d, rows


def groups(rows, thr=0.6):
    """Union boards of the same hero whose item sets have Jaccard >= thr."""
    parent = list(range(len(rows)))

    def find(i):
        while parent[i] != i:
            parent[i] = parent[parent[i]]
            i = parent[i]
        return i

    by_hero = {}
    for i, r in enumerate(rows):
        by_hero.setdefault(r["hero"], []).append(i)
    for idx in by_hero.values():
        sets = [set(rows[i]["items"]) for i in idx]
        for a in range(len(idx)):
            for b in range(a + 1, len(idx)):
                inter = len(sets[a] & sets[b])
                if inter and inter / len(sets[a] | sets[b]) >= thr:
                    ra, rb = find(idx[a]), find(idx[b])
                    if ra != rb:
                        parent[ra] = rb
    return [find(i) for i in range(len(rows))]


def split(rows, gid, seed, grouped):
    rng = np.random.default_rng(seed)
    if grouped:
        keys = sorted(set(gid))
        test_keys = set(rng.permutation(keys)[: len(keys) // 10].tolist())
        test = [i for i in range(len(rows)) if gid[i] in test_keys]
    else:
        test = rng.permutation(len(rows))[: len(rows) // 10].tolist()
    ts = set(test)
    return [i for i in range(len(rows)) if i not in ts], test


class Stat:
    """TenWinFitAdvisor.Rank with a per-board weight (sample choice still counts boards)."""

    def __init__(self, rows, train, n_items):
        self.m, self.tw = {}, {}
        for i in train:
            r = rows[i]
            self.m.setdefault(r["hero"], []).append(r["items"])
            self.tw.setdefault(r["hero"], []).append(r["tw"])
        for h in list(self.m):
            M = np.zeros((len(self.m[h]), n_items), dtype=np.float32)
            for k, items in enumerate(self.m[h]):
                M[k, items] = 1
            self.m[h] = M
            self.tw[h] = np.array(self.tw[h], dtype=np.float64)
        self.pool = {h: np.flatnonzero(M.sum(0)) for h, M in self.m.items()}

    def scores(self, hero, owned, weight, minimum=20):
        M = self.m[hero]
        mask = np.ones(len(M), bool)
        if owned:
            c = M[:, owned].sum(1)
            allm, halfm = c == len(owned), c >= (len(owned) + 1) // 2
            if allm.sum() >= minimum:
                mask = allm
            elif halfm.sum() >= minimum:
                mask = halfm
        w = WEIGHTS[weight](self.tw[hero])[mask]
        return w @ M[mask]


def tasks(rows, test, seed):
    rng = np.random.default_rng(seed + 1000)
    out = []
    for i in test:
        r = rows[i]
        for k in OWNED:
            if len(r["items"]) > k:
                perm = [int(x) for x in rng.permutation(r["items"])]
                out.append((i, k, perm[:k], perm[k:], rng.integers(1 << 30)))
    return out


def score_tasks(rows, stat, model, tk, method):
    """Per task: (top1, hit3, hit10, shop5)."""
    res = np.zeros((len(tk), 4))
    for t, (i, k, owned, targets, s) in enumerate(tk):
        hero = rows[i]["hero"]
        rng = np.random.default_rng(s)
        cands = np.setdiff1d(stat.pool[hero], owned)
        use_model = method == "model" or (method == "mix" and k >= 3)
        if use_model:
            sc = model.scores(hero, np.array(owned))
        else:
            sc = stat.scores(hero, owned, method if method in WEIGHTS else "once")
        noise = rng.random(sc.shape) * 1e-9  # random tie-break
        s2 = sc + noise
        order = cands[np.argsort(-s2[cands])]
        tset = set(targets)
        rank = next((j for j, c in enumerate(order) if int(c) in tset), len(order))
        neg = np.array([c for c in cands if int(c) not in tset])
        shop = np.concatenate([[targets[0]], rng.choice(neg, size=min(4, len(neg)), replace=False)])
        res[t] = (rank < 1, rank < 3, rank < 10, shop[np.argmax(s2[shop])] == targets[0])
    return res


def ci(diffs):
    d = np.array(diffs)
    n = len(d)
    half = T95[n] * d.std(ddof=1) / math.sqrt(n) if n > 1 else float("nan")
    return d.mean(), d.mean() - half, d.mean() + half


def winrate(rows, gid, seeds, min_done=10, k_nn=15):
    """Predict ten-win rate of unseen boards (done >= min_done) from cards vs hero average."""
    idx = [i for i, r in enumerate(rows) if r["done"] >= min_done]
    out = []
    for seed in seeds:
        rng = np.random.default_rng(seed)
        keys = sorted({gid[i] for i in idx})
        tk = set(rng.permutation(keys)[: max(1, len(keys) // 5)].tolist())
        test = [i for i in idx if gid[i] in tk]
        train = [i for i in idx if gid[i] not in tk]
        rate = {i: rows[i]["tw"] / rows[i]["done"] for i in idx}
        err_avg, err_knn = [], []
        for i in test:
            h = rows[i]["hero"]
            pool = [j for j in train if rows[j]["hero"] == h]
            if not pool:
                continue
            wsum = sum(rows[j]["done"] for j in pool)
            avg = sum(rows[j]["tw"] for j in pool) / wsum
            si = set(rows[i]["items"])
            sims = sorted(
                ((len(si & set(rows[j]["items"])) / len(si | set(rows[j]["items"])), j) for j in pool),
                reverse=True,
            )[:k_nn]
            ws = sum(s for s, _ in sims)
            knn = sum(s * rate[j] for s, j in sims) / ws if ws > 0 else avg
            err_avg.append(abs(rate[i] - avg))
            err_knn.append(abs(rate[i] - knn))
        out.append((len(idx), len(test), np.mean(err_avg), np.mean(err_knn)))
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("builds")
    ap.add_argument("--seeds", type=int, default=5)
    ap.add_argument("--no-model", action="store_true")
    a = ap.parse_args()
    d, rows = load(a.builds)
    n_items = len(d["cards"])
    heroes = sorted(d["heroes"])
    gid = groups(rows)
    print(f"window {d['window']} boards {len(rows)} groups(J>=0.6) {len(set(gid))} "
          f"done {sum(r['done'] for r in rows)} tw {sum(r['tw'] for r in rows)}")
    seeds = list(range(1, a.seeds + 1))
    methods = ["once", "tw", "sqrt", "log"] + ([] if a.no_model else ["model", "mix"])
    metrics = ["top1", "hit3", "hit10", "shop5"]
    for grouped in (False, True):
        acc = {}  # (method, scoring, k) -> list of per-seed values
        for seed in seeds:
            train, test = split(rows, gid, seed, grouped)
            stat = Stat(rows, train, n_items)
            model = None
            if not a.no_model:
                model = Model(n_items, heroes, np.random.default_rng(seed))
                model.fit([(rows[i]["hero"], rows[i]["items"]) for i in train], np.random.default_rng(seed))
            tk = tasks(rows, test, seed)
            ks = np.array([t[1] for t in tk])
            tw = np.array([rows[t[0]]["tw"] for t in tk], dtype=float)
            for m in methods:
                r = score_tasks(rows, stat, model, tk, m)
                for scoring, w in (("once", np.ones(len(tk))), ("tw", tw)):
                    for kk in ("all",) + OWNED:
                        sel = np.ones(len(tk), bool) if kk == "all" else ks == kk
                        acc.setdefault((m, scoring, kk), []).append(
                            (r[sel] * w[sel, None]).sum(0) / w[sel].sum()
                        )
            print(f"  split grouped={grouped} seed={seed} test boards {len(test)} tasks {len(tk)}", flush=True)
        print(f"\n## split {'grouped (Jaccard>=0.6)' if grouped else 'random'}  seeds {len(seeds)}")
        for scoring in ("once", "tw"):
            for kk in ("all",) + OWNED:
                base = np.array(acc[("once", scoring, kk)])
                print(f"scoring={scoring} owned={kk}  baseline " +
                      " ".join(f"{n} {v:.3f}" for n, v in zip(metrics, base.mean(0))))
                for m in methods[1:]:
                    cur = np.array(acc[(m, scoring, kk)])
                    cells = []
                    for j, n in enumerate(metrics):
                        mean, lo, hi = ci(cur[:, j] - base[:, j])
                        tag = "+" if lo > 0 else ("-" if hi < 0 else "=")
                        cells.append(f"{n} {mean*100:+.1f}[{lo*100:+.1f},{hi*100:+.1f}]{tag}")
                    print(f"   {m:5s} " + "  ".join(cells))
    print("\n## ten-win rate (boards with >=10 completed runs, grouped 80/20 split)")
    wr = winrate(rows, gid, seeds)
    for n, nt, ea, ek in wr:
        print(f"  boards {n} test {nt} MAE hero-avg {ea:.4f} kNN {ek:.4f}")
    mean, lo, hi = ci([ek - ea for _, _, ea, ek in wr])
    print(f"  kNN - avg MAE {mean:+.4f} [{lo:+.4f},{hi:+.4f}] (negative = kNN better)")


if __name__ == "__main__":
    main()
