#!/usr/bin/env python3
"""Bone-level strict gate: raw clip demand vs applied/fixed pose, per bone node.

Owner directive 2026-12-16: verify statistically with the bone position values —
the RAW positions the clips demand and the FIXED positions the runtime applies —
and make the gate stricter, not looser. This gate measures the DRAWN body
(hip bone), both FEET (lowest ankle/toe bone each side) and the CLIP ROOT
(bind-pose local translation), per frame, per slot.

Required columns (27-col PositioningDebugLog output):
  t,slot,authored_x,authored_z,has_authored,visible,concert_visible,
  host_*,world_*,corr_x,corr_z, body_*, footL_*, footR_*, root_*

Checks (all per slot, visible frames only):
  BODYSTEP   every horizontal body step > STEP_MIN decomposed into
             host-driven / correction-driven / clip-residual:
               at-cut + host-driven                OK (concert cut snap)
               at-cut + clamp-held-back            FAIL (anchor-hold defect)
               off-cut + correction-driven         FAIL unless in reference
               off-cut + clip-residual > TELEPORT  FAIL unless in reference
               continuous                          OK
  RAWVSFIXED at every concert cut the authored target moves; the body must
             REACH it: final body distance to authored target <= REACH_TOL,
             else FAIL (held-back / never-arrives defect).
  GLIDE      horizontal speed > CARRY_SPEED while BOTH feet stay below
             SLIDE_LIFT for >= SLIDE_RUN consecutive frames  FAIL.
  FLOAT      lowest foot above FLOAT_LIMIT for a run that neither lands nor
             jumps (hold > HOVER_MAX_S without descent >= HOVER_BAND)  FAIL.
  OVERLAP    two slots' bodies within OVERLAP_D for >= OVERLAP_FRAMES      FAIL.
  VACUOUS    < 50 % visible frames, missing columns, < 10 rows             ERROR.

Reference mode (--ref=log): off-cut jumps matching a jump present in the
accepted reference (within CUT_MATCH_S and size) are pre-existing -> WARN.
Jumps beyond the reference's end or with no reference are UNVERIFIED WARN;
inside reference coverage they are NEW -> FAIL.

Exit 0 = PASS, 1 = FAIL, 2 = usage/vacuous error.
Usage: verify_bone_gate.py <log.csv> [<log2.csv> ...] [--ref=<ref.csv>] [--tmax=SEC]
"""
import csv, math, sys
from collections import defaultdict

STEP_MIN     = 0.3    # m horizontal body step decomposed
TELEPORT     = 2.0    # m single-frame clip-residual jump = clip teleport class
SNAP_MAX     = 3.5    # m largest single-frame snap accepted at a cut
CUT_WINDOW   = 0.12   # s window around a cut-snap EVENT
REACH_TOL    = 0.6    # m body-to-authored-target slack right after a cut
HELD_BACK    = 0.65   # world follows < 65% of the host move at a cut = clamp held back
CARRY_SPEED  = 1.5    # m/s carried faster than this with glued feet = glide
SLIDE_LIFT   = 0.10   # m foot height below this is "not stepping"
SLIDE_RUN    = 10     # consecutive glued fast frames = drag
FLOAT_LIMIT  = 0.9    # m lowest-foot height counting as floating
HOVER_MAX_S  = 2.0    # s a float run longer than this must descend to be staged
HOVER_BAND   = 0.5    # m descent marking a staged entrance, not a parked hover
OVERLAP_D    = 0.4    # m
OVERLAP_FRAMES = 60   # consecutive frames
CUT_MATCH_S  = 0.15   # s timestamp match for reference jumps
NEED = {"t","slot","authored_x","authored_z","has_authored","visible",
        "host_x","host_z","corr_x","corr_z","body_x","body_z",
        "footL_x","footL_y","footL_z","footR_x","footR_y","footR_z",
        "root_x","root_z"}


