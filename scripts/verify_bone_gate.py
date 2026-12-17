#!/usr/bin/env python3
"""Bone-level strict gate: raw clip demand vs applied/fixed pose, per bone node.

Owner directive 2026-12-16: verify statistically with the bone position values —
the RAW positions the clips demand and the FIXED positions the runtime applies —
and make the gate stricter, not looser. This gate measures the DRAWN body
(hip bone), both FEET (lowest ankle/toe bone each side) and the CLIP ROOT
(bind-pose local translation), per frame, per slot.

Calibration contract: the ACCEPTED weight2 reference (wine_logs/place_w2restore_
1081.log, 60 s, full bone columns) must PASS this gate with 0 fails. Verified:
ref has zero true drags (every fast hip window has rootSpd ~= hipSpd, i.e. the
clip carries the body), zero overlap runs, zero parked hovers, max host step
0.04 m. Any build that regresses past the accepted signature FAILs.

Required columns (27-col PositioningDebugLog output):
  t,slot,authored_x,authored_z,has_authored,visible,concert_visible,
  host_*,world_*,corr_x,corr_z, body_*, footL_*, footR_*, root_*

Checks (per slot, visible frames only):
  HOSTMOVE   any single-frame host step > HOST_MOVE_MAX (0.5 m)              FAIL
             (accepted-reference max host step is 0.04 m; the placement host
             must never relocate a dancer in one frame — anchor-snap style
             teleports of 4-9 m live in exactly this channel.)
  STEP       every horizontal BODY step > STEP_MIN decomposed into
             host / correction / clip-root components:
               at cut-snap EVENT        staging owns the frame -> OK
               correction-driven, matches reference      WARN (pre-existing)
               correction-driven, NEW within ref span    FAIL
               clip-root-driven > CLIP_TELEPORT          WARN if in ref, else
                 UNVERIFIED without ref / FAIL within ref span
               continuous (all channels agree)           OK
               mixed/unattributed                        FAIL
  DRAG       body carried > CARRY_SPEED while the CLIP ROOT contributes < 30 %
             of the motion AND both feet < SLIDE_LIFT, for >= SLIDE_RUN
             consecutive frames                                   FAIL
             (choreography runs have rootSpd ~= hipSpd and never trip this;
             a runtime drag moves the body WITHOUT the clip moving it.)
  STUCK      10 s window: body path < STUCK_PATH while the authored formation
             spans > STUCK_DEMAND in that window                          FAIL
  FLOAT      lowest foot above FLOAT_LIMIT for a run > HOVER_MAX_S that does
             not descend >= HOVER_BAND                                    FAIL
  OVERLAP    two slots' bodies within OVERLAP_D for >= OVERLAP_FRAMES      FAIL
  VACUOUS    < 50 % visible frames, missing columns, < 10 rows             ERROR

Reference mode (--ref=log): timestamps+sizes matching a reference jump are
pre-existing -> WARN. Jumps beyond the reference end or with no reference are
UNVERIFIED WARN; within reference coverage they are NEW -> FAIL.

Exit 0 = PASS, 1 = FAIL, 2 = usage/vacuous error.
Usage: verify_bone_gate.py <log.csv> [<log2.csv> ...] --ref=<ref.csv> [--tmax=SEC]
"""
import csv, math, os, sys
from collections import defaultdict

# ANY single-frame body step at or above this, outside a concert cut window,
# is an unconditional FAIL. The accepted reference's worst 60 s step is 0.44 m,
# so this class never appears in accepted footage; the attribution ladder below
# may soften SUB-metre classes, never this one. Added after the evenrow_v6
# delivery shipped 7.04 m / 5.94 m one-frame teleports that the no-ref run had
# downgraded to WARN ("PASS, 2 warn" on visibly broken footage).
TELEPORT_ABS = 2.0

