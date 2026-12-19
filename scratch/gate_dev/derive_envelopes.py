#!/usr/bin/env python3
"""Derive swing-envelope candidate statistics from the UV2 physics bench logs.

READ-ONLY over ~/Bots/UmaViewer2/research (source of truth, never edited).
Emits per-class distributional statistics of the SAME quantity the physics
gate measures: per-chain temporal std-dev of the solved local offset
(bench analogue: tip_rel vector of each 'spring step' log line), reduced to
a 3-D RMS amplitude sqrt(var_x+var_y+var_z) per chain over its settled
window (first 3 s excluded as settle, matching the gate's 2 s rule with
headroom).

Also reproduces the documented anchor numbers as an extraction validation:
  - hair tip_rel.y median ~ -0.080 m      (overnight_physics_20261012.md L10)
  - hair live maxdelta 8-17 deg           (same, L11)
  - tail sweeps +-0.4 m                   (same, L12)
  - bust 4-12 deg active follow           (same, L12)
  - skirt tip_rel.y ~ -0.169              (same, L68)
If this script's parsed medians land near those anchors, the parser reads
the logs correctly and every bound downstream inherits that validation.

Usage: derive_envelopes.py [--json-out PATH]
Prints a human summary; with --json-out writes machine-readable candidates.
"""
import argparse
import json
import math
import os
import re
import sys
from collections import defaultdict

RESEARCH_DIR = os.path.expanduser("~/Bots/UmaViewer2/research")
LOG_GLOB = [
    "physics_bench_evidence_20261011.log",
    "physics_bench_full_20261011.log",
    "physics_bench_tail_20261011.log",
    "physics_bench_hipmove_20261012.log",
    "physics_bench_solver_rewrite_20261012.log",
    "physics_bench_60hz_accumulator_20261012.log",
    "physics_bench_cadence_probe_20261012.log",
]

LINE_RE = re.compile(
    r"\[\s*([\d.]+)s\]\s+spring step: part (\w+) chain '([^']+)' bones (\d+) "
    r"maxdelta ([\d.]+)deg tip_rel \(([-\d.]+),([-\d.]+),([-\d.]+)\) len ([\d.]+)"
)

SETTLE_S = 3.0          # bench settle exclusion (gate uses 2.0 s)
MIN_SPAN_S = 1.0        # chain window must span at least this to count
MIN_SAMPLES = 20


def classify(tag):
    t = tag.lower()
    if "skirt" in t:
        return "skirt"
    if "hair" in t:
        return "hair"
    if "tail" in t:
        return "tail"
    if "bust" in t:
        return "bust"
    for tok in ("mantle", "jacket", "ribbon", "ear", "acc"):
        if tok in t:
            return tok
    return "other"


