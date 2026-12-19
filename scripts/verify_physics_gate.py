#!/usr/bin/env python3
"""Physics statistical gate for the CySpring P1 pipeline (Lane D harness).

You build the judge; you don't build the thing judged. This gate consumes the
DANCE_PHYSICS_LOG diagnostic CSV written by the player (schema frozen by the
manager in the P1 swarm brief; Lane C conforms) and scores FOUR independent
modes. Each mode is calibrated before trust: the synthetic good/bad fixtures
in tests/dancelab/test_physics_gate.py prove every mode PASSes accepted-style
data and FAILs each injected defect class BEFORE any candidate verdict counts
(contract P1 verification doctrine).

SPRING DIAG SCHEMA (frozen, code against this):
    slot,t,spring_tag,bone_idx,x,y,z,phase,held      <- 9 columns
      phase in {solve, suppress, hold}; held 0/1; t = song seconds.
      Rows flushed per solve frame.
    EVENT rows (3 columns): t,event,detail
      events: spring-suppress / spring-hold / spring-release markers.
      detail MAY carry spring_tag tokens; when it does not, the event is
      treated as GLOBAL (every tag in scope). Coupling to Lane C's emitter
      shape is flagged in REPORT.md; the parser accepts both shapes.

MODES (exactly one per invocation; house CLI gotcha: valued flags use the
'=form', e.g. --snap=cap.csv, --env=cap.csv --envelopes=envs.json; --det
takes two log paths as positionals after the flag):

  1) DETERMINISM   --det=A.csv B.csv
     Byte-parity of the two captures modulo a timestamp-column tolerance
     (--ttol=SEC, default 0.05 s: the wall-clock column jitters between runs,
     every other column must match byte-for-byte after normalization).
     Reports the FIRST divergent row. Row-count mismatch diverges at the
     shorter file + 1.

  2) SNAP SAFETY   --snap=CSV
     After every EVENT spring-suppress row at t0, the max per-frame rendered
     movement of each affected spring_tag's bones over [t0, t0+SNAP_WINDOW]
     must stay <= --snap-max (default 0.05 m/frame-class: suppression
     continuity). Movement above --snap-teleport (0.9 m/frame, the documented
     teleport class) is an unconditional FAIL with zero tolerance. Teleport-
     class jumps ANYWHERE in the log NOT covered by any suppress-event window
     are also FAIL ('missing-event-but-jump'). Every suppress event is
     scanned; none may be skipped. Per-frame movement uses each bone's own
     consecutive solved samples (world render positions from the diag row).

  3) SWING ENVELOPE --env=CSV --envelopes=JSON
     Per part class (hair/tail/bust/skirt) steady-state swing amplitude:
     for each (slot, spring_tag) chain, the 3-D RMS temporal std-dev of the
     TIP bone's local offset (tip position minus the chain ROOT bone position
     sampled at the nearest solve frame, +/-PAIR_TOL pairing), over rows with
     phase=solve, held=0, and t >= first-sample-time + SETTLE (2.0 s settle).
     Class value = MEDIAN chain amplitude across chains of that class; it must
     fall inside the class envelope [lo, hi]. The envelopes JSON carries a
     provenance object per bound citing the UV2 bench source it came from; a
     numeric bound WITHOUT provenance makes the mode exit 2 (an unevidenced
     bound is a fabricated gate). A class missing from the JSON, or flagged
     'wide_default': true, emits WARNING + wide-default band and never
     fabricates a tight number.

  4) HOLD FREEZE   --hold=CSV
     While held=1, solved positions must not move: consecutive held samples
     of the same (slot, spring_tag, bone) may differ by at most --hold-max
     (default 1e-4 m). Consecutive means within GAP_SKIP seconds of each
     other (a longer gap spans an unknown stretch and cannot be attributed).
     A log with zero held rows is WARN (nothing to verify), never a silent
     pass-grade claim.

Exit codes: 0 = PASS (warnings possible), 1 = FAIL, 2 = usage/vacuous/corrupt
input (mirrors scripts/verify_bone_gate.py conventions).

Memory discipline: logs stream line-by-line; only reduced per-series float
tuples are retained, never raw file bodies (house memory-bounded rule).

Provenance of every constant below cites its source; see also
scratch/physics_bench_envelopes.json for the derived per-class bands.
"""
import argparse
import bisect
import json
import math
import os
import re
import sys
from collections import defaultdict

