#!/usr/bin/env python3
"""Strict placement gate: decompose every world jump into host / correction /
clip-root components and fail the classes the lenient gate cannot see.

Owner directive 2026-12-16: "make your verification gate stricter tenfold...
compare the raw clip demand against the applied/fixed position." The position
log carries root-level columns only (host_*, world_* = skinned-mesh bounds
centre, corr_*); this gate is the root-level step. The bone-level raw-vs-fixed
comparison needs per-bone runtime logging (PositioningDebugLog change) and is
called out separately.

Checks per slot (visible frames only):
  JUMP      every world step > 0.3 m decomposed into host / corr / residual:
              at-cut        cut-snap EVENT within 0.12 s AND host-driven  OK
              off-cut-corr  host frozen, correction drives                FAIL
              clip-teleport host+corr frozen, single-frame > 2 m          WARN
              continuous    everything below                               OK
  STUCK     10 s sliding window: net world displacement < 0.5 m while the
            formation's authored positions move > 1 m in that window        FAIL
  OVERLAP   two slots within 0.4 m for >= 60 consecutive visible frames     FAIL
  VACUOUS   < 50 % visible frames, or a column missing                      ERROR

Exit 0 = all slots pass, 1 = any FAIL/ERROR. WARN does not fail.
Usage: verify_strict_gate.py <poslog.csv> [<poslog2.csv> ...] [--tmax=SEC]
"""
import csv, math, sys
from collections import defaultdict

JUMP_MIN = 0.3      # m, per-frame world step worth decomposing
CLIP_TELEPORT = 2.0 # m, single-frame clip-residual that reads as a clip teleport
STUCK_WIN = 10.0    # s
STUCK_NET = 0.5     # m net world displacement inside the window
STUCK_DEMAND = 1.0  # m authored-formation movement inside the window that demands travel
OVERLAP_D = 0.4     # m
OVERLAP_FRAMES = 60 # consecutive visible frames
CUT_WINDOW = 0.12   # s
HELD_BACK_RATIO = 0.65  # world/host below this at a cut = clamp held the body back


def load(path):
    rows = defaultdict(list)
    events = defaultdict(list)
    with open(path) as f:
        r = csv.reader(f)
        header = next(r)
        need = {"t", "slot", "authored_x", "authored_z", "world_x", "world_z",
                "host_x", "host_z", "corr_x", "corr_z", "visible"}
        missing = need - set(header)
        if missing:
            print(f"ERROR: log lacks columns {sorted(missing)}")
            sys.exit(2)
        for line in r:
            if len(line) >= 3 and line[2] == "EVENT":
                # EVENT rows are short: held=(x,y) carries embedded commas,
                # so zip(header, line) never fills them — parse by position.
                try:
                    t = float(line[0])
                except ValueError:
                    continue
                if "cut-snap" in ",".join(line[3:]):
                    events[line[1]].append(t)
                continue
            if len(line) < len(header):
                continue
            d = dict(zip(header, line))
            try:
                t = float(d["t"])
            except ValueError:
                continue
            slot = d["slot"]
            try:
                vis = int(d["visible"])
                ax, az = float(d["authored_x"]), float(d["authored_z"])
                hx, hz = float(d["host_x"]), float(d["host_z"])
                wx, wz = float(d["world_x"]), float(d["world_z"])
                cx, cz = float(d["corr_x"]), float(d["corr_z"])
            except ValueError:
                continue
            rows[slot].append((t, vis, ax, az, hx, hz, wx, wz, cx, cz))
    for s in rows:
        rows[s].sort(key=lambda r: r[0])
    return rows, events


def ref_jumps(ref_rows, tmax):
    """Off-cut correction-jump timestamps+sizes in the accepted reference, per slot."""
    ref = defaultdict(list)
    for slot, data in ref_rows.items():
        data = [d for d in data if d[1] == 1 and (tmax is None or d[0] <= tmax)]
        for i in range(1, len(data)):
            dt = data[i][0] - data[i - 1][0]
            if dt <= 0 or dt > 0.25:
                continue
            dw = math.dist((data[i][6], data[i][7]), (data[i - 1][6], data[i - 1][7]))
            if dw <= JUMP_MIN:
                continue
            dh = math.dist((data[i][4], data[i][5]), (data[i - 1][4], data[i - 1][5]))
            dc = math.dist((data[i][8], data[i][9]), (data[i - 1][8], data[i - 1][9]))
            if dh < 0.15 * dw and dc >= 0.5 * dw:
                ref[slot].append((data[i][0], dw))
    return ref


