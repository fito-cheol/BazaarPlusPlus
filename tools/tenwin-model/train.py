"""Ten-win item model: train on ten-win builds, compare with TenWinFitAdvisor statistics.

usage: python train.py <builds.json> [--export model.json]
Only numpy, CPU, fixed seed.
"""
import argparse, json, time
import numpy as np

import os
SEED, DIM, EPOCHS, BATCH, LR, L2 = 7, int(os.environ.get("DIM", 32)), int(os.environ.get("EPOCHS", 40)), 256, 0.01, float(os.environ.get("L2", 1e-5))


def load(path):
    d = json.load(open(path, encoding="utf-8"))
    cards = d["cards"]
    builds = []
    for hero, v in d["heroes"].items():
        for b in v["builds"]:
            items = sorted(set(b[0]))
            if len(items) >= 2:
                builds.append((hero, items))
    return d, cards, builds


def split(builds, rng):
    idx = rng.permutation(len(builds))
    n_test = len(builds) // 10
    return [builds[i] for i in idx[n_test:]], [builds[i] for i in idx[:n_test]]


class Model:
    def __init__(self, n_items, heroes, rng):
        self.heroes = {h: i for i, h in enumerate(heroes)}
        s = 0.1
        self.p = {
            "E": rng.normal(0, s, (n_items, DIM)),
            "O": rng.normal(0, s, (n_items, DIM)),
            "H": rng.normal(0, s, (len(heroes), DIM)),
            "b": np.zeros(n_items),
        }

    def context(self, hero, owned):
        h = self.p["H"][self.heroes[hero]]
        return h + (self.p["E"][owned].mean(0) if len(owned) else 0)

    def scores(self, hero, owned):
        return self.p["O"] @ self.context(hero, owned) + self.p["b"]

    def fit(self, train, rng):
        m = {k: np.zeros_like(v) for k, v in self.p.items()}
        v2 = {k: np.zeros_like(v) for k, v in self.p.items()}
        t = 0
        for epoch in range(EPOCHS):
            samples = []
            for hero, items in train:
                for _ in range(3):
                    k = rng.integers(0, len(items))  # 0..n-1 owned
                    perm = rng.permutation(items)
                    samples.append((self.heroes[hero], perm[:k], perm[k:]))
            order = rng.permutation(len(samples))
            total = 0.0
            for start in range(0, len(order), BATCH):
                batch = [samples[i] for i in order[start : start + BATCH]]
                B = len(batch)
                ctx = np.zeros((B, DIM))
                Y = np.zeros((B, self.p["b"].size))
                for r, (h, own, tgt) in enumerate(batch):
                    ctx[r] = self.p["H"][h] + (self.p["E"][own].mean(0) if len(own) else 0)
                    Y[r, tgt] = 1.0 / len(tgt)
                logits = ctx @ self.p["O"].T + self.p["b"]
                logits -= logits.max(1, keepdims=True)
                P = np.exp(logits)
                P /= P.sum(1, keepdims=True)
                total += -(Y * np.log(P + 1e-12)).sum()
                G = (P - Y) / B
                g = {k: np.zeros_like(v) for k, v in self.p.items()}
                g["O"] = G.T @ ctx
                g["b"] = G.sum(0)
                gctx = G @ self.p["O"]
                for r, (h, own, _) in enumerate(batch):
                    g["H"][h] += gctx[r]
                    if len(own):
                        np.add.at(g["E"], own, gctx[r] / len(own))
                t += 1
                for k in self.p:
                    gk = g[k] + L2 * self.p[k]
                    m[k] = 0.9 * m[k] + 0.1 * gk
                    v2[k] = 0.999 * v2[k] + 0.001 * gk * gk
                    self.p[k] -= LR * (m[k] / (1 - 0.9**t)) / (np.sqrt(v2[k] / (1 - 0.999**t)) + 1e-8)
            if epoch % 10 == 9:
                print(f"epoch {epoch+1} loss {total/len(samples):.3f}")


