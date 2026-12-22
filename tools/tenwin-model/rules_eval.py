"""2G: recommend-or-stay-silent rules on top of the blended score (n40 + 40 p) / 80.

installed rule: Rank basis Nearest, top share >= 10% and >= whole-hero share (rounded percents)
blend rule T,G: top card by blended score; its n40/40 >= T and >= whole-hero share, and blended gap to #2 >= G.
               No owned card known in the hero's boards -> no recommendation.
Shops: rand, near (popularity-matched), two (2 board cards + 3 random), none, nonenear (no answer).

usage: python rules_eval.py <builds.json> --tune 1-10 --test 61-70
"""
import argparse, sys
import numpy as np

sys.path.insert(0, __file__.rsplit("/", 1)[0] if "/" in __file__ else ".")
from weights_eval import groups  # noqa: E402
from realistic_eval import load, ci, parse_seeds  # noqa: E402
from score_eval import seed_setup  # noqa: E402

TS = (0.20, 0.25, 0.30, 0.35, 0.40)
GS = (0.0, 0.01, 0.03, 0.05)
ANSWER = ("rand", "near", "two")
NONE = ("none", "nonenear")


def records(rows, heroes, tasks):
    out = []
    for cond, k, i, owned, targets, s in tasks:
        hero = rows[i]["hero"]
        X = heroes[hero]
        g = np.random.default_rng(s + 23)
        uniq = sorted(set(owned))
        board = set(rows[i]["items"])
        neg = np.array([c for c in X.pool if c not in board and c not in uniq])
        if len(neg) < 25:
            continue
        t0 = targets[0]
        ref = X.df[t0] if X.df[t0] > 0 else 1.0
        near20 = neg[np.argsort(np.abs(np.log(np.maximum(X.df[neg], 0.5) / ref)) + g.random(len(neg)) * 1e-6)[:20]]
        shops = {"rand": np.r_[t0, g.choice(neg, 4, replace=False)],
                 "near": np.r_[t0, g.choice(near20, 4, replace=False)],
                 "none": g.choice(neg, 5, replace=False),
                 "nonenear": g.choice(near20, 5, replace=False)}
        if len(targets) >= 2:
            shops["two"] = np.r_[targets[:2], g.choice(neg, 3, replace=False)]
        truth = set(int(x) for x in targets)
        known = [o for o in uniq if X.df[o] > 0]
        n40, judged = X.nearest(uniq)
        share = n40 / 40
        blend = (n40 + 40 * X.p) / 80
        inst = (n40 if judged else X.df) / (40 if judged else X.n)
        noise = g.random(len(X.p)) * 1e-9
        for kind, shop in shops.items():
            # installed
            iv = inst[shop] + noise[shop]
            ip = shop[np.argmax(iv)]
            ipct, hpct = round(100 * inst[ip]), round(100 * X.p[ip])
            irec = judged and ipct >= 10 and ipct >= hpct
            # blend
            bv = blend[shop] + noise[shop]
            o = np.argsort(-bv)
            bp = shop[o[0]]
            out.append(dict(kind=kind, cond=cond, k=min(k, 4), hero=hero,
                            irec=bool(irec), iok=int(ip) in truth,
                            valid=bool(known), bshare=share[bp], bhero=X.p[bp],
                            bgap=bv[o[0]] - bv[o[1]], bok=int(bp) in truth))
    return out


def brec(r, T, G):
    return r["valid"] and r["bshare"] >= T and r["bshare"] >= r["bhero"] and r["bgap"] >= G