# A gate run without --ref is VACUOUS for delivery verdicts: off-cut jumps
# cannot be classified NEW-vs-pre-existing, so it exits 2 (usage error) instead
# of printing a misleading PASS. ALLOW_NOREF=1 permits ad-hoc exploration runs.
EXIT_2_NO_REF = os.environ.get("ALLOW_NOREF") != "1"

STEP_MIN       = 0.3   # m horizontal body step decomposed
HOST_MOVE_MAX  = 0.5   # m largest single-frame host step accepted (ref: 0.04)
CLIP_TELEPORT  = 2.0   # m single-frame clip-residual jump = clip teleport class
CUT_WINDOW     = 0.12  # s window around a cut-snap EVENT
CARRY_SPEED    = 1.5   # m/s carried faster than this needs root attribution
ROOT_SHARE     = 0.30  # fraction of body motion the clip root must explain to be choreography
SLIDE_LIFT     = 0.10  # m foot height below this is "not stepping"
SLIDE_RUN      = 10    # consecutive dragged frames = drag
STUCK_WIN      = 10.0  # s
STUCK_PATH     = 0.5   # m body path inside the window counted as frozen
STUCK_DEMAND   = 1.0   # m authored-formation span demanding travel
LOCK_MAX_SPAN  = 6.0   # s longest pinned window a slot may hold (accepted ref max 4.5 s)
LOCK_PATH_CAP  = 0.10  # m hip travel budget inside the window; a clamp-pinned dancer is
                       # mathematically frozen (~0.000 m) while a live held pose still sways
LOCK_WINDOW    = 12.0  # s widest window scanned, so a fully pinned slot reads its true span
FLOAT_LIMIT    = 0.9   # m lowest-foot height counting as floating
HOVER_MAX_S    = 2.0   # s float run longer than this must descend to be staged
HOVER_BAND     = 0.5   # m descent marking a staged entrance, not a parked hover
OVERLAP_D      = 0.4   # m
OVERLAP_FRAMES = 60    # consecutive frames
CUT_MATCH_S    = 0.15  # s timestamp match for reference jumps
BLEND_NET      = 0.35  # m max net displacement of a single-frame clip-seam blend;
                       # a sustained move never nets back inside this budget
EXCURSION_OUT  = 0.30  # m single-frame body hop that marks an excursion
EXCURSION_NET  = 0.35  # m return budget: hopping OUT then landing back NET inside
                       # this proves a transient. A placement write PERSISTS; the
                       # accepted reference contains ZERO returning excursions
                       # (place_w2restore_1081.log, 60 s, verified), so any
                       # returning hop is a clip-seam correction transient the
                       # runtime must carry instead — flicker, not choreography.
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


# row layout: (t, vis, authored_x, authored_z, host_x, host_z,
#              corr_x, corr_z, body_x, body_z, footL_y, footR_y,
#              root_x, root_z, has_authored)
AX, AZ, HX, HZ, CX, CZ, BX, BZ, FLY, FRY, RX, RZ, HA = range(2, 15)


