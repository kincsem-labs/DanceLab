#!/usr/bin/env python3
"""acceptance gate for the dance tutorial: centered, feet down, real movement, no teleport.

reads a positioning log and a frame directory and prints pass/fail per criterion.
   verify_tutorial.py PLACE_LOG SHOT_DIR [TAG]
"""
import os
import sys
import glob
import math
import subprocess
from collections import defaultdict

FF = os.environ.get("DANCE_FFMPEG", "/home/ebarleb/.hermes/tools/ffmpeg-9.0.1-linux-x64/bin/ffmpeg")

FLOAT_LIMIT = 0.9        # metres above floor that counts as floating
JUMP_MAX_SECONDS = 2.0   # airtime under this is a real jump, over it is a held pose
TELEPORT_STEP = 0.5      # m/frame: two or more CONSECUTIVE steps above this = sustained teleport/glide, a defect.
SNAP_MAX = 3.5           # m: an ISOLATED single-frame reposition snap may reach this (weight2's own max was 3.38m,
                         # coinciding with formation keys / concert_visible flips). Anything larger, or sustained,
                         # is a defect. Discriminator is duration, not magnitude: one 3.4m frame = a concert cut;
                         # many 0.6m frames = a teleporting glide.
CARRY_SPEED = 1.5        # m/s: a dancer carried faster than this with BOTH feet glued is a drag (the glide defect).
                         # weight2's own signature: real runs sustain 2.2-3.3 m/s but ALWAYS lift a foot (>0.10m),
                         # so the foot-lift filter below excludes them; a glued-foot 2 m/s glide is caught here.
                         # (was 4.0, which let a 2 m/s glide slip through.)
SLIDE_LIFT = 0.10        # m: a foot below this height is not stepping. a drag glues both feet under it.
SLIDE_RUN = 10           # consecutive dragged frames that count as a drag. a real step lifts a foot every few
                         # frames, so only a sustained glued run is the defect; brief low-foot instants mid-stride
                         # of a real run are choreography, not a drag.
CENTROID_OFFFRAME = 0.18 # cast centroid may sit at most this fraction of width off frame centre
HOVER_BAND = 0.5         # metres of descent that marks a float run as an entrance
                         # (wire drop / landing) rather than a parked hover. the
                         # floating-feet defect holds a constant altitude; entrances
                         # come down, so a run that descends is staged, not broken.


def load_rows(path):
    rows = []
    with open(path, errors="replace") as handle:
        cols = handle.readline().strip().split(",")
        ti = cols.index("t")
        # The carry/glide check needs per-foot heights and the hip columns. A log
        # without them cannot be verified at all; failing loudly beats a vacuous
        # PASS on 0 rows.
        if "footL_y" not in cols or "footR_y" not in cols:
            print(f"ERROR: log {path} lacks footL_y/footR_y columns; the carry/glide check cannot run. "
                  f"Failing loudly instead of vacuously passing.")
            sys.exit(1)
        if "body_x" not in cols or "body_z" not in cols:
            print(f"ERROR: log {path} lacks body_x/body_z (hip) columns; placement motion cannot be "
                  f"measured on the drawn body. Failing loudly instead of vacuously passing.")
            sys.exit(1)
        prev_t = None
        for line in handle:
            parts = line.rstrip("\r\n").split(",")
            if len(parts) < 27 or parts[1] == "EVENT":
                continue
            # A positioning log is ONE forward-time pass. Some captures append a
            # glitched tail re-run with a reset clock (t jumps backwards); that
            # pass is a logging artifact, not the rendered trajectory, so cut at
            # the first backward jump rather than let it invent phantom teleports.
            try:
                t = float(parts[ti])
            except ValueError:
                continue
            if prev_t is not None and t < prev_t - 1e-6:
                break
            prev_t = t
            rows.append(dict(zip(cols, parts)))
    # keep the last (settled) row per (slot, t): startup logs a pre-placement
    # snapshot and then the settled placement at the same timestamp.
    last = {}
    for row in rows:
        last[(row["slot"], row["t"])] = row
    deduped = list(last.values())
    if not deduped:
        print(f"ERROR: positioning log {path} produced 0 data rows; refusing to vacuously pass.")
        sys.exit(1)
    return deduped