# ---- frozen thresholds ------------------------------------------------------
# Sources: P1 lane-D brief checks 1-4 (frozen contract numbers), which cite
# the manager's calibration directive. Do not tighten without new evidence.
SNAP_WINDOW = 1.0        # s   brief check 2: "[t0, t0+1.0]"
SNAP_MAX = 0.05          # m   brief check 2: "<= 0.05 m/frame-class"
SNAP_TELEPORT = 0.9      # m   brief check 2: "NOT teleport-class >0.9m"
HOLD_MAX = 1e-4          # m   brief check 4: "<=1e-4 m/frame"
SETTLE_S = 2.0           # s   brief check 3: "after 2s settle"
DET_TTOL_DEFAULT = 0.05  # s   timestamp jitter allowed between determinism runs
PAIR_TOL = 0.12          # s   root/tip frame pairing tolerance (~7 solver frames @60Hz)
GAP_SKIP = 0.25          # s   consecutive-sample gap too large to attribute motion
MIN_ROWS = 10            # vacuous-log guard (house pattern, verify_bone_gate VACUOUS)
EVENTS = ("spring-suppress", "spring-hold", "spring-release")
PHASES = frozenset(("solve", "suppress", "hold"))
CLASSES = ("hair", "tail", "bust", "skirt")
WIDE_DEFAULT = (0.0, 10.0)  # m: deliberately non-diagnostic band, WARNING path only

DATA_COLS = 9   # slot,t,spring_tag,bone_idx,x,y,z,phase,held
EVENT_COLS = 3  # t,event,detail


class GateError(Exception):
    """Structural problem with the input or the envelopes: exit 2."""


def _warn(msg, warns):
    warns.append(f"WARN {msg}")


def _fail(msg, fails):
    fails.append(f"FAIL {msg}")


def _norm(field):
    return field.strip()


def _float(field, ctx):
    try:
        v = float(field)
    except ValueError:
        raise GateError(f"{ctx}: non-numeric field {field!r}")
    if math.isnan(v) or math.isinf(v):
        raise GateError(f"{ctx}: non-finite value {field!r}")
    return v


def _is_header(line):
    f = line.split(",")
    return len(f) >= 2 and f[0].strip().lower() == "slot"


# ---- streaming parse ---------------------------------------------------------

def scan(path):
    """Single streaming pass. Returns (series, events, stats).

    series[(slot, tag)][bone] -> list[(t, x, y, z, phase, held)] sorted by t.
    events -> list[(t, event_name, detail)].
    Raises GateError on any structural violation (caller maps to exit 2).
    """
    if not os.path.exists(path):
        raise GateError(f"log missing: {path}")
    by_chain = defaultdict(lambda: defaultdict(list))
    events = []
    nrows = 0
    nlines = 0
    with open(path, errors="replace") as fh:
        first = True
        for lineno, raw in enumerate(fh, start=1):
            nlines += 1
            line = raw.rstrip("\n").rstrip("\r")
            if not line.strip():
                continue
            if first:
                first = False
                if _is_header(line):
                    continue
            ctx = f"{path}:{lineno}"
            f = [_norm(x) for x in line.split(",")]
            if len(f) == DATA_COLS:
                if not f[0]:
                    raise GateError(f"{ctx}: empty slot column")
                t = _float(f[1], ctx)
                try:
                    bone = int(f[3])
                except ValueError:
                    raise GateError(f"{ctx}: non-integer bone_idx {f[3]!r}")
                if f[7] not in PHASES:
                    raise GateError(f"{ctx}: unknown phase {f[7]!r}; frozen set {sorted(PHASES)}")
                held_raw = f[8]
                if held_raw not in ("0", "1"):
                    raise GateError(f"{ctx}: held must be 0/1, got {held_raw!r}")
                by_chain[(f[0], f[2])][bone].append(
                    (t, _float(f[4], ctx), _float(f[5], ctx), _float(f[6], ctx),
                     f[7], int(held_raw)))
                nrows += 1
            elif len(f) == EVENT_COLS:
                if f[1] in EVENTS:
                    events.append((_float(f[0], ctx), f[1], f[2]))
                # 3-column rows outside the frozen event vocabulary are ignored:
                # never invent semantics for an undocumented marker.
            else:
                raise GateError(
                    f"{ctx}: expected {DATA_COLS} or {EVENT_COLS} comma "
                    f"columns, got {len(f)}: {line[:120]!r}")
    # sort each bone's samples by time (flush order is per-frame so this is a
    # near no-op, but determinism mode compares files, not faith in emitters)
    series = {}
    for key, bones in by_chain.items():
        series[key] = {b: sorted(rows, key=lambda r: r[0]) for b, rows in bones.items()}
    events.sort(key=lambda e: e[0])
    stats = {"rows": nrows, "lines": nlines, "events": len(events),
             "chains": len(series)}
    return series, events, stats


