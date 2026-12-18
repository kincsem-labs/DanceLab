"""N6 regression: seeking reproduces exactly what continuous playback computed.

Consumes DANCE_SEEK_PROBE output emitted by LabBootstrap.LogSeekProbe. For each
target time the emitter measures the RENDERED pose twice under a frozen clock:

    [seekprobe] t=<t> pass=direct   act=<act> rendered=(slot=(x,y,z);...)
    [seekprobe] t=<t> pass=stepped  act=<act> rendered=(slot=(x,y,z);...)

pass=direct   -- driver.Seek(t) straight from idle (the scrubber's path, N6 fix).
pass=stepped  -- transport walked continuously into t with StepTo (what normal
                 playback computes), then the identical settled read.

Contract (owner goal 6 + completion contract): direct-vs-stepped rendered
coordinates must match within 1e-3 world units for every slot; act= proves both
passes truly sat at t when measured. The old rendered-vs-predicted comparison
was REMOVED because predicted values are stage-space formation targets while
rendered bodies carry anchor+clip contributions -- different spaces can never
satisfy 1e-3, so that comparison could only ever produce vacuous FAILs.

Two halves by design: synthetic tests (ALWAYS RUN) prove the checker fires on
real deltas and passes on clean pair data; real-log tests consume
$DANCELAB_VERIFY_LOG and skip loudly when absent (never pass vacuously).
Pure-string parsing (no regex -- immune to escape-layer corruption).
"""
import os

import pytest

LOG = os.environ.get("DANCELAB_VERIFY_LOG", "")
TOL = float(os.environ.get("DANCELAB_SEEK_TOL", "1e-3"))


def _parse_slots(blob):
    """slots blob -> {group: (x,y,z)}; tolerates na/miss and malformed parts."""
    slots = {}
    for part in blob.split(";"):
        part = part.strip()
        if "=" not in part:
            continue
        name, val = part.split("=", 1)
        name = name.strip()
        val = val.strip().strip("()")
        if name in ("na", "miss") or "," not in val:
            continue
        try:
            x, y, z = val.split(",", 2)
            slots[name] = (float(x), float(y), float(z))
        except ValueError:
            continue
    return slots


def _load_text(text):
    """-> list of dicts(t, pass, act, slots); one row per [seekprobe] line."""
    rows = []
    for line in text.splitlines():
        tag = "[seekprobe]"
        k = line.find(tag)
        if k < 0:
            continue
        rest = line[k + len(tag):].strip()
        t = None
        mode = None
        act = None
        slots = None
        for f in rest.split(" "):
            if f.startswith("t="):
                try:
                    t = float(f[2:])
                except ValueError:
                    t = None
            elif f.startswith("pass="):
                mode = f[5:]
            elif f.startswith("act="):
                try:
                    act = float(f[4:])
                except ValueError:
                    act = None
            elif f.startswith("rendered="):
                slots = _parse_slots(f[9:].strip().lstrip("(").rstrip(")"))
        if t is None or mode not in ("direct", "stepped") or not slots:
            continue
        rows.append(dict(t=t, mode=mode, act=act, slots=slots))
    return rows


def check(rows):
    """Predicate: returns list of human-readable violations ([] == clean)."""
    v = []
    pairs = {}
    for r in rows:
        pairs.setdefault(round(r["t"], 3), {})[r["mode"]] = r
    full = {t: p for t, p in pairs.items() if len(p) == 2}
    if len(full) < 3:
        v.append(f"expected >=3 fully-paired (direct+stepped) seek samples, got {len(full)} "
                 f"(rows={len(rows)}, times={sorted(pairs)})")
        return v
    for t, p in sorted(full.items()):
        d, s = p["direct"], p["stepped"]
        # frozen-clock proof: emission really happened at t on BOTH passes
        for name, r in (("direct", d), ("stepped", s)):
            if r["act"] is None or abs(r["act"] - t) > 0.005:
                v.append(f"t={t} pass={name}: measured at act={r['act']}, not t (clock not frozen?)")
        shared = sorted(set(d["slots"]) & set(s["slots"]))
        if not shared:
            v.append(f"t={t}: no common slots between passes ({sorted(d['slots'])} vs {sorted(s['slots'])})")
            continue
        worst = max(max(abs(a - b) for a, b in zip(d["slots"][g], s["slots"][g])) for g in shared)
        if worst > TOL:
            bad = [(g, round(max(abs(a - b) for a, b in zip(d["slots"][g], s["slots"][g])), 5))
                   for g in shared]
            v.append(f"t={t}: seek!=playback, worst delta {round(worst, 5)} > {TOL}; per-slot {bad}")
    return v