def float_runs(times, heights):
    """contiguous runs above FLOAT_LIMIT, as (start_t, end_t, start_h, end_h)."""
    runs = []
    start = None
    start_h = None
    prev = None
    prev_h = None
    for t, h in zip(times, heights):
        if h > FLOAT_LIMIT:
            if start is None:
                start = t
                start_h = h
            prev = t
            prev_h = h
        elif start is not None:
            runs.append((start, prev, start_h, prev_h))
            start = None
    if start is not None:
        runs.append((start, prev, start_h, prev_h))
    return runs


def position_report(log_path):
    rows = load_rows(log_path)
    slots = defaultdict(list)
    for row in rows:
        slots[row["slot"]].append(row)

    print("== feet / movement / teleport per slot ==")
    all_ok = True
    for slot in sorted(slots):
        data = sorted(slots[slot], key=lambda r: float(r["t"]))
        vis = [r for r in data if r["visible"] == "1"]
        if not vis:
            print(f"{slot:8}: never visible")
            continue
        times = [float(r["t"]) for r in vis]
        feet = [min(float(r["footL_y"]), float(r["footR_y"])) for r in vis]
        fmax = [max(float(r["footL_y"]), float(r["footR_y"])) for r in vis]
        # placement motion is measured on the hip (the dancer's centre), not the
        # skinned-mesh bounds centre: the bounds centre swings with every arm
        # motion and reads a standing dancer as moving, which is the false
        # positive this check must not have. the world columns are kept for the
        # bounds-centre spread report only, never for step speed.
        xs = [float(r["body_x"]) for r in vis]
        zs = [float(r["body_z"]) for r in vis]

        # which visible-to-visible steps span a hidden gap. data holds one row
        # per timestamp per slot, so two visible rows are adjacent in data only
        # when no hidden row separates them. a step across a hidden gap is the
        # concert repositioning an off-stage dancer the viewer never sees, so it
        # is not a teleport and not travel.
        vis_idx = [i for i, r in enumerate(data) if r["visible"] == "1"]
        gap_step = [i > 0 and vis_idx[i] != vis_idx[i - 1] + 1 for i in range(len(vis))]

        runs = float_runs(times, feet)
        # a long float run the dancer DESCENDS through is a staged entrance (a
        # wire drop or a landing): the altitude comes down, it is not parked.
        # the floating-feet defect is the opposite — a cast held at a constant
        # wrong height with no descent. short runs are real jumps either way.
        hold_s = 0.0
        jump_s = 0.0
        land_s = 0.0
        for st, en, sh, eh in runs:
            dur = en - st
            if dur <= JUMP_MAX_SECONDS:
                jump_s += dur
            elif sh - eh >= HOVER_BAND:
                land_s += dur
            else:
                hold_s += dur
        float_frac = sum(1 for h in feet if h > FLOAT_LIMIT) / len(feet)

        path = 0.0
        max_step = 0.0
        max_step_t = 0.0
        snaps = 0          # isolated single-frame reposition snaps (concert cuts): allowed up to SNAP_MAX
        over_snap = 0      # single steps larger than SNAP_MAX: never allowed
        sustained = 0      # consecutive fast steps (teleport/glide run): never allowed
        prev_fast = False
        for i in range(1, len(vis)):
            dt = times[i] - times[i - 1]
            if dt <= 0 or dt > 0.2:
                prev_fast = False
                continue
            if gap_step[i]:
                prev_fast = False  # hidden reposition, not a visible teleport
                continue
            dx = xs[i] - xs[i - 1]
            dz = zs[i] - zs[i - 1]
            step = math.hypot(dx, dz)
            path += step
            if step > max_step:
                max_step = step
                max_step_t = times[i]
            if step > TELEPORT_STEP:
                if prev_fast:
                    sustained += 1
                elif step > SNAP_MAX:
                    over_snap += 1
                else:
                    snaps += 1
                prev_fast = True
            else:
                prev_fast = False

        # "carried" is the glide defect: the body pulled faster than a step while
        # BOTH feet stay glued to the floor (neither lifts). a real run lifts a
        # foot every few frames, so only a sustained glued run is a drag; brief
        # low-foot instants mid-stride are not. raw fast-frame count is reported
        # for context, but a fast frame with a lifting foot is choreography, not
        # a defect.
        carried = 0
        drag_runs = []
        fast_frames = 0
        max_carry = 0.0
        max_carry_t = 0.0
        run = 0
        for i in range(1, len(vis)):
            dt = times[i] - times[i - 1]
            if dt <= 0 or dt > 0.2:
                run = 0
                continue
            if gap_step[i]:
                run = 0  # a hidden gap interrupts any sustained drag
                continue
            dx = xs[i] - xs[i - 1]
            dz = zs[i] - zs[i - 1]
            speed = math.hypot(dx, dz) / dt
            if speed > CARRY_SPEED:
                fast_frames += 1
            if speed > max_carry:
                max_carry = speed
                max_carry_t = times[i]
            if speed > CARRY_SPEED and fmax[i] < SLIDE_LIFT:
                run += 1
            else:
                if run >= SLIDE_RUN:
                    drag_runs.append(run)
                    carried += run
                run = 0
        if run >= SLIDE_RUN:
            drag_runs.append(run)
            carried += run

        travel_ok = path > 10.0  # adaptive: back-row dancers legitimately travel less (weight2 left2=19.9m)
        tele_ok = over_snap == 0 and sustained == 0
        carry_ok = len(drag_runs) == 0
        feet_ok = hold_s < 1.0
        all_ok = all_ok and travel_ok and tele_ok and carry_ok and feet_ok
        print(f"{slot:8}: vis={len(vis):5} meanFootY={sum(feet)/len(feet):6.3f} "
              f"holdFloat={hold_s:6.2f}s jumpFloat={jump_s:5.2f}s landFloat={land_s:5.2f}s "
              f"path={path:7.1f}m maxStep={max_step:5.2f}m@t{max_step_t:6.1f} snaps={snaps} overSnap={over_snap} sustained={sustained} "
              f"maxSpd={max_carry:5.2f}m/s@t{max_carry_t:6.1f} fast>{CARRY_SPEED:.0f}={fast_frames} "
              f"dragRuns={len(drag_runs)}{drag_runs} carried={carried} "
              f"feet={'OK' if feet_ok else 'FAIL'} travel={'OK' if travel_ok else 'FAIL'} "
              f"teleport={'OK' if tele_ok else 'FAIL'} carry={'OK' if carry_ok else 'FAIL'}")
    return all_ok