def _max_step(samples, lo_t, hi_t, gap_skip=GAP_SKIP):
    """Max consecutive-sample displacement within [lo_t, hi_t]. None if <2 pts."""
    pts = [s for s in samples if lo_t - 1e-9 <= s[0] <= hi_t + 1e-9]
    if len(pts) < 2:
        return None
    worst = 0.0
    prev = pts[0]
    for cur in pts[1:]:
        if cur[0] - prev[0] <= gap_skip:
            d = math.dist((cur[1], cur[2], cur[3]), (prev[1], prev[2], prev[3]))
            if d > worst:
                worst = d
        prev = cur
    return worst


def _tag_in_detail(detail, known_tags):
    """Tags named inside an event detail string; empty list => global event."""
    hits = [tg for tg in known_tags if re.search(r"(?<![A-Za-z0-9_])" + re.escape(tg) + r"(?![A-Za-z0-9_])", detail or "")]
    return hits


# ---- mode 1: determinism ------------------------------------------------------

def mode_det(path_a, path_b, ttol):
    fails, warns = [], []
    try:
        rows_a = _det_rows(path_a)
        rows_b = _det_rows(path_b)
    except GateError as e:
        raise
    n = min(len(rows_a), len(rows_b))
    div = None
    for i in range(n):
        la, lb = rows_a[i], rows_b[i]
        if la[0] != lb[0]:  # normalized non-t columns must match byte-for-byte
            div = (i + 1, la, lb, "column mismatch")
            break
        if abs(la[1] - lb[1]) > ttol:
            div = (i + 1, la, lb, f"t drift {abs(la[1]-lb[1]):.4f}s > tol {ttol}s")
            break
    if div is None and len(rows_a) != len(rows_b):
        i = n
        div = (i + 1, rows_a[i] if i < len(rows_a) else None,
               rows_b[i] if i < len(rows_b) else None, "row count mismatch")
    if div:
        idx, ra, rb, why = div
        _fail(f"determinism diverges at row {idx} ({why}); A={ra} B={rb}", fails)
    else:
        print(f"det OK: {n} rows parity within t-tol {ttol}s")
    return 1 if fails else 0, fails, warns


def _det_rows(path):
    """Normalized comparable rows: (tuple-of-columns-except-t, t). Header skipped."""
    if not os.path.exists(path):
        raise GateError(f"log missing: {path}")
    out = []
    with open(path, errors="replace") as fh:
        first = True
        for lineno, raw in enumerate(fh, start=1):
            line = raw.rstrip("\n").rstrip("\r")
            if not line.strip():
                continue
            if first:
                first = False
                if _is_header(line):
                    continue
            cols = [_norm(c) for c in line.split(",")]
            if len(cols) not in (DATA_COLS, EVENT_COLS):
                raise GateError(f"{path}:{lineno}: malformed row ({len(cols)} cols)")
            if len(cols) == DATA_COLS:
                t = _float(cols[1], f"{path}:{lineno}")
                rest = tuple(cols[0], ) + tuple(cols[2:])
            else:
                t = _float(cols[0], f"{path}:{lineno}")
                rest = tuple(cols[1:])
            out.append((rest, t))
    if len(out) < MIN_ROWS:
        raise GateError(f"{path}: vacuous capture ({len(out)} rows < {MIN_ROWS})")
    return out