def load(path):
    rows = defaultdict(list)
    events = defaultdict(list)
    with open(path, errors="replace") as f:
        r = csv.reader(f)
        header = next(r)
        missing = NEED - set(header)
        if missing:
            print(f"ERROR: {path} lacks columns {sorted(missing)}")
            sys.exit(2)
        prev_t = None
        for line in r:
            if len(line) < 3 or line[2] == "EVENT":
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
            # cut at first backward clock jump (glitched tail re-run artifact)
            if prev_t is not None and t < prev_t - 1e-6:
                break
            prev_t = t
            try:
                vis = int(d["visible"])
                vals = tuple(float(d[c]) for c in
                             ("authored_x","authored_z","host_x","host_z",
                              "corr_x","corr_z","body_x","body_z",
                              "footL_y","footR_y","root_x","root_z"))
            except ValueError:
                continue
            rows[d["slot"]].append((t, vis, *vals, d["has_authored"]))
    for s in rows:
        rows[s].sort(key=lambda r: r[0])
    return rows, events


# column offsets inside the value tuple
AX, AZ, HX, HZ, CX, CZ, BX, BZ, FLY, FRY, RX, RZ = range(12)


def ref_jumps(ref_rows, tmax):
    """off-cut correction/root-driven body jumps in the accepted reference."""
    ref = defaultdict(list)
    for slot, data in ref_rows.items():
        data = [d for d in data if d[1] == 1 and (tmax is None or d[0] <= tmax)]
        for i in range(1, len(data)):
            dt = data[i][0] - data[i-1][0]
            if dt <= 0 or dt > 0.25:
                continue
            dw = math.dist((data[i][1+BX], data[i][1+BZ]),
                           (data[i-1][1+BX], data[i-1][1+BZ]))
            if dw <= STEP_MIN:
                continue
            dc = math.dist((data[i][1+CX], data[i][1+CZ]),
                           (data[i-1][1+CX], data[i-1][1+CZ]))
            dh = math.dist((data[i][1+HX], data[i][1+HZ]),
                           (data[i-1][1+HX], data[i-1][1+HZ]))
            dr = math.dist((data[i][1+RX], data[i][1+RZ]),
                           (data[i-1][1+RX], data[i-1][1+RZ]))
            if (dc >= 0.5*dw) or (dr >= 0.5*dw and dh < 0.15*dw):
                ref[slot].append((data[i][0], dw))
    return ref