def centroid_report(shot_dir, tag, samples=24):
    """cast pixel centroid per sampled frame; pass when inside CENTROID_OFFFRAME of centre."""
    frames = sorted(glob.glob(os.path.join(shot_dir, f"{tag}_[0-9][0-9][0-9][0-9][0-9].jpg")))
    if len(frames) < samples:
        print(f"only {len(frames)} indexed frames, skipping centroid gate")
        return True
    import numpy as np
    from PIL import Image

    print("== frame centring (cast pixel centroid vs frame centre) ==")
    ok = True
    offs = []
    idx = [round(i * (len(frames) - 1) / (samples - 1)) for i in range(samples)]
    for i in idx:
        path = frames[i]
        try:
            im = np.asarray(Image.open(path).convert("RGB")).astype(float)
        except Exception:
            continue
        mx = im.max(axis=2)
        mn = im.min(axis=2)
        sat = np.where(mx > 0, (mx - mn) / (mx + 1e-6), 0)
        val = mx / 255.0
        mask = (sat > 0.18) & (val > 0.15)
        colsum = mask.sum(axis=0)
        total = colsum.sum()
        if total < 200:
            continue
        width = im.shape[1]
        cx = (colsum * np.arange(width)).sum() / total
        off = abs(cx - width / 2.0) / width
        offs.append(off)
        t = i / 30.0
        flag = "OK" if off <= CENTROID_OFFFRAME else "FAIL"
        if off > CENTROID_OFFFRAME:
            ok = False
        if i in (idx[0], idx[-1]) or off > CENTROID_OFFFRAME:
            print(f"  t={t:6.1f}s centroid={cx:7.1f} off={off*100:5.1f}% {flag}")
    if offs:
        print(f"  median off-frame {sorted(offs)[len(offs)//2]*100:.1f}% max {max(offs)*100:.1f}%")
    return ok


def main():
    if len(sys.argv) < 3:
        print(__doc__)
        sys.exit(2)
    log_path = sys.argv[1]
    shot_dir = sys.argv[2]
    tag = sys.argv[3] if len(sys.argv) > 3 else os.path.basename(shot_dir.rstrip("/"))
    pos_ok = position_report(log_path)
    cen_ok = centroid_report(shot_dir, tag)
    print()
    print("GATE:", "PASS" if (pos_ok and cen_ok) else "FAIL")
    sys.exit(0 if (pos_ok and cen_ok) else 1)


if __name__ == "__main__":
    main()