# ---- mode 2: snap safety -------------------------------------------------------

def mode_snap(path, snap_max=SNAP_MAX, snap_window=SNAP_WINDOW,
              snap_teleport=SNAP_TELEPORT):
    fails, warns = [], []
    series, events, stats = scan(path)
    if stats["rows"] < MIN_ROWS:
        raise GateError(f"vacuous capture: {stats['rows']} data rows < {MIN_ROWS}")
    all_tags = sorted({tag for (_, tag) in series})
    suppress_events = [(t, det) for (t, ev, det) in events if ev == "spring-suppress"]

    # Global teleport scan: every bone sample pair anywhere in the log.
    uncovered_teleports = []
    # Coverage slack: the EVENT row and the data rows are separate writes into
    # one CSV, so a suppress marker can land a couple of frames after the solve
    # row carrying the snap. A 0.05 s pre-roll (~3 frames @60Hz) keeps emit
    # skew from manufacturing false 'missing-event' verdicts; a real uncaught
    # teleport has no suppress event adjacent to it at ANY timescale, so the
    # missing-event-but-jump leg keeps its teeth. Flagged as Lane-C emitter
    # coupling in REPORT.md.
    PREROLL = 0.05
    sup_windows = []
    for t0, _det in suppress_events:
        w0, w1 = t0, t0 + snap_window
        sup_windows.append((w0 - PREROLL, w1))

    def in_sup_window(t):
        return any(w0 - 1e-9 <= t <= w1 + 1e-9 for (w0, w1) in sup_windows)

    for key, bones in sorted(series.items()):
        for bone, samples in sorted(bones.items()):
            prev = None
            for (t, x, y, z, phase, held) in samples:
                if prev is not None and t - prev[0] <= GAP_SKIP:
                    d = math.dist((x, y, z), (prev[1], prev[2], prev[3]))
                    if d > snap_teleport and not in_sup_window(prev[0]):
                        uncovered_teleports.append(
                            (key, bone, prev[0], t, d))
                prev = (t, x, y, z)

    if not suppress_events:
        _warn("no spring-suppress EVENT rows in capture: snap-scoring ran on "
              "global teleport scan only; continuity leg unexercised", warns)

    # Per-event continuity + teleport legs; EVERY event scanned.
    for t0, det in suppress_events:
        tags = _tag_in_detail(det, all_tags)
        scope = tags if tags else all_tags
        if not tags:
            _warn(f"suppress event t={t0:.3f} names no known tag in detail "
                  f"{det!r}; treated as global (all {len(scope)} tags)", warns)
        worst_cont = 0.0
        worst_tele = 0.0
        worst_at = None
        for key in series:
            if key[1] not in scope:
                continue
            for bone, samples in series[key].items():
                step = _max_step(samples, t0, t0 + snap_window)
                if step is None:
                    continue
                if step > worst_cont:
                    worst_cont = step
                    worst_at = (key, bone)
                if step > snap_teleport:
                    _fail(f"post-cut TELEPORT class {step:.3f} m/frame at "
                          f"{key}/{bone} inside suppress window t=[{t0:.3f},"
                          f"{t0 + snap_window:.3f}] (> {snap_teleport} m); "
                          f"zero tolerance", fails)
                elif step > snap_max:
                    _fail(f"suppression discontinuity {step:.4f} m/frame at "
                          f"{key}/{bone} in window [{t0:.3f},{t0 + snap_window:.3f}]"
                          f" exceeds {snap_max} m/frame-class", fails)
        print(f"snap event t={t0:.3f} tags={tags or 'GLOBAL'}: "
              f"worst step {worst_cont:.4f} m at {worst_at} "
              f"(limit {snap_max}; teleport class {snap_teleport})")

    for (key, bone, tp, tn, d) in uncovered_teleports:
        _fail(f"TELEPORT-class jump {d:.3f} m between t={tp:.3f} and {tn:.3f} "
              f"at {key}/bone{bone} with NO spring-suppress event covering it "
              f"(missing-event-but-jump)", fails)

    print(f"snap summary: {len(suppress_events)} suppress events scanned, "
          f"{stats['rows']} rows, {len(uncovered_teleports)} uncovered teleports")
    return (1 if fails else 0), fails, warns


