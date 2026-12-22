"""2D: shop-pick comparison under game-like conditions.

Methods (all per hero, built from the training boards):
  installed  TenWinFitAdvisor.Rank as shipped (40 nearest boards, rare shared cards weigh more,
             median shared < 2 -> whole hero = "판단 불가")
  nofb       installed without the whole-hero fallback (diagnosis for 2 owned cards)
  model      embedding model from train.py (needs training)
  pmi        sum over owned cards of log co-occurrence ratio (no training)
  ease       closed-form item-item linear model (EASE), per hero (no training loop)
  mix-*      installed for < 3 unique owned cards, the named method for >= 3

usage: python realistic_eval.py <builds.json> --seeds 1-5 [--pmi-alpha 1] [--ease-lambda 50]
"""
import argparse, json, math, sys, time
import numpy as np

sys.path.insert(0, __file__.rsplit("/", 1)[0] if "/" in __file__ else ".")
from train import Model  # noqa: E402
from weights_eval import groups, split  # noqa: E402

T95 = {2: 12.71, 3: 4.30, 4: 3.18, 5: 2.78, 6: 2.57, 7: 2.45, 8: 2.36, 9: 2.31, 10: 2.26}
NEAREST, MIN_MEDIAN = 40, 2.0
BRONZE_TOP = 15  # a hero's "early Bronze" cards: the 15 most used cards seen at Bronze on a final board


def load(path):
    d = json.load(open(path, encoding="utf-8"))
    rows = []
    for hero, v in d["heroes"].items():
        for b in v["builds"]:
            items = sorted(set(b[0]))
            bronze = sorted({l[0] for l in b[1] if l[2] == 1})
            if len(items) >= 2:
                rows.append(dict(hero=hero, items=items, bronze=bronze, tw=b[2][1]))
    return d, rows