def _synth_line(t, mode, dz=0.0):
    slots = ";".join(
        f"{g}=({x:.4f},{y:.4f},{z + dz:.4f})"
        for g, x, y, z in [("center", 0.1, 0.75, 0.0), ("left1", -2.2, 0.84, 0.0),
                           ("right1", 2.2, 0.84, 0.0), ("left2", -4.4, 0.89, 0.0),
                           ("right2", 4.4, 0.75, 0.0)]
    )
    return f"[seekprobe] t={t:.2f} pass={mode} act={t:.2f} rendered=({slots})"


# ---- synthetic discriminators (always run, no env needed) -------------------

def test_synthetic_identical_pair_passes():
    lines = []
    for t in (20.1333, 27.0667, 60.0):
        lines += [_synth_line(t, "direct"), _synth_line(t, "stepped")]
    assert check(_load_text("\n".join(lines))) == []


def test_synthetic_sub_threshold_drift_is_clean():
    # two-pass jitter of 0.0005 m (below the 1e-3 contract floor) must PASS --
    # otherwise the gate fails on floating noise instead of real defects
    lines = []
    for t in (20.1333, 27.0667, 60.0):
        lines += [_synth_line(t, "direct"), _synth_line(t, "stepped", dz=0.0005)]
    assert check(_load_text("\n".join(lines))) == []


def test_synthetic_real_seek_glitch_fires():
    # classic owner-reported glitch signature: seek lands dancers a visible
    # distance off where playback had them (half a metre on left2)
    lines = []
    for t in (20.1333, 27.0667, 60.0):
        lines.append(_synth_line(t, "direct"))
        lines.append(_synth_line(t, "stepped"))
    lines[0] = _synth_line(20.1333, "direct", dz=0.5)  # glitch the first direct
    v = check(_load_text("\n".join(lines)))
    assert any("seek!=playback" in x for x in v), v


def test_synthetic_unfrozen_clock_fires():
    lines = [_synth_line(20.1333, "direct"), _synth_line(20.1333, "stepped"),
             _synth_line(27.0667, "direct"), _synth_line(27.0667, "stepped"),
             _synth_line(60.0, "direct"),
             "[seekprobe] t=60.00 pass=stepped act=57.43 rendered=(center=(0.1000,0.7500,0.0000);left1=(-2.2000,0.8400,0.0000);right1=(2.2000,0.8400,0.0000);left2=(-4.4000,0.8900,0.0000);right2=(4.4000,0.7500,0.0000);)"]
    v = check(_load_text("\n".join(lines)))
    assert any("not t (clock not frozen" in x for x in v), v


def test_synthetic_missing_pair_fires():
    lines = [_synth_line(20.1333, "direct"), _synth_line(20.1333, "stepped"),
             _synth_line(27.0667, "direct")]
    v = check(_load_text("\n".join(lines)))
    assert any("fully-paired" in x for x in v), v


# ---- real artifact (env-gated; loud skip, never vacuous) --------------------

def _require_log():
    if not LOG:
        pytest.skip("DANCELAB_VERIFY_LOG unset: run wine verify capture first")
    assert os.path.exists(LOG), f"log missing: {LOG}"


def test_seek_direct_matches_stepped_playback_within_contract_tolerance():
    _require_log()
    with open(LOG, errors="replace") as fh:
        v = check(_load_text(fh.read()))
    if v:
        raise AssertionError("; ".join(v))


def test_seek_probes_cover_multiple_section_times():
    _require_log()
    with open(LOG, errors="replace") as fh:
        rows = _load_text(fh.read())
    ts = sorted({round(r["t"], 3) for r in rows})
    assert len(ts) >= 3, f"seek probes only exercised times {ts}"