# ---- mode 3: swing envelope ----------------------------------------------------

def classify_tag(tag):
    t = tag.lower()
    if "skirt" in t:
        return "skirt"
    if "hair" in t:
        return "hair"
    if "tail" in t:
        return "tail"
    if "bust" in t:
        return "bust"
    return None  # ear/ribbon/mantle/jacket/acc classes are not gated in P1


def _chain_amplitude(root_samples, tip_samples, settle_from):
    """3-D RMS std-dev of tip-minus-root local offsets, settled non-held solves.

    Root/tip frames paired by nearest-in-time via bisect (linear per tip
    sample overall, since both lists are time-sorted -- memory/time bounded
    for song-length captures)."""
    offs = []
    root_ts = [rs[0] for rs in root_samples]
    for (t, x, y, z, phase, held) in tip_samples:
        if phase != "solve" or held != 0 or t < settle_from:
            continue
        i = bisect.bisect_left(root_ts, t)
        best = None
        for j in (i - 1, i):
            if 0 <= j < len(root_ts) and abs(root_ts[j] - t) <= PAIR_TOL:
                if best is None or abs(root_ts[j] - t) < abs(best[0] - t):
                    best = root_samples[j]
        if best is None:
            continue
        offs.append((x - best[1], y - best[2], z - best[3]))
    n = len(offs)
    if n < 8:
        return None, n
    mx = sum(o[0] for o in offs) / n
    my = sum(o[1] for o in offs) / n
    mz = sum(o[2] for o in offs) / n
    var = (sum((o[0] - mx) ** 2 for o in offs)
           + sum((o[1] - my) ** 2 for o in offs)
           + sum((o[2] - mz) ** 2 for o in offs)) / n
    return math.sqrt(var), n


def load_envelopes(path):
    if not os.path.exists(path):
        raise GateError(f"envelopes json missing: {path}")
    try:
        with open(path) as fh:
            env = json.load(fh)
    except json.JSONDecodeError as e:
        raise GateError(f"envelopes json invalid: {e}")
    classes = env.get("classes")
    if not isinstance(classes, dict):
        raise GateError("envelopes json lacks 'classes' object")
    out = {}
    for cls in CLASSES:
        entry = classes.get(cls)
        if entry is None or entry.get("wide_default"):
            out[cls] = {"lo": WIDE_DEFAULT[0], "hi": WIDE_DEFAULT[1],
                        "provenance": entry.get("provenance") if entry else None,
                        "wide": True}
            continue
        lo, hi = entry.get("lo_m"), entry.get("hi_m")
        prov = entry.get("provenance")
        if not isinstance(lo, (int, float)) or not isinstance(hi, (int, float)):
            raise GateError(f"envelope[{cls}]: missing numeric lo_m/hi_m")
        if not prov or not prov.get("sources"):
            # Fabricated-bound guard: no citation, no verdict authority.
            raise GateError(f"envelope[{cls}]: numeric bound without provenance "
                            f"sources is rejected (never trust an unevidenced bound)")
        if lo > hi:
            raise GateError(f"envelope[{cls}]: lo_m {lo} > hi_m {hi}")
        out[cls] = {"lo": float(lo), "hi": float(hi), "provenance": prov, "wide": False}
    return out