def summary(recs, rule):
    """per kind: (recommend share, accuracy among recommended)."""
    res = {}
    for kind in ANSWER + NONE:
        rs = [r for r in recs if r["kind"] == kind]
        if not rs:
            continue
        if rule == "installed":
            rec = [r["irec"] for r in rs]
            ok = [r["iok"] for r in rs]
        else:
            rec = [brec(r, *rule) for r in rs]
            ok = [r["bok"] for r in rs]
        rec = np.array(rec)
        ok = np.array(ok)
        res[kind] = (rec.mean(), ok[rec].mean() if rec.any() else np.nan)
    return res


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("builds")
    ap.add_argument("--tune", default="1-10")
    ap.add_argument("--test", default="61-70")
    a = ap.parse_args()
    d, rows = load(a.builds)
    n_items = len(d["cards"])
    gid = groups(rows)

    def collect(seeds):
        out = []
        for seed in parse_seeds(seeds):
            _, heroes, tasks = seed_setup(rows, gid, seed, n_items)
            out.append(records(rows, heroes, tasks))
            print(f"seed {seed} done", flush=True)
        return out

    tune = collect(a.tune)
    pooled = [r for g in tune for r in g]
    base = summary(pooled, "installed")
    print(f"\n## tune seeds {a.tune} pooled: share recommended / accuracy")
    hdr = " | ".join(ANSWER) + " | wrong in " + " / ".join(NONE)

    def row(name, s):
        return f"{name:22s} " + " | ".join(f"{s[k][0]:.1%}/{s[k][1]:.1%}" for k in ANSWER) + \
            " | " + " / ".join(f"{s[k][0]:.1%}" for k in NONE)
    print("rule | " + hdr)
    print(row("installed", base))
    best, best_key = None, None
    for T in TS:
        for G in GS:
            s = summary(pooled, (T, G))
            ok = all(s[k][0] <= base[k][0] for k in NONE)
            print(row(f"T{T:.2f} G{G:.2f}{' ok' if ok else ''}", s))
            if ok:
                score = np.mean([s[k][0] for k in ANSWER])
                acc = np.mean([s[k][1] for k in ANSWER])
                key = (score, acc)
                if best is None or key > best_key:
                    best, best_key = (T, G), key
    # prefer the single-condition 30% rule when it is within 1%p share and 1%p accuracy of the best
    single = summary(pooled, (0.30, 0.0))
    if all(single[k][0] <= base[k][0] for k in NONE) and best is not None:
        if np.mean([single[k][0] for k in ANSWER]) >= best_key[0] - 0.01 and \
                np.mean([single[k][1] for k in ANSWER]) >= best_key[1] - 0.01:
            best = (0.30, 0.0)
    print(f"\nchosen rule: n40/40 >= {best[0]:.2f}, >= hero share, gap >= {best[1]:.2f}", flush=True)

    test = collect(a.test)
    print(f"\n## test seeds {a.test}: chosen rule vs installed (mean over seeds; diff %p [95%])")
    for kind in ANSWER + NONE:
        si = [summary(g, "installed")[kind] for g in test]
        sb = [summary(g, best)[kind] for g in test]
        dc = ci([b[0] - i[0] for b, i in zip(sb, si)])
        line = (f"{kind:9s} installed {np.mean([x[0] for x in si]):.1%}/{np.nanmean([x[1] for x in si]):.1%}  "
                f"chosen {np.mean([x[0] for x in sb]):.1%}/{np.nanmean([x[1] for x in sb]):.1%}  "
                f"share {dc[0]*100:+.1f}[{dc[1]*100:+.1f},{dc[2]*100:+.1f}]")
        if kind in ANSWER:
            pairs = [(b[1] - i[1]) for b, i in zip(sb, si) if not (np.isnan(b[1]) or np.isnan(i[1]))]
            da = ci(pairs)
            line += f"  accuracy {da[0]*100:+.1f}[{da[1]*100:+.1f},{da[2]*100:+.1f}]"
        print(line)

    def split_by(field, values):
        print(f"\n## test seeds by {field}: share/accuracy (installed -> chosen); wrong in none / nonenear")
        for v in values:
            sub = [[r for r in g if r[field] == v] for g in test]
            si = summary([r for g in sub for r in g], "installed")
            sb = summary([r for g in sub for r in g], best)
            n = np.mean([len([r for r in g if r["kind"] == "rand"]) for g in sub])
            cells = [f"{k} {si[k][0]:.0%}/{si[k][1]:.0%} -> {sb[k][0]:.0%}/{sb[k][1]:.0%}" for k in ANSWER]
            cells.append("wrong " + " / ".join(f"{si[k][0]:.1%} -> {sb[k][0]:.1%}" for k in NONE))
            print(f"{str(v):11s} (rand tasks/seed {n:.0f}) " + "  ".join(cells))
    split_by("k", [1, 2, 3, 4])
    split_by("hero", sorted({r["hero"] for g in test for r in g}))
    split_by("cond", ["clean", "mixed", "bronze"])


if __name__ == "__main__":
    main()