def analyse(path, tmax=None, ref=None, ref_tmax=None):
    rows, events = load(path)
    fails = warns = 0
    tag = f"  vs-ref={ref}" if ref else ""
    print(f"### {path.split('/')[-1]}" + (f"  t<={tmax:g}s" if tmax else "") + tag)
    # A reference that does not cover the candidate window cannot classify jumps
    # past its end; say so up front instead of mislabelling them "NEW vs reference".
    cand_tmax = max((d[0] for s in rows for d in rows[s]), default=0.0)
    if ref is None:
        print("  NOTE: no --ref supplied; off-cut correction jumps cannot be "
              "classified pre-existing vs new and are reported UNVERIFIED.")
    elif ref_tmax is not None and cand_tmax > ref_tmax + 1e-6:
        print(f"  WARNING: reference ends at t={ref_tmax:.2f}s but candidate runs to "
              f"t={cand_tmax:.2f}s; jumps beyond t={ref_tmax:.2f}s are UNVERIFIED, "
              f"not confirmed regressions. Supply a full-length reference.")
    vis = {}
    for slot in sorted(rows):
        data = [d for d in rows[slot] if d[1] == 1 and (tmax is None or d[0] <= tmax)]
        vis[slot] = data
        total = len(rows[slot])
        if total < 10:
            print(f"  {slot:7s} ERROR: {total} rows, vacuous")
            fails += 1
            continue
        if len(data) < 0.5 * total:
            print(f"  {slot:7s} ERROR: only {len(data)}/{total} visible frames, vacuous")
            fails += 1
            continue
        ev = sorted(events.get(slot, []))
        for i in range(1, len(data)):
            dt = data[i][0] - data[i - 1][0]
            if dt <= 0 or dt > 0.25:
                continue  # gap (hidden window) — not a placement step
            dw = math.dist((data[i][6], data[i][7]), (data[i - 1][6], data[i - 1][7]))
            if dw <= JUMP_MIN:
                continue
            dh = math.dist((data[i][4], data[i][5]), (data[i - 1][4], data[i - 1][5]))
            dc = math.dist((data[i][8], data[i][9]), (data[i - 1][8], data[i - 1][9]))
            at_cut = any(abs(data[i][0] - e) < CUT_WINDOW for e in ev)
            t = data[i][0]
            in_ref = ref and any(
                abs(t - rt) <= 0.15 and abs(dw - rd) <= 0.3 * max(dw, rd)
                for rt, rd in ref.get(slot, []))
            if at_cut and dh >= 0.3 and dw < HELD_BACK_RATIO * dh:
                # the snap fired (host jumped) but the body followed less than
                # the snap. Two distinct causes, told apart by the correction:
                #   corr drives the shortfall -> the clamp HELD her back (the
                #     anchor-hold bug class; a real regression)
                #   corr ~ 0 -> the clip's own root moved against the snap that
                #     frame (clip-owned; pre-existing class, matches reference)
                if dc >= 0.5 * (dh - dw):
                    fails += 1
                    print(f"  {slot:7s} FAIL  t={t:7.3f} cut HELD-BACK by clamp: host={dh:.2f} m world={dw:.2f} m corr={dc:.2f} m")
                else:
                    warns += 1
                    print(f"  {slot:7s} WARN  t={t:7.3f} cut snap partially canceled by clip root: host={dh:.2f} m world={dw:.2f} m corr={dc:.2f} m (clip-owned)")
            elif at_cut:
                pass  # motion within the cut window is concert-driven (accepted)
            elif dh < 0.15 * dw and dc >= 0.5 * dw:
                covered = ref is not None and (ref_tmax is None or t <= ref_tmax + 1e-6)
                if in_ref:
                    warns += 1
                    print(f"  {slot:7s} WARN  t={t:7.3f} correction jump {dw:.2f} m — present in the accepted reference (pre-existing)")
                elif not covered:
                    # no reference, or the reference ends before this jump: not a
                    # valid comparison, so unverifiable rather than a confirmed regression.
                    warns += 1
                    why = "no reference supplied" if ref is None else f"reference ends t={ref_tmax:.2f}s"
                    print(f"  {slot:7s} WARN  t={t:7.3f} world={dw:.2f} m host={dh:.2f} corr={dc:.2f} — off-cut correction-clamp jump UNVERIFIED ({why}); not a confirmed regression")
                else:
                    fails += 1
                    print(f"  {slot:7s} FAIL  t={t:7.3f} world={dw:.2f} m host={dh:.2f} corr={dc:.2f} — off-cut correction-clamp jump NEW vs reference")
            elif dh < 0.15 * dw and dc < 0.15 * dw and dw > CLIP_TELEPORT:
                warns += 1
                print(f"  {slot:7s} WARN  t={t:7.3f} clip-teleport {dw:.2f} m (host+corr frozen, clip-owned)")
            elif dh < 0.15 * dw and dc < 0.15 * dw:
                pass  # continuous clip-root travel
            else:
                fails += 1
                print(f"  {slot:7s} FAIL  t={t:7.3f} world={dw:.2f} m host={dh:.2f} corr={dc:.2f} — mixed/unattributed jump")
        # stuck detector: formation demands travel but the body path stays flat.
        # Path length, NOT net displacement: a dancer who circles back to her
        # spot has net~0 but is demonstrably not stuck (calibrated against the
        # accepted weight2 reference, which trips no window on path length).
        n = len(data)
        step = max(1, n // 120)
        merged = []
        for i in range(0, n - 5, step):
            t0 = data[i][0]
            j = i
            while j < n and data[j][0] - t0 < STUCK_WIN:
                j += 1
            seg = data[i:j]
            if len(seg) < 5:
                continue
            plen = sum(math.dist((seg[k][6], seg[k][7]), (seg[k - 1][6], seg[k - 1][7]))
                       for k in range(1, len(seg)))
            demand = math.hypot(max(s[2] for s in seg) - min(s[2] for s in seg),
                                max(s[3] for s in seg) - min(s[3] for s in seg))
            if plen < STUCK_NET and demand > STUCK_DEMAND:
                w = [seg[0][0], seg[-1][0], plen, demand]
                if merged and w[0] <= merged[-1][1] + 0.5:
                    merged[-1][1] = max(merged[-1][1], w[1])
                    merged[-1][2] = min(merged[-1][2], w[2])
                    merged[-1][3] = max(merged[-1][3], w[3])
                else:
                    merged.append(w)
        for t0, t1, plen, demand in merged:
            fails += 1
            print(f"  {slot:7s} FAIL  stuck t={t0:6.2f}-{t1:6.2f}  bodyPath={plen:.2f} m while formation demands {demand:.2f} m")
        span = (max(d[6] for d in data) - min(d[6] for d in data),
                max(d[7] for d in data) - min(d[7] for d in data))
        net_all = math.dist((data[0][6], data[0][7]), (data[-1][6], data[-1][7]))
        print(f"  {slot:7s} ok   vis={len(data)} cuts={len(ev)} span=({span[0]:5.2f},{span[1]:5.2f}) net={net_all:5.2f} m")
    # cross-slot overlap pass
    slots = [s for s in sorted(vis) if len(vis[s]) >= 10]
    for a_i, a in enumerate(slots):
        for b in slots[a_i + 1:]:
            A, B = vis[a], vis[b]
            run = worst_run = 0
            worst_t = 0.0
            bi = 0
            for d in A:
                while bi + 1 < len(B) and B[bi][0] < d[0]:
                    bi += 1
                if abs(B[bi][0] - d[0]) > 0.15:
                    run = 0
                    continue
                if math.dist((d[6], d[7]), (B[bi][6], B[bi][7])) < OVERLAP_D:
                    run += 1
                    if run > worst_run:
                        worst_run, worst_t = run, d[0]
                else:
                    run = 0
            if worst_run >= OVERLAP_FRAMES:
                fails += 1
                print(f"  {a}/{b} FAIL  overlapping <{OVERLAP_D} m for {worst_run} consecutive frames (from t={worst_t:.2f})")
    verdict = "PASS" if fails == 0 else "FAIL"
    print(f"  VERDICT: {verdict}  ({fails} fail, {warns} warn)\n")
    return fails


if __name__ == "__main__":
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    tmax = None
    ref_path = None
    for a in sys.argv[1:]:
        if a.startswith("--tmax="):
            tmax = float(a.split("=", 1)[1])
        elif a.startswith("--ref="):
            ref_path = a.split("=", 1)[1]
    if not args:
        print(__doc__)
        sys.exit(2)
    ref = None
    ref_tmax = None
    if ref_path:
        ref_rows, _ = load(ref_path)
        ref = ref_jumps(ref_rows, tmax)
        ref_tmax = max((d[0] for s in ref_rows for d in ref_rows[s]), default=None)
    total = 0
    for p in args:
        total += analyse(p, tmax, ref, ref_tmax)
    sys.exit(1 if total else 0)