def pct(sorted_vals, q):
    if not sorted_vals:
        return None
    i = min(len(sorted_vals) - 1, max(0, int(round(q * (len(sorted_vals) - 1)))))
    return sorted_vals[i]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--json-out", default=None)
    args = ap.parse_args()

    # per (log, tag): list of (t, tx, ty, tz, maxdelta_deg, len)
    series = defaultdict(list)
    log_files = []
    for name in LOG_GLOB:
        path = os.path.join(RESEARCH_DIR, name)
        if not os.path.exists(path):
            print(f"WARNING missing log {path}", file=sys.stderr)
            continue
        log_files.append(name)
        with open(path, errors="replace") as fh:
            for line in fh:
                m = LINE_RE.search(line)
                if not m:
                    continue
                (t, zone, tag, nb, md, x, y, z, ln) = m.groups()
                series[(name, tag)].append(
                    (float(t), float(x), float(y), float(z), float(md), float(ln))
                )

    # per-chain amplitude: 3D RMS deviation from the temporal mean, settled rows only
    # chain_amp[class][chain_tag] = amp ; also collect per-window (10 s) medians
    chain_amp = defaultdict(dict)          # class -> tag -> amp
    chain_samples = defaultdict(int)
    window_med = defaultdict(lambda: defaultdict(list))  # class -> windowidx -> [medians]
    tipy_by_class = defaultdict(list)      # anchor validation: tip_rel.y samples
    maxdelta_by_class = defaultdict(list)  # anchor validation: maxdelta deg samples
    tail_span = defaultdict(list)          # tail: per-chain (min,max) horizontal radius
    total_rows = 0

    for (logname, tag), rows in series.items():
        rows.sort(key=lambda r: r[0])
        settled = [r for r in rows if r[0] >= SETTLE_S]
        cls = classify(tag)
        for r in rows:
            tipy_by_class[cls].append(r[2])
            maxdelta_by_class[cls].append(r[4])
        if cls == "tail":
            horiz = [math.hypot(r[1], r[3]) for r in settled]
            if len(horiz) >= MIN_SAMPLES:
                tail_span[tag] = (min(horiz), max(horiz),
                                  sum(horiz) / len(horiz))
        if len(settled) < MIN_SAMPLES:
            continue
        span = settled[-1][0] - settled[0][0]
        if span < MIN_SPAN_S:
            continue
        n = len(settled)
        mx = sum(r[1] for r in settled) / n
        my = sum(r[2] for r in settled) / n
        mz = sum(r[3] for r in settled) / n
        vx = sum((r[1] - mx) ** 2 for r in settled) / n
        vy = sum((r[2] - my) ** 2 for r in settled) / n
        vz = sum((r[3] - mz) ** 2 for r in settled) / n
        amp = math.sqrt(vx + vy + vz)
        chain_amp[cls][f"{logname}:{tag}"] = amp
        chain_samples[cls] += 1
        total_rows += len(rows)
        # 10 s rolling windows -> per-window per-chain amplitude medians feed
        # the class-level 'typical song section' spread
        w0 = int(settled[0][0] // 10)
        w1 = int(settled[-1][0] // 10)
        for w in range(w0, w1 + 1):
            wr = [r for r in settled if w * 10 <= r[0] < (w + 1) * 10]
            if len(wr) < MIN_SAMPLES:
                continue
            wn = len(wr)
            wx = sum(r[1] for r in wr) / wn
            wy = sum(r[2] for r in wr) / wn
            wz = sum(r[3] for r in wr) / wn
            va = (sum((r[1] - wx) ** 2 for r in wr)
                  + sum((r[2] - wy) ** 2 for r in wr)
                  + sum((r[3] - wz) ** 2 for r in wr)) / wn
            window_med[cls][w].append(math.sqrt(va))

    def summarize(vals):
        s = sorted(vals)
        return {
            "n": len(s),
            "min": s[0] if s else None,
            "p10": pct(s, 0.10),
            "p25": pct(s, 0.25),
            "median": pct(s, 0.50),
            "p75": pct(s, 0.75),
            "p90": pct(s, 0.90),
            "p95": pct(s, 0.95),
            "max": s[-1] if s else None,
        }

    out = {"logs_used": log_files, "total_diag_rows": total_rows,
           "settle_s": SETTLE_S, "classes": {}}
    for cls in sorted(chain_amp):
        amps = list(chain_amp[cls].values())
        entry = {
            "chain_amp_summary": summarize(amps),
            "n_chains": len(amps),
        }
        wmeds = [pct(sorted(v), 0.5) for v in window_med[cls].values() if v]
        entry["window_median_of_chain_medians"] = summarize(wmeds)
        entry["tip_rel_y_summary"] = summarize(tipy_by_class.get(cls, []))
        entry["maxdelta_deg_summary"] = summarize(maxdelta_by_class.get(cls, []))
        if cls == "tail" and tail_span:
            entry["tail_horizontal_span_per_chain"] = {
                k: {"min": round(a, 4), "max": round(b, 4), "mean": round(c, 4)}
                for k, (a, b, c) in sorted(tail_span.items())
            }
        out["classes"][cls] = entry

    print(json.dumps(out, indent=2))
    if args.json_out:
        with open(args.json_out, "w") as fh:
            json.dump(out, fh, indent=2)
            fh.write("\n")
        print(f"wrote {args.json_out}", file=sys.stderr)


if __name__ == "__main__":
    main()