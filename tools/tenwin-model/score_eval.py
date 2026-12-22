"""2F: training-free shop scores vs installed, with random and popularity-matched wrong cards.

Shops (one board card = answer unless "none"):
  rand      answer + 4 random hero cards not on the board
  near      answer + 4 of the 20 hero cards whose board count is closest to the answer's (popularity-matched)
  none      5 random hero cards not on the board (no answer)
  nonenear  5 popularity-matched cards not on the board (no answer)
Scores per card c (n40 = boards among the 40 nearest that hold c, p = c's whole-hero share):
  installed  TenWinFitAdvisor.Rank (nearest 40, whole hero when median shared < 2)
  nofb       n40 always
  pop        p
  blendA     (n40 + A p) / (40 + A)
  liftd      n40/40 - p          liftr  (n40 + 1) / (40 p + 1)
  mix        model for >= 3 unique owned, installed below (only with --model)

usage: python score_eval.py <builds.json> --seeds 1-10 [--model] [--stop blend20]
"""
import argparse, math, sys
import numpy as np

sys.path.insert(0, __file__.rsplit("/", 1)[0] if "/" in __file__ else ".")
from train import Model  # noqa: E402
from weights_eval import groups, split  # noqa: E402
from realistic_eval import load, make_tasks, ci, parse_seeds, BRONZE_TOP  # noqa: E402

BLENDS = (5, 10, 20, 40, 80)
COVERS = (0.2, 0.3, 0.4, 0.5, 0.6)