class Hero:
    def __init__(self, boards, n_items, alpha, lam):
        self.n = len(boards)
        M = np.zeros((self.n, n_items), dtype=np.float64)
        for k, items in enumerate(boards):
            M[k, items] = 1
        self.M = M
        self.df = M.sum(0)
        self.pool = np.flatnonzero(self.df)
        self.idf = np.where(self.df > 0, np.log(self.n / np.maximum(self.df, 1)), 0.0)
        # pmi: log((n_oc + a) * N / ((n_o + a) (n_c + a)))
        Mp = M[:, self.pool]
        C = Mp.T @ Mp
        dfp = self.df[self.pool]
        # shrunk lift: log((n_oc + a) / (expected n_oc + a)); a pair never seen with a rare card stays near 0
        expected = np.outer(dfp, dfp) / self.n
        self.pmi = np.log((C + alpha) / (expected + alpha))
        # naive Bayes with back-off to P(o): table[o, c] = log((n_oc + a P(o)) / (n_c + a))
        self.nb = np.log((C + alpha * (dfp / self.n)[:, None]) / (dfp + alpha)[None, :])
        self.nb_prior = np.log((dfp + alpha) / self.n)
        self.pos = -np.ones(n_items, dtype=int)
        self.pos[self.pool] = np.arange(len(self.pool))
        # EASE: B = I - P / diag(P), P = (X'X + lam I)^-1, diag(B) = 0
        t = time.perf_counter()
        P = np.linalg.inv(C + lam * np.eye(len(self.pool)))
        B = -P / np.diag(P)
        np.fill_diagonal(B, 0.0)
        self.B = B
        self.ease_seconds = time.perf_counter() - t
        # EASE on cards seen in >= 2 boards only (cheaper inverse for C#); other cards score 0
        keep = np.flatnonzero(dfp >= 2)
        t = time.perf_counter()
        P2 = np.linalg.inv(C[np.ix_(keep, keep)] + lam * np.eye(len(keep)))
        B2 = -P2 / np.diag(P2)
        np.fill_diagonal(B2, 0.0)
        self.B2 = np.zeros_like(B)
        self.B2[np.ix_(keep, keep)] = B2
        self.ease2_seconds = time.perf_counter() - t

    def installed(self, owned, fallback=True):
        """Return (scores over all items, judged) like TenWinFitAdvisor.Rank."""
        sample = np.ones(self.n, bool)
        judged = False
        if owned and self.n > NEAREST:
            score = self.M[:, owned] @ self.idf[owned]
            order = np.lexsort((np.arange(self.n), -score))[:NEAREST]
            shared = np.sort(self.M[order][:, owned].sum(1))
            median = (shared[(len(shared) - 1) // 2] + shared[len(shared) // 2]) / 2
            if median >= MIN_MEDIAN or not fallback:
                sample = np.zeros(self.n, bool)
                sample[order] = True
                judged = median >= MIN_MEDIAN
        return self.M[sample].sum(0), judged

    def _pooled(self, owned, table):
        idx = [self.pos[o] for o in owned if self.pos[o] >= 0]
        out = np.full(self.M.shape[1], -1e9)
        if idx:
            out[self.pool] = table[idx].sum(0)
        else:
            out[self.pool] = 0
        return out

    def old(self, owned, minimum=20):
        M = self.M
        mask = np.ones(self.n, bool)
        if owned:
            c = M[:, owned].sum(1)
            allm, halfm = c == len(owned), c >= (len(owned) + 1) // 2
            if allm.sum() >= minimum:
                mask = allm
            elif halfm.sum() >= minimum:
                mask = halfm
        return M[mask].sum(0)

    def nb_scores(self, owned):
        out = self._pooled(owned, self.nb)
        out[self.pool] += self.nb_prior
        return out

    def pmi_scores(self, owned):
        return self._pooled(owned, self.pmi)

    def ease2_scores(self, owned):
        return self._pooled(owned, self.B2)

    def ease_scores(self, owned):
        return self._pooled(owned, self.B)


def make_tasks(rows, test, seed, bronze_by_hero, pool_by_hero):
    """clean: k true cards owned. mixed: k in 3..6 owned, r of them foreign; bronze: one foreign is early Bronze."""
    rng = np.random.default_rng(seed + 2000)
    out = []
    for i in test:
        r_ = rows[i]
        items = r_["items"]
        hero = r_["hero"]
        foreign_pool = np.setdiff1d(pool_by_hero[hero], items)
        bronze_pool = np.setdiff1d(bronze_by_hero[hero], items)
        for k in (1, 2, 3, 4):
            if len(items) > k:
                perm = [int(x) for x in rng.permutation(items)]
                out.append(("clean", k, i, perm[:k], perm[k:], int(rng.integers(1 << 30))))
        for cond in ("mixed", "bronze"):
            k = int(rng.integers(3, 7))
            r = int(rng.integers(1, 4))
            true_n = k - r
            if true_n < 1 or len(items) <= true_n or len(foreign_pool) < r:
                continue
            if cond == "bronze" and len(bronze_pool) == 0:
                continue
            perm = [int(x) for x in rng.permutation(items)]
            foreign = [int(x) for x in rng.choice(foreign_pool, size=r, replace=False)]
            if cond == "bronze":
                b = int(rng.choice(bronze_pool))
                foreign = [b] + [f for f in foreign if f != b][: r - 1]
            out.append((cond, k, i, perm[:true_n] + foreign, perm[true_n:], int(rng.integers(1 << 30))))
    return out


def evaluate(rows, heroes, model, tasks, methods):
    """Per method: array (tasks, 6) = top1, hit3, hit10, shop5, confidence(margin), judged."""
    res = {m: np.zeros((len(tasks), 6)) for m in methods}
    for t, (cond, k, i, owned, targets, s) in enumerate(tasks):
        hero = rows[i]["hero"]
        H = heroes[hero]
        rng = np.random.default_rng(s)
        uniq = sorted(set(owned))
        cands = np.setdiff1d(H.pool, uniq)
        tset = set(targets)
        neg = np.array([c for c in cands if int(c) not in tset])
        shop = np.concatenate([[targets[0]], rng.choice(neg, size=min(4, len(neg)), replace=False)])
        noise = rng.random(H.M.shape[1]) * 1e-9
        inst, judged = H.installed(uniq)
        cache = {"installed": inst}
        for m in methods:
            base = m[4:] if m.startswith("mix-") else m
            if m.startswith("mix-") and len(uniq) < 3:
                base = "installed"
            if base not in cache:
                if base == "old":
                    cache[base] = H.old(uniq)
                elif base == "nb":
                    cache[base] = H.nb_scores(uniq)
                elif base == "nofb":
                    cache[base] = H.installed(uniq, fallback=False)[0]
                elif base == "model":
                    cache[base] = model.scores(hero, np.array(uniq))
                elif base == "pmi":
                    cache[base] = H.pmi_scores(uniq)
                elif base == "ease2":
                    cache[base] = H.ease2_scores(uniq)
                elif base == "ease":
                    cache[base] = H.ease_scores(uniq)
            sc = cache[base] + noise
            order = cands[np.argsort(-sc[cands])]
            rank = next((j for j, c in enumerate(order) if int(c) in tset), len(order))
            ss = np.sort(sc[shop])[::-1]
            margin = ss[0] - ss[1]
            if base in ("installed", "old", "nofb"):
                margin = margin / max(1.0, cache[base].max())  # share of the sample
            res[m][t] = (rank < 1, rank < 3, rank < 10, shop[np.argmax(sc[shop])] == targets[0], margin,
                         judged if base == "installed" else 1)
    return res


def ci(d):
    d = np.asarray(d, float)
    n = len(d)
    half = T95[n] * d.std(ddof=1) / math.sqrt(n)
    return d.mean(), d.mean() - half, d.mean() + half


def parse_seeds(s):
    a, b = s.split("-")
    return list(range(int(a), int(b) + 1))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("builds")
    ap.add_argument("--seeds", default="1-5")
    ap.add_argument("--pmi-alpha", type=float, nargs="+", default=[1.0])
    ap.add_argument("--ease-lambda", type=float, nargs="+", default=[50.0])
    ap.add_argument("--no-model", action="store_true")
    a = ap.parse_args()
    d, rows = load(a.builds)
    n_items = len(d["cards"])
    names = sorted(d["heroes"])
    gid = groups(rows)
    seeds = parse_seeds(a.seeds)
    print(f"window {d['window']} boards {len(rows)} seeds {seeds} pmi-alpha {a.pmi_alpha} ease-lambda {a.ease_lambda}")
    cfgs = [(al, la) for al in a.pmi_alpha for la in a.ease_lambda]
    methods = ["installed", "old", "nofb", "pmi", "nb", "ease", "ease2", "mix-pmi", "mix-nb", "mix-ease", "mix-ease2"]
    if not a.no_model:
        methods[2:2] = ["model", "mix-model"]
    acc = {}  # (cfg, method, cond, k|all, metric) -> per-seed list
    for seed in seeds:
        train, test = split(rows, gid, seed, grouped=True)
        by_hero, bronze_count, used = {}, {}, {}
        for j in train:
            r = rows[j]
            by_hero.setdefault(r["hero"], []).append(r["items"])
            for c in r["items"]:
                used.setdefault(r["hero"], {}).setdefault(c, 0)
                used[r["hero"]][c] += 1
            for c in r["bronze"]:
                bronze_count.setdefault(r["hero"], set()).add(c)
        bronze_by_hero = {h: np.array(sorted(bronze_count.get(h, set()), key=lambda c: -used[h][c])[:BRONZE_TOP])
                          for h in by_hero}
        pool_by_hero = {h: np.array(sorted(used[h])) for h in by_hero}
        model = None
        if not a.no_model:
            model = Model(n_items, names, np.random.default_rng(seed))
            model.fit([(rows[j]["hero"], rows[j]["items"]) for j in train], np.random.default_rng(seed))
        tasks = make_tasks(rows, test, seed, bronze_by_hero, pool_by_hero)
        for cfg in cfgs:
            heroes = {h: Hero(b, n_items, cfg[0], cfg[1]) for h, b in by_hero.items()}
            res = evaluate(rows, heroes, model, tasks, methods)
            conds = np.array([t[0] for t in tasks])
            ks = np.array([t[1] for t in tasks])
            judged = res["installed"][:, 5] == 1
            for m in methods:
                r = res[m]
                for cond in ("clean", "mixed", "bronze"):
                    for kk in ("all", 1, 2, 3, 4, 5, 6):
                        sel = (conds == cond) & ((ks == kk) if kk != "all" else True)
                        if sel.sum() == 0:
                            continue
                        for j, met in enumerate(("top1", "hit3", "hit10", "shop5")):
                            acc.setdefault((cfg, m, cond, kk, met), []).append(r[sel, j].mean())
                        # judged-only (installed not "판단 불가")
                        sj = sel & judged
                        acc.setdefault((cfg, m, cond, kk, "shop5_judged"), []).append(r[sj, 3].mean() if sj.any() else np.nan)
                        # same coverage: keep this method's most confident tasks, as many as installed judged
                        cov = judged[sel].mean()
                        conf = r[sel, 4]
                        keep = max(1, int(round(cov * sel.sum())))
                        top = np.argsort(-conf, kind="stable")[:keep]
                        val = r[sel, 3][top].mean()
                        acc.setdefault((cfg, m, cond, kk, "shop5_samecov"), []).append(val)
                        acc.setdefault((cfg, m, cond, kk, "coverage"), []).append(cov)
            secs = max(H.ease_seconds for H in heroes.values())
            print(f"  seed {seed} cfg {cfg} tasks {len(tasks)} judged {judged.mean():.3f} ease-inverse max {secs:.2f}s", flush=True)
    for cfg in cfgs:
        print(f"\n## cfg pmi-alpha={cfg[0]} ease-lambda={cfg[1]}  (diff vs installed, %p [95%])")
        for cond in ("clean", "mixed", "bronze"):
            for kk in ("all", 1, 2, 3, 4, 5, 6):
                key = (cfg, "installed", cond, kk, "shop5")
                if key not in acc:
                    continue
                base = {met: np.array(acc[(cfg, "installed", cond, kk, met)]) for met in
                        ("top1", "hit10", "shop5", "shop5_judged", "shop5_samecov", "coverage")}
                print(f"{cond:6s} owned={kk}: installed top1 {base['top1'].mean():.3f} hit10 {base['hit10'].mean():.3f} "
                      f"shop5 {base['shop5'].mean():.3f} judged {base['coverage'].mean():.2f} shop5|judged {np.nanmean(base['shop5_judged']):.3f} "
                      f"shop5|own-margin {np.nanmean(base['shop5_samecov']):.3f}")
                for m in methods[1:]:
                    cells = []
                    for met in ("top1", "hit10", "shop5", "shop5_samecov", "vs_judged"):
                        src = "shop5_samecov" if met == "vs_judged" else met
                        ref = base["shop5_judged"] if met == "vs_judged" else base[met]
                        cur = np.array(acc[(cfg, m, cond, kk, src)])
                        mean, lo, hi = ci(cur - ref)
                        tag = "+" if lo > 0 else ("-" if hi < 0 else "=")
                        cells.append(f"{met} {mean*100:+.1f}[{lo*100:+.1f},{hi*100:+.1f}]{tag}")
                    print(f"   {m:9s} " + "  ".join(cells))


if __name__ == "__main__":
    main()
