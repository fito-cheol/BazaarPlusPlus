"""가상 판 결과(local/play/*.jsonl)로 에이전트별 평균 승수와 95% 구간 그림(SVG)을 만든다.

사용: python -I report/chart.py <split> <출력.svg> <에이전트...>
구간은 Scoring.cs와 같은 방식(같은 시드 교집합, 부트스트랩 10,000회, 고정 시드)이다.
"""
import glob
import json
import os
import random
import sys

LABELS = {"ai": "AI(앞을 내다봄)", "tenwin": "10승 적합도만", "random": "무작위 합법 선택"}
COLORS = {"ai": "#2b6cb0", "tenwin": "#dd8a2c", "random": "#8a8f98"}


def load(root, split, agent):
    rows = {}
    for path in glob.glob(os.path.join(root, "local", "play", f"{agent}-{split}-*.jsonl")):
        with open(path, encoding="utf-8") as f:
            for line in f:
                r = json.loads(line)
                if r["Agent"] == agent:
                    rows[r["Seed"]] = r["Victories"]
    return rows


def ci(values, rng):
    n = len(values)
    means = sorted(sum(values[rng.randrange(n)] for _ in range(n)) / n for _ in range(10000))
    return means[249], means[9749]


def main():
    split, out, agents = sys.argv[1], sys.argv[2], sys.argv[3:]
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    data = {a: load(root, split, a) for a in agents}
    seeds = set.intersection(*(set(d) for d in data.values()))
    rng = random.Random(20261222)
    stats = []
    for a in agents:
        v = [data[a][s] for s in sorted(seeds)]
        lo, hi = ci(v, rng)
        stats.append((a, sum(v) / len(v), lo, hi))

    w, row, left, top = 760, 64, 190, 70
    h = top + row * len(stats) + 70
    xmax = max(3.0, max(s[3] for s in stats) * 1.15)
    x = lambda v: left + (w - left - 40) * v / xmax
    p = [f'<svg xmlns="http://www.w3.org/2000/svg" width="{w}" height="{h}" viewBox="0 0 {w} {h}" font-family="Malgun Gothic, sans-serif">',
         f'<rect width="{w}" height="{h}" fill="#fff"/>',
         f'<text x="20" y="32" font-size="18" font-weight="bold">가상 판 평균 승수 ({split}, 같은 시드 {len(seeds)}판)</text>',
         f'<text x="20" y="54" font-size="14" fill="#555">막대 = 평균, 검은 선 = 95% 구간. 10승이면 판 승리.</text>']
    for i, (a, m, lo, hi) in enumerate(stats):
        y = top + i * row + 10
        c = COLORS.get(a, "#444")
        p.append(f'<text x="{left - 12}" y="{y + 24}" font-size="15" text-anchor="end">{LABELS.get(a, a)}</text>')
        p.append(f'<rect x="{left}" y="{y + 6}" width="{x(m) - left:.1f}" height="28" fill="{c}" opacity="0.85"/>')
        p.append(f'<line x1="{x(lo):.1f}" x2="{x(hi):.1f}" y1="{y + 20}" y2="{y + 20}" stroke="#111" stroke-width="2"/>')
        for e in (lo, hi):
            p.append(f'<line x1="{x(e):.1f}" x2="{x(e):.1f}" y1="{y + 12}" y2="{y + 28}" stroke="#111" stroke-width="2"/>')
        p.append(f'<text x="{x(hi) + 8:.1f}" y="{y + 25}" font-size="14">{m:.2f} ({lo:.2f}~{hi:.2f})</text>')
    base = top + row * len(stats) + 16
    p.append(f'<line x1="{left}" x2="{w - 40}" y1="{base}" y2="{base}" stroke="#999"/>')
    t = 0
    while t <= xmax:
        p.append(f'<line x1="{x(t):.1f}" x2="{x(t):.1f}" y1="{base}" y2="{base + 5}" stroke="#999"/>')
        p.append(f'<text x="{x(t):.1f}" y="{base + 22}" font-size="13" text-anchor="middle" fill="#555">{t}승</text>')
        t += 1
    p.append("</svg>")
    with open(out, "w", encoding="utf-8") as f:
        f.write("\n".join(p))
    for a, m, lo, hi in stats:
        print(f"{a}: {m:.2f} ({lo:.2f}~{hi:.2f})")


main()