class H:
    def __init__(self, boards, n_items):
        self.n = len(boards)
        self.M = np.zeros((self.n, n_items))
        for k, items in enumerate(boards):
            self.M[k, items] = 1
        self.df = self.M.sum(0)
        self.p = self.df / self.n
        self.pool = np.flatnonzero(self.df)
        self.idf = np.where(self.df > 0, np.log(self.n / np.maximum(self.df, 1)), 0.0)

    def nearest(self, owned):
        sc = self.M[:, owned] @ self.idf[owned]
        order = np.lexsort((np.arange(self.n), -sc))[:40]
        shared = np.sort(self.M[order][:, owned].sum(1))
        judged = (shared[(len(shared) - 1) // 2] + shared[len(shared) // 2]) / 2 >= 2
        return self.M[order].sum(0), judged


def seed_setup(rows, gid, seed, n_items):
    train, test = split(rows, gid, seed, grouped=True)
    by_hero, bronze, used = {}, {}, {}
    for j in train:
        r = rows[j]
        by_hero.setdefault(r["hero"], []).append(r["items"])
        u = used.setdefault(r["hero"], {})
        for c in r["items"]:
            u[c] = u.get(c, 0) + 1
        bronze.setdefault(r["hero"], set()).update(r["bronze"])
    bronze_by = {h: np.array(sorted(bronze.get(h, set()), key=lambda c: -used[h][c])[:BRONZE_TOP]) for h in by_hero}
    pool_by = {h: np.array(sorted(used[h])) for h in by_hero}
    return train, {h: H(b, n_items) for h, b in by_hero.items()}, make_tasks(rows, test, seed, bronze_by, pool_by)


def run_seed(rows, heroes, model, tasks, methods):
    """Rows: dict per (task, shop) with per-method pick-correct, margin, and pick's n40/40 and p."""
    recs = []
    for cond, k, i, owned, targets, s in tasks:
        hero = rows[i]["hero"]
        X = heroes[hero]
        g = np.random.default_rng(s + 11)
        uniq = sorted(set(owned))
        board = set(rows[i]["items"])
        neg = np.array([c for c in X.pool if c not in board and c not in uniq])
        t0 = targets[0]
        if len(neg) < 25:
            continue
        ref = X.df[t0] if X.df[t0] > 0 else 1.0  # an unseen answer still gets popularity-matched wrong cards
        near20 = neg[np.argsort(np.abs(np.log(np.maximum(X.df[neg], 0.5) / ref)) + g.random(len(neg)) * 1e-6)[:20]]
        shops = {
            "rand": np.r_[t0, g.choice(neg, 4, replace=False)],
            "near": np.r_[t0, g.choice(near20, 4, replace=False)],
            "none": g.choice(neg, 5, replace=False),
            "nonenear": g.choice(near20, 5, replace=False),
        }
        n40, judged = X.nearest(uniq)
        hero_counts = X.df
        sc = {
            "installed": n40 if judged else hero_counts,
            "nofb": n40,
            "pop": X.p,
            "liftd": n40 / 40 - X.p,
            "liftr": (n40 + 1) / (40 * X.p + 1),
        }
        for a in BLENDS:
            sc[f"blend{a}"] = (n40 + a * X.p) / (40 + a)
        if "mix" in methods:
            sc["mix"] = model.scores(hero, np.array(uniq)) if len(uniq) >= 3 else sc["installed"]
        noise = g.random(len(X.p)) * 1e-9
        for kind, shop in shops.items():
            rec = dict(cond=cond, k=k, hero=hero, kind=kind, judged=judged)
            for m in methods:
                v = sc[m][shop] + noise[shop]
                o = np.argsort(-v)
                pick = shop[o[0]]
                rec[m] = pick == t0 and kind in ("rand", "near")
                rec[m + "_gap"] = v[o[0]] - v[o[1]]
                rec[m + "_fit"] = n40[pick] / 40 > X.p[pick]  # pick is above its whole-hero share among similar builds
            recs.append(rec)
    return recs


def acc(recs, m, kind, cond=None, k=None):
    rs = [r for r in recs if r["kind"] == kind and (cond is None or r["cond"] == cond) and (k is None or r["k"] == k)]
    return np.mean([r[m] for r in rs]) if rs else np.nan


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("builds")
    ap.add_argument("--seeds", default="1-10")
    ap.add_argument("--model", action="store_true")
    ap.add_argument("--stop", help="method whose gap sets the stop rule (thresholds from --stop-seeds)")
    ap.add_argument("--stop-seeds", default="1-10")
    a = ap.parse_args()
    d, rows = load(a.builds)
    n_items, names = len(d["cards"]), sorted(d["heroes"])
    gid = groups(rows)
    methods = ["installed", "nofb", "pop", "liftd", "liftr"] + [f"blend{x}" for x in BLENDS] + (["mix"] if a.model else [])
    thr = {}
    if a.stop:
        pooled = []
        for seed in parse_seeds(a.stop_seeds):
            _, heroes, tasks = seed_setup(rows, gid, seed, n_items)
            pooled += [r for r in run_seed(rows, heroes, None, tasks, [a.stop]) if r["kind"] in ("rand", "near")]
        g = np.array([r[a.stop + "_gap"] for r in pooled])
        thr = {c: np.quantile(g, 1 - c) for c in COVERS}
        print(f"stop thresholds on seeds {a.stop_seeds} ({a.stop} gap): " + "  ".join(f"{c:.0%}>={t:.4f}" for c, t in thr.items()), flush=True)
    per_seed = []
    for seed in parse_seeds(a.seeds):
        train, heroes, tasks = seed_setup(rows, gid, seed, n_items)
        model = None
        if a.model:
            model = Model(n_items, names, np.random.default_rng(seed))
            model.fit([(rows[j]["hero"], rows[j]["items"]) for j in train], np.random.default_rng(seed))
        per_seed.append(run_seed(rows, heroes, model, tasks, methods))
        print(f"seed {seed} done", flush=True)
    groups_ = [(c, None) for c in ("clean", "mixed", "bronze")] + [("clean", k) for k in (1, 2, 3, 4)]
    for kind in ("rand", "near"):
        print(f"\n## shop {kind}: accuracy (installed) and difference vs installed, %p [95%] over {len(per_seed)} seeds")
        for cond, k in groups_:
            base = np.array([acc(g, "installed", kind, cond, k) for g in per_seed])
            cells = []
            for m in methods[1:]:
                cur = np.array([acc(g, m, kind, cond, k) for g in per_seed])
                mean, lo, hi = ci(cur - base)
                cells.append(f"{m} {mean*100:+.1f}[{lo*100:+.1f},{hi*100:+.1f}]{'+' if lo > 0 else ('-' if hi < 0 else '=')}")
            print(f"{cond} owned={k or 'all'} installed {np.nanmean(base):.1%} | " + "  ".join(cells))
        # judged / not judged split for installed
        for jflag in (True, False):
            sub = [[r for r in g if r["judged"] == jflag] for g in per_seed]
            print(f"  {'judged' if jflag else 'not judged'} share {np.mean([len([r for r in g if r['kind']==kind]) for g in sub]) / np.mean([len([r for r in g if r['kind']==kind]) for g in per_seed]):.0%}: "
                  + "  ".join(f"{m} {np.nanmean([acc(g, m, kind) for g in sub]):.1%}" for m in methods))
    if a.stop:
        m = a.stop
        print(f"\n## stop rule on {m} gap (thresholds from seeds {a.stop_seeds}), test seeds {a.seeds}")
        print("shop | cover target | share recommended | accuracy | of those: fit-build share / acc | popular share / acc")
        for kind in ("rand", "near"):
            for c in COVERS:
                cov, ac, fs, fa, pa = [], [], [], [], []
                for g in per_seed:
                    rs = [r for r in g if r["kind"] == kind]
                    keep = [r for r in rs if r[m + "_gap"] >= thr[c]]
                    cov.append(len(keep) / len(rs))
                    ac.append(np.mean([r[m] for r in keep]) if keep else np.nan)
                    fit = [r for r in keep if r[m + "_fit"]]
                    popr = [r for r in keep if not r[m + "_fit"]]
                    fs.append(len(fit) / max(1, len(keep)))
                    fa.append(np.mean([r[m] for r in fit]) if fit else np.nan)
                    pa.append(np.mean([r[m] for r in popr]) if popr else np.nan)
                print(f"{kind} | {c:.0%} | {np.mean(cov):.0%} | {np.nanmean(ac):.1%} | {np.mean(fs):.0%} / {np.nanmean(fa):.1%} | {1-np.mean(fs):.0%} / {np.nanmean(pa):.1%}")
        for kind in ("none", "nonenear"):
            line = []
            for c in COVERS:
                line.append(f"{c:.0%}: {np.mean([np.mean([r[m + '_gap'] >= thr[c] for r in g if r['kind'] == kind]) for g in per_seed]):.1%}")
            inst_rule = np.mean([np.mean([r['judged'] for r in g if r['kind'] == kind]) for g in per_seed])
            print(f"no-answer shop {kind}: recommended anyway " + "  ".join(line) + f"   (installed 'judged' share {inst_rule:.1%})")


if __name__ == "__main__":
    main()