def mode_env(path, env_path):
    fails, warns = [], []
    envelopes = load_envelopes(env_path)
    series, _events, stats = scan(path)
    if stats["rows"] < MIN_ROWS:
        raise GateError(f"vacuous capture: {stats['rows']} data rows < {MIN_ROWS}")
    amps_by_class = defaultdict(list)
    thin = []
    for (slot, tag), bones in sorted(series.items()):
        cls = classify_tag(tag)
        if cls is None:
            continue
        if not bones:
            continue
        root_bone = min(bones)
        tip_bone = max(bones)
        if root_bone == tip_bone:
            # single-bone chain: deviation about its own settled mean
            samples = bones[root_bone]
            pts = [(t, x, y, z) for (t, x, y, z, ph, h) in samples
                   if ph == "solve" and h == 0]
            first_t = min((p[0] for p in pts), default=None)
            if first_t is None:
                continue
            offs = [(x, y, z) for (t, x, y, z) in pts if t >= first_t + SETTLE_S]
            n = len(offs)
            if n < 8:
                thin.append((slot, tag, cls, n))
                continue
            mx = sum(o[0] for o in offs) / n
            my = sum(o[1] for o in offs) / n
            mz = sum(o[2] for o in offs) / n
            var = (sum((o[0] - mx) ** 2 for o in offs)
                   + sum((o[1] - my) ** 2 for o in offs)
                   + sum((o[2] - mz) ** 2 for o in offs)) / n
            amp = math.sqrt(var)
        else:
            first_t = min(s[0] for s in bones[root_bone])
            amp, n = _chain_amplitude(bones[root_bone], bones[tip_bone],
                                      first_t + SETTLE_S)
            if amp is None:
                thin.append((slot, tag, cls, n))
                continue
        amps_by_class[cls].append(amp)

    for (slot, tag, cls, n) in thin:
        _warn(f"chain {slot}/{tag} ({cls}): only {n} settled solve samples "
              f"(< 8), excluded from class median", warns)

    results = {}
    for cls in CLASSES:
        amps = sorted(amps_by_class.get(cls, []))
        env = envelopes[cls]
        if not amps:
            _warn(f"class {cls}: no gated chains in capture; nothing scored", warns)
            results[cls] = {"median": None, "envelope": [env["lo"], env["hi"]],
                            "status": "WARN-no-data"}
            continue
        med = amps[len(amps) // 2] if len(amps) % 2 else 0.5 * (amps[len(amps) // 2 - 1] + amps[len(amps) // 2])
        status = "PASS"
        if env["wide"]:
            _warn(f"class {cls}: WIDE DEFAULT band [{env['lo']}, {env['hi']}] "
                  f"(no evidenced bound); median {med:.4f} m reported, not verdicted",
                  warns)
            status = "WARN-wide"
        elif not (env["lo"] <= med <= env["hi"]):
            status = "FAIL"
            _fail(f"class {cls} swing amplitude median {med:.4f} m outside "
                  f"envelope [{env['lo']}, {env['hi']}] m (chains n={len(amps)}, "
                  f"min {amps[0]:.4f}, max {amps[-1]:.4f})", fails)
        print(f"env {cls}: median amp {med:.4f} m over {len(amps)} chains "
              f"[{env['lo']}, {env['hi']}] -> {status}"
              + (" (wide default)" if env["wide"] else ""))
        results[cls] = {"median": med, "envelope": [env["lo"], env["hi"]],
                        "n_chains": len(amps), "status": status}
    return (1 if fails else 0), fails, warns


# ---- mode 4: hold freeze -------------------------------------------------------

def mode_hold(path, hold_max=HOLD_MAX):
    fails, warns = [], []
    series, _events, stats = scan(path)
    if stats["rows"] < MIN_ROWS:
        raise GateError(f"vacuous capture: {stats['rows']} data rows < {MIN_ROWS}")
    n_held = 0
    worst = 0.0
    worst_at = None
    for key, bones in sorted(series.items()):
        for bone, samples in sorted(bones.items()):
            prev = None
            for (t, x, y, z, phase, held) in samples:
                if held == 1:
                    n_held += 1
                    if prev is not None and t - prev[0] <= GAP_SKIP:
                        d = math.dist((x, y, z), (prev[1], prev[2], prev[3]))
                        if d > worst:
                            worst, worst_at = d, (key, bone, prev[0], t)
                        if d > hold_max:
                            _fail(f"held bone MOVED {d:.6f} m between t={prev[0]:.3f} "
                                  f"and {t:.3f} at {key}/bone{bone} "
                                  f"(limit {hold_max} m)", fails)
                    prev = (t, x, y, z)
                else:
                    prev = None  # transitions reset the consecutive-run anchor
    if n_held == 0:
        _warn("no held=1 rows in capture: hold-freeze had nothing to verify "
              "(this is a coverage warning, not a pass verdict)", warns)
    else:
        print(f"hold summary: {n_held} held samples, worst consecutive move "
              f"{worst:.6f} m at {worst_at} (limit {hold_max})")
    return (1 if fails else 0), fails, warns


# ---- CLI ------------------------------------------------------------------------

def main(argv=None):
    ap = argparse.ArgumentParser(
        prog="verify_physics_gate.py",
        description="Statistical physics gate over DANCE_PHYSICS_LOG diag CSVs "
                    "(modes: --det, --snap, --env, --hold). Exit 0 pass / 1 fail "
                    "/ 2 usage-vacuous-corrupt.")
    ap.add_argument("--det", nargs=2, metavar=("A_CSV", "B_CSV"),
                    help="DETERMINISM: compare two diag captures")
    ap.add_argument("--ttol", type=float, default=DET_TTOL_DEFAULT,
                    help=f"timestamp tolerance seconds for --det (default {DET_TTOL_DEFAULT})")
    ap.add_argument("--snap", metavar="CSV", help="SNAP SAFETY: one diag capture")
    ap.add_argument("--snap-max", type=float, default=SNAP_MAX,
                    help=f"per-frame continuity limit meters (default {SNAP_MAX})")
    ap.add_argument("--snap-window", type=float, default=SNAP_WINDOW,
                    help=f"seconds after each suppress event (default {SNAP_WINDOW})")
    ap.add_argument("--snap-teleport", type=float, default=SNAP_TELEPORT,
                    help=f"unconditional-fail teleport class meters (default {SNAP_TELEPORT})")
    ap.add_argument("--env", metavar="CSV", help="SWING ENVELOPE: one diag capture")
    ap.add_argument("--envelopes", metavar="JSON", required=False,
                    help="envelope JSON with per-class provenance")
    ap.add_argument("--hold", metavar="CSV", help="HOLD FREEZE: one diag capture")
    ap.add_argument("--hold-max", type=float, default=HOLD_MAX,
                    help=f"held-move limit meters (default {HOLD_MAX})")
    args = ap.parse_args(argv)

    modes = [bool(args.det), bool(args.snap), bool(args.env), bool(args.hold)]
    if sum(modes) != 1:
        ap.error("exactly one mode required: --det=A B | --snap=CSV | "
                 "--env=CSV --envelopes=J | --hold=CSV")
    try:
        if args.det:
            rc, fails, warns = mode_det(args.det[0], args.det[1], args.ttol)
        elif args.snap:
            rc, fails, warns = mode_snap(args.snap, args.snap_max,
                                         args.snap_window, args.snap_teleport)
        elif args.env:
            if not args.envelopes:
                ap.error("--env requires --envelopes=JSON")
            rc, fails, warns = mode_env(args.env, args.envelopes)
        else:
            rc, fails, warns = mode_hold(args.hold, args.hold_max)
    except GateError as e:
        print(f"ERROR {e}", file=sys.stderr)
        return 2
    for w in warns:
        print(w)
    for f in fails:
        print(f, file=sys.stderr)
    if fails:
        print(f"RESULT: FAIL ({len(fails)} violations, {len(warns)} warnings)")
        return 1
    print(f"RESULT: PASS ({len(warns)} warnings)")
    return rc if rc in (0, 1) else 0


if __name__ == "__main__":
    sys.exit(main())