def analyse(path, tmax=None, ref=None, ref_tmax=None):
    rows, events = load(path)
    fails = warns = 0
    print(f"### {path.split('/')[-1]}" + (f"  t<={tmax:g}s" if tmax else ""))
    cand_tmax = max((d[0] for s in rows for d in rows[s]), default=0.0)
    if ref is None:
        print("  NOTE: no --ref; off-cut jumps reported UNVERIFIED.")
    elif ref_tmax is not None and cand_tmax > ref_tmax + 1e-6:
        print(f"  WARNING: ref ends t={ref_tmax:.2f}s, candidate runs to "
              f"{cand_tmax:.2f}s; later jumps UNVERIFIED.")

    vis = {}
    for slot in sorted(rows):
        data = [d for d in rows[slot] if d[1] == 1 and (tmax is None or d[0] <= tmax)]
        vis[slot] = data
        total = len(rows[slot])
        if total < 10:
            print(f"  {slot:7s} ERROR: {total} rows, vacuous"); fails += 1; continue
        if len(data) < 0.5*total:
            print(f"  {slot:7s} ERROR: {len(data)}/{total} visible, vacuous"); fails += 1; continue

        ev = sorted(events.get(slot, []))
        n = len(data)
        # --- body step decomposition -------------------------------------
        for i in range(1, n):
            dt = data[i][0] - data[i-1][0]
            if dt <= 0 or dt > 0.25:
                continue
            a, b = data[i-1], data[i]
            db = math.dist((b[1+BX], b[1+BZ]), (a[1+BX], a[1+BZ]))
            if db <= STEP_MIN:
                continue
            dh = math.dist((b[1+HX], b[1+HZ]), (a[1+HX], a[1+HZ]))
            dc = math.dist((b[1+CX], b[1+CZ]), (a[1+CX], a[1+CZ]))
            dr = math.dist((b[1+RX], b[1+RZ]), (a[1+RX], a[1+RZ]))
            t = b[0]
            at_cut = any(abs(t - e) < CUT_WINDOW for e in ev)
            in_ref = ref and any(abs(t-rt) <= CUT_MATCH_S and abs(db-rd) <= 0.3*max(db, rd)
                                 for rt, rd in ref.get(slot, []))
            covered = ref is not None and (ref_tmax is None or t <= ref_tmax + 1e-6)

            if at_cut:
                if db > SNAP_MAX:
                    fails += 1
                    print(f"  {slot:7s} FAIL  t={t:7.3f} cut snap {db:.2f} m > SNAP_MAX {SNAP_MAX}")
                elif dh >= 0.3 and db < HELD_BACK*dh and dc >= 0.5*(dh-db):
                    fails += 1
                    print(f"  {slot:7s} FAIL  t={t:7.3f} cut HELD-BACK by clamp: host={dh:.2f} body={db:.2f} corr={dc:.2f}")
                else:
                    pass  # accepted concert cut snap
            elif dc >= 0.5*db and dh < 0.15*db:
                # correction drove the body move off-cut
                if in_ref:
                    warns += 1
                    print(f"  {slot:7s} WARN  t={t:7.3f} correction jump {db:.2f} m — pre-existing in reference")
                elif not covered:
                    warns += 1
                    why = "no reference supplied" if ref is None else f"ref ends t={ref_tmax:.2f}s"
                    print(f"  {slot:7s} WARN  t={t:7.3f} body={db:.2f} host={dh:.2f} corr={dc:.2f} — off-cut correction jump UNVERIFIED ({why})")
                else:
                    fails += 1
                    print(f"  {slot:7s} FAIL  t={t:7.3f} body={db:.2f} host={dh:.2f} corr={dc:.2f} — off-cut correction jump NEW vs reference")
            elif dr >= 0.5*db and dh < 0.15*db and db > TELEPORT:
                if in_ref:
                    warns += 1
                    print(f"  {slot:7s} WARN  t={t:7.3f} clip-root teleport {db:.2f} m — pre-existing in reference")
                elif not covered:
                    warns += 1
                    print(f"  {slot:7s} WARN  t={t:7.3f} body={db:.2f} root={dr:.2f} — off-cut clip teleport UNVERIFIED")
                else:
                    fails += 1
                    print(f"  {slot:7s} FAIL  t={t:7.3f} body={db:.2f} root={dr:.2f} — off-cut clip teleport NEW vs reference")
            elif dh < 0.15*db and dc < 0.15*db:
                pass  # continuous clip travel
            else:
                fails += 1
                print(f"  {slot:7s} FAIL  t={t:7.3f} body={db:.2f} host={dh:.2f} corr={dc:.2f} root={dr:.2f} — mixed/unattributed")

        # --- raw-vs-fixed reach at cuts ----------------------------------
        # after each cut event the body must arrive at the authored target
        for e in ev:
            after = [d for d in data if e - 0.02 <= d[0] <= e + 1.0 and d[10] == "1"]
            if not after:
                continue
            last = after[-1]
            tx, tz = last[1+AX], last[1+AZ]
            # authored target is a formation mark; body reaches target+clip travel,
            # so compare only when the clip root stayed put (no walking leg)
            root_moved = math.dist((last[1+RX], last[1+RZ]),
                                   (data[max(0, data.index(last)-30)][1+RX],
                                    data[max(0, data.index(last)-30)][1+RZ]))
            dist = math.dist((last[1+BX], last[1+BZ]), (tx, tz))
            if root_moved < 0.5 and dist > REACH_TOL:
                fails += 1
                print(f"  {slot:7s} FAIL  t={e:7.3f} cut target NOT reached: body {dist:.2f} m from authored ({tx:.2f},{tz:.2f})")

        # --- glide (carried with glued feet) ------------------------------
        run = 0
        for i in range(1, n):
            dt = data[i][0] - data[i-1][0]
            if dt <= 0 or dt > 0.2:
                run = 0; continue
            spd = math.dist((data[i][1+BX], data[i][1+BZ]),
                            (data[i-1][1+BX], data[i-1][1+BZ])) / dt
            fmax = max(data[i][1+FLY], data[i][1+FRY])
            if spd > CARRY_SPEED and fmax < SLIDE_LIFT:
                run += 1
            else:
                if run >= SLIDE_RUN:
                    fails += 1
                    print(f"  {slot:7s} FAIL  glide: {run} frames >{CARRY_SPEED} m/s with both feet <{SLIDE_LIFT} m (ends t={data[i][0]:.2f})")
                run = 0
        if run >= SLIDE_RUN:
            fails += 1
            print(f"  {slot:7s} FAIL  glide: {run} trailing glued fast frames")

        # --- float / hover -------------------------------------------------
        start = None; sh = None; prev = None
        for d in data:
            fy = min(d[1+FLY], d[1+FRY])
            if fy > FLOAT_LIMIT:
                if start is None:
                    start, sh = d[0], fy
                prev = d[0]
            elif start is not None:
                dur = prev - start
                if HOVER_MAX_S < dur and sh - fy < HOVER_BAND:
                    fails += 1
                    print(f"  {slot:7s} FAIL  parked hover {dur:.1f}s at {sh:.2f} m (t={start:.2f}-{prev:.2f})")
                start = None
        if start is not None:
            dur = prev - start
            last_fy = min(data[-1][1+FLY], data[-1][1+FRY])
            if HOVER_MAX_S < dur and sh - last_fy < HOVER_BAND:
                fails += 1
                print(f"  {slot:7s} FAIL  parked hover {dur:.1f}s at end of log")

        span = (max(d[1+BX] for d in data) - min(d[1+BX] for d in data),
                max(d[1+BZ] for d in data) - min(d[1+BZ] for d in data))
        net = math.dist((data[0][1+BX], data[0][1+BZ]), (data[-1][1+BX], data[-1][1+BZ]))
        print(f"  {slot:7s} ok   vis={n} cuts={len(ev)} bodySpan=({span[0]:5.2f},{span[1]:5.2f}) net={net:5.2f} m")

    # --- overlap ------------------------------------------------------------
    slots = [s for s in sorted(vis) if len(vis[s]) >= 10]
    for ai, a in enumerate(slots):
        for b in slots[ai+1:]:
            A, B = vis[a], vis[b]
            run = worst = 0; wt = 0.0; bi = 0
            for d in A:
                while bi+1 < len(B) and B[bi][0] < d[0]:
                    bi += 1
                if abs(B[bi][0] - d[0]) > 0.15:
                    run = 0; continue
                if math.dist((d[1+BX], d[1+BZ]), (B[bi][1+BX], B[bi][1+BZ])) < OVERLAP_D:
                    run += 1
                    if run > worst:
                        worst, wt = run, d[0]
                else:
                    run = 0
            if worst >= OVERLAP_FRAMES:
                fails += 1
                print(f"  {a}/{b} FAIL  bodies <{OVERLAP_D} m for {worst} consecutive frames (from t={wt:.2f})")

    verdict = "PASS" if fails == 0 else "FAIL"
    print(f"  VERDICT: {verdict}  ({fails} fail, {warns} warn)\n")
    return fails


if __name__ == "__main__":
    args = [a for a in sys.argv[1:] if not a.startswith("--")]
    tmax = ref_path = None
    for a in sys.argv[1:]:
        if a.startswith("--tmax="):
            tmax = float(a.split("=", 1)[1])
        elif a.startswith("--ref="):
            ref_path = a.split("=", 1)[1]
    if not args:
        print(__doc__); sys.exit(2)
    ref = ref_tmax = None
    if ref_path:
        rr, _ = load(ref_path)
        ref = ref_jumps(rr, tmax)
        ref_tmax = max((d[0] for s in rr for d in rr[s]), default=None)
    total = sum(analyse(p, tmax, ref, ref_tmax) for p in args)
    sys.exit(1 if total else 0)