def stat_rank(hero_builds, owned, candidates, minimum=20):
    """Python copy of TenWinFitAdvisor.Rank (returns candidate -> match count)."""
    sample = hero_builds
    if owned:
        allb = [b for b in hero_builds if all(o in b for o in owned)]
        half = (len(owned) + 1) // 2
        halfb = [b for b in hero_builds if sum(o in b for o in owned) >= half]
        if len(allb) >= minimum:
            sample = allb
        elif len(halfb) >= minimum:
            sample = halfb
    return {c: sum(c in b for b in sample) for c in candidates}


def evaluate(model, train, test, rng):
    by_hero = {}
    for hero, items in train:
        by_hero.setdefault(hero, []).append(set(items))
    pool = {h: sorted(set().union(*bs)) for h, bs in by_hero.items()}
    tasks = []
    for hero, items in test:
        for k in (1, 2, 3):
            if len(items) > k:
                perm = list(rng.permutation(items))
                tasks.append((hero, k, [int(x) for x in perm[:k]], [int(x) for x in perm[k:]]))
    res = {}
    for name in ("stat", "model"):
        for hero, k, owned, targets in tasks:
            cands = [c for c in pool[hero] if c not in owned]
            if name == "stat":
                cnt = stat_rank(by_hero[hero], owned, cands)
                # stable tie-break like C# (count desc, then id) is arbitrary; use random to avoid id bias
                order = sorted(cands, key=lambda c: (-cnt[c], rng.random()))
            else:
                s = model.scores(hero, np.array(owned))
                order = sorted(cands, key=lambda c: -s[c])
            tset = set(targets)
            rank = next((i for i, c in enumerate(order) if c in tset), len(order))
            # shop task: one missing item vs 4 random hero items not in build
            neg = [c for c in cands if c not in tset]
            shop = [targets[0]] + list(rng.choice(neg, size=min(4, len(neg)), replace=False))
            if name == "stat":
                cnt2 = stat_rank(by_hero[hero], owned, shop)
                best = max(shop, key=lambda c: (cnt2[c], rng.random()))
            else:
                best = max(shop, key=lambda c: s[c])
            for key in (("all",), (k,)):
                r = res.setdefault((name,) + key, [0, 0, 0, 0, 0])
                r[0] += 1
                r[1] += rank < 1
                r[2] += rank < 3
                r[3] += rank < 10
                r[4] += best == targets[0]
    return res


def export(model, cards, path):
    p = model.p
    out = {
        "version": 1,
        "dim": DIM,
        "heroes": {h: [round(float(x), 4) for x in p["H"][i]] for h, i in model.heroes.items()},
        "items": {
            cards[i]: {
                "e": [round(float(x), 4) for x in p["E"][i]],
                "o": [round(float(x), 4) for x in p["O"][i]],
                "b": round(float(p["b"][i]), 4),
            }
            for i in range(len(cards))
        },
    }
    json.dump(out, open(path, "w", encoding="utf-8"), separators=(",", ":"))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("builds")
    ap.add_argument("--export")
    a = ap.parse_args()
    rng = np.random.default_rng(SEED)
    d, cards, builds = load(a.builds)
    train, test = split(builds, rng)
    print(f"window {d['window']} builds {len(builds)} train {len(train)} test {len(test)} items {len(cards)}")
    model = Model(len(cards), sorted(d["heroes"]), rng)
    t0 = time.time()
    model.fit(train, rng)
    print(f"train {time.time()-t0:.0f}s")
    res = evaluate(model, train, test, np.random.default_rng(SEED + 1))
    print("method owned n top1 hit3 hit10 shop5_top1")
    for key in sorted(res, key=str):
        n, a1, a3, a10, sh = res[key]
        print(key[0], key[1], n, f"{a1/n:.3f} {a3/n:.3f} {a10/n:.3f} {sh/n:.3f}")
    if a.export:
        # final model: retrain on all builds with the same seed
        full = Model(len(cards), sorted(d["heroes"]), np.random.default_rng(SEED))
        full.fit(builds, np.random.default_rng(SEED))
        export(full, cards, a.export)
        print("exported", a.export)


if __name__ == "__main__":
    main()