def ref_jumps(ref_rows, tmax):
    """off-cut body jumps in the accepted reference, attributed."""
    ref = defaultdict(list)
    for slot, data in ref_rows.items():
        data = [d for d in data if d[1] == 1 and (tmax is None or d[0] <= tmax)]
        for i in range(1, len(data)):
            dt = data[i][0] - data[i-1][0]
            if dt <= 0 or dt > 0.25:
                continue
            dw = math.dist((data[i][BX], data[i][BZ]),
                           (data[i-1][BX], data[i-1][BZ]))
            if dw <= STEP_MIN:
                continue
            dc = math.dist((data[i][CX], data[i][CZ]),
                           (data[i-1][CX], data[i-1][CZ]))
            dr = math.dist((data[i][RX], data[i][RZ]),
                           (data[i-1][RX], data[i-1][RZ]))
            if dc >= 0.5*dw or dr >= 0.5*dw:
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

        # --- host channel invariant --------------------------------------
        # the placement host must never relocate a dancer in one frame;
        # the accepted reference's largest host step is 0.04 m.
        for i in range(1, n):
            dt = data[i][0] - data[i-1][0]
            if dt <= 0 or dt > 0.25:
                continue
            dh = math.dist((data[i][HX], data[i][HZ]),
                           (data[i-1][HX], data[i-1][HZ]))
            if dh > HOST_MOVE_MAX:
                fails += 1
                print(f"  {slot:7s} FAIL  t={data[i][0]:7.3f} HOST relocated {dh:.2f} m "
                      f"in one frame (accepted max 0.04 m)")

        # --- excursion: returning single-frame hop = flicker ------------------
        # owner rule: position may change ONLY as a PERSISTENT instant snap at a
        # concert cut. A body hop OUT of more than EXCURSION_OUT that LANDS BACK
        # NET inside EXCURSION_NET is a clip-seam correction transient — the
        # dancer flickers away for one frame and pops back while her choreography
        # continues. Attribution-blind by design: whatever channel produced it
        # (correction, clip root, mixed), the accepted reference contains ZERO of
        # these (verified across place_w2restore_1081.log, 60 s), so none ships.
        # The seam carry must ride the standing anchor across continuous switches.
        for i in range(1, n):
            dt = data[i][0] - data[i-1][0]
            if dt <= 0 or dt > 0.25:
                continue
            db = math.dist((data[i][BX], data[i][BZ]),
                           (data[i-1][BX], data[i-1][BZ]))
            if db <= EXCURSION_OUT or i + 1 >= n:
                continue
            back = math.dist((data[i+1][BX], data[i+1][BZ]),
                             (data[i-1][BX], data[i-1][BZ]))
            if back <= EXCURSION_NET:
                fails += 1
                print(f"  {slot:7s} FAIL  t={data[i][0]:7.3f} EXCURSION body hopped {db:.2f} m "
                      f"one frame and returned (net {back:.2f} m) — flicker; carry the anchor")

        # --- body step decomposition ---------------------------------------
        for i in range(1, n):
            dt = data[i][0] - data[i-1][0]
            if dt <= 0 or dt > 0.25:
                continue
            a, b = data[i-1], data[i]
            db = math.dist((b[BX], b[BZ]), (a[BX], a[BZ]))
            if db <= STEP_MIN:
                continue
            dh = math.dist((b[HX], b[HZ]), (a[HX], a[HZ]))
            dc = math.dist((b[CX], b[CZ]), (a[CX], a[CZ]))
            dr = math.dist((b[RX], b[RZ]), (a[RX], a[RZ]))
            t = b[0]
            at_cut = any(abs(t - e) < CUT_WINDOW for e in ev)
            if at_cut:
                continue  # concert cut window: staging owns the frame
            # --- absolute teleport floor -------------------------------------
            # attribution may soften sub-metre classes against the reference,
            # but a >= TELEPORT_ABS one-frame body move outside a cut is NEVER
            # acceptable in this product (accepted reference worst: 0.44 m).
            if db >= TELEPORT_ABS:
                fails += 1
                print(f"  {slot:7s} FAIL  t={t:7.3f} TELEPORT body moved {db:.2f} m "
                      f"in one frame off-cut (host={dh:.2f} corr={dc:.2f} root={dr:.2f}) "
                      f"— absolute floor {TELEPORT_ABS} m, accepted ref max 0.44 m")
                continue
            in_ref = ref and any(abs(t-rt) <= CUT_MATCH_S and abs(db-rd) <= 0.3*max(db, rd)
                                 for rt, rd in ref.get(slot, []))
            covered = ref is not None and (ref_tmax is None or t <= ref_tmax + 1e-6)
            if dc >= 0.5*db and dh < 0.15*db:
                if in_ref:
                    warns += 1
                    print(f"  {slot:7s} WARN  t={t:7.3f} correction jump {db:.2f} m — pre-existing in reference")
                elif not covered:
                    warns += 1
                    why = "no reference supplied" if ref is None else f"ref ends t={ref_tmax:.2f}s"
                    print(f"  {slot:7s} WARN  t={t:7.3f} body={db:.2f} corr={dc:.2f} — off-cut correction jump UNVERIFIED ({why})")
                else:
                    fails += 1
                    print(f"  {slot:7s} FAIL  t={t:7.3f} body={db:.2f} corr={dc:.2f} — off-cut correction jump NEW vs reference")
            elif dr >= 0.5*db and dh < 0.15*db and db > CLIP_TELEPORT:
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
                pass  # continuous clip-root travel
            else:
                # anything unexplained by host, correction or clip-root channels.
                # returning excursions already failed in the attribution-blind
                # loop above; what lands here sustains its move and is the same
                # relocation class HOSTMOVE guards on the placement channel.
                fails += 1
                print(f"  {slot:7s} FAIL  t={t:7.3f} body={db:.2f} host={dh:.2f} corr={dc:.2f} root={dr:.2f} — mixed/unattributed")

        # --- drag: body carried while the clip root stays still --------------
        # choreography runs have rootSpd ~= hipSpd (the clip carries the body);
        # a runtime drag moves the body WITHOUT the clip moving it, feet glued.
        run = 0
        for i in range(1, n):
            dt = data[i][0] - data[i-1][0]
            if dt <= 0 or dt > 0.2:
                run = 0; continue
            vhip = math.dist((data[i][BX], data[i][BZ]),
                             (data[i-1][BX], data[i-1][BZ])) / dt
            vroot = math.dist((data[i][RX], data[i][RZ]),
                              (data[i-1][RX], data[i-1][RZ])) / dt
            fmax = max(data[i][FLY], data[i][FRY])
            if vhip > CARRY_SPEED and vroot < ROOT_SHARE*vhip and fmax < SLIDE_LIFT:
                run += 1
            else:
                if run >= SLIDE_RUN:
                    fails += 1
                    print(f"  {slot:7s} FAIL  drag: {run} frames >{CARRY_SPEED} m/s carried "
                          f"with clip root static and both feet <{SLIDE_LIFT} m (ends t={data[i][0]:.2f})")
                run = 0
        if run >= SLIDE_RUN:
            fails += 1
            print(f"  {slot:7s} FAIL  drag: {run} trailing carried frames with static clip root")

        # --- stuck: frozen body while the formation demands travel ----------
        step_i = max(1, n // 120)
        i = 0
        merged = []
        while i < n - 5:
            t0 = data[i][0]
            j = i
            while j < n and data[j][0] - t0 < STUCK_WIN:
                j += 1
            seg = data[i:j]
            if len(seg) >= 5:
                plen = sum(math.dist((seg[k][BX], seg[k][BZ]),
                                     (seg[k-1][BX], seg[k-1][BZ]))
                           for k in range(1, len(seg)))
                demand = math.hypot(max(s[AX] for s in seg) - min(s[AX] for s in seg),
                                    max(s[AZ] for s in seg) - min(s[AZ] for s in seg))
                if plen < STUCK_PATH and demand > STUCK_DEMAND:
                    w = [t0, seg[-1][0], plen, demand]
                    if merged and w[0] <= merged[-1][1] + 0.5:
                        merged[-1][1] = max(merged[-1][1], w[1])
                        merged[-1][2] = min(merged[-1][2], w[2])
                        merged[-1][3] = max(merged[-1][3], w[3])
                    else:
                        merged.append(w)
            i += step_i
        for t0, t1, plen, demand in merged:
            fails += 1
            print(f"  {slot:7s} FAIL  stuck t={t0:6.2f}-{t1:6.2f} bodyPath={plen:.2f} m "
                  f"while formation demands {demand:.2f} m")

        # --- lock: pinned-dancer detection -----------------------------------
        # the STUCK check above only fires when the authored formation demands
        # travel, so a dancer pinned by the teleport clamp slips through. this
        # measures the longest window in which the RENDERED HIP travels at most
        # LOCK_PATH_CAP meters: a clamp-pinned dancer is mathematically frozen
        # (~0.000 m of hip travel) while a live held pose keeps swaying enough to
        # exceed the cap, so only true pins can trip it. accepted-reference max
        # is 4.5 s; anything past LOCK_MAX_SPAN is a latched dancer.
        quiet = 0.0; q_t0 = q_t1 = data[0][0]
        acc = 0.0; lo = 0
        for hi in range(1, n):
            acc += math.dist((data[hi][BX], data[hi][BZ]),
                             (data[hi-1][BX], data[hi-1][BZ]))
            while lo < hi and (acc > LOCK_PATH_CAP
                               or data[hi][0] - data[lo][0] > LOCK_WINDOW):
                acc -= math.dist((data[lo][BX], data[lo][BZ]),
                                 (data[lo+1][BX], data[lo+1][BZ]))
                lo += 1
            span = data[hi][0] - data[lo][0]
            if span > quiet:
                quiet = span; q_t0 = data[lo][0]; q_t1 = data[hi][0]
        if quiet > LOCK_MAX_SPAN:
            fails += 1
            print(f"  {slot:7s} FAIL  locked t={q_t0:6.2f}-{q_t1:6.2f} hip travel "
                  f"<={LOCK_PATH_CAP:.2f} m for {quiet:.2f}s (> {LOCK_MAX_SPAN:.1f}s ref max)")

        # --- float / parked hover -------------------------------------------
        start = None; sh = None; prev = None
        for d in data:
            fy = min(d[FLY], d[FRY])
            if fy > FLOAT_LIMIT:
                if start is None:
                    start, sh = d[0], fy
                prev = d[0]
            elif start is not None:
                dur = prev - start
                if dur > HOVER_MAX_S and sh - fy < HOVER_BAND:
                    fails += 1
                    print(f"  {slot:7s} FAIL  parked hover {dur:.1f}s at {sh:.2f} m "
                          f"(t={start:.2f}-{prev:.2f})")
                start = None
        if start is not None:
            dur = prev - start
            last_fy = min(data[-1][FLY], data[-1][FRY])
            if dur > HOVER_MAX_S and sh - last_fy < HOVER_BAND:
                fails += 1
                print(f"  {slot:7s} FAIL  parked hover {dur:.1f}s at end of log")

        span = (max(d[BX] for d in data) - min(d[BX] for d in data),
                max(d[BZ] for d in data) - min(d[BZ] for d in data))
        net = math.dist((data[0][BX], data[0][BZ]), (data[-1][BX], data[-1][BZ]))
        print(f"  {slot:7s} ok   vis={n} cuts={len(ev)} bodySpan=({span[0]:5.2f},{span[1]:5.2f}) net={net:5.2f} m")

    # --- overlap --------------------------------------------------------------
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
                if math.dist((d[BX], d[BZ]), (B[bi][BX], B[bi][BZ])) < OVERLAP_D:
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
    if ref_path is None and EXIT_2_NO_REF:
        print("ERROR: no --ref=<log> supplied. Without a reference this gate "
              "cannot classify off-cut jumps as NEW vs pre-existing, so any "
              "PASS would be vacuous (it let 7 m teleports through once). "
              "Pass the canonical accepted reference, or set ALLOW_NOREF=1 "
              "for an explicitly ad-hoc exploration run.")
        sys.exit(2)
    ref = ref_tmax = None
    if ref_path:
        rr, _ = load(ref_path)
        ref = ref_jumps(rr, tmax)
        ref_tmax = max((d[0] for s in rr for d in rr[s]), default=None)
    total = sum(analyse(p, tmax, ref, ref_tmax) for p in args)
    sys.exit(1 if total else 0)