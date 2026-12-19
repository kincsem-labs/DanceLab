"""Calibration self-test for scripts/verify_physics_gate.py (Lane D harness).

The contract-P1 verification doctrine demands every gate demonstrate an
accepted-ref PASS and a known-bad FAIL BEFORE candidate verdicts count. No
wine capture of the spring pipeline exists yet (Lane C ships the emitter), so
this suite manufactures BOTH sides synthetically from the frozen diag schema
and proves the four modes are non-vacuous:

  good fixture   -> determinism / snap / envelope / hold ALL PASS
  bad-explode    -> snap safety FAILs (post-cut teleport class)
  bad-hold       -> hold freeze FAILs (jitter under held=1)
  bad-divergence -> determinism FAILs (first divergent row reported)
  missing-event-but-jump -> snap FAILs (uncovered teleport class)

Schema (frozen by manager; Lane C conforms):
  slot,t,spring_tag,bone_idx,x,y,z,phase,held      9 columns
  t,event,detail                                    EVENT rows, 3 columns

Env-gated real-capture tests consume $DANCE_PHYSICS_GATE_LOG when set and skip
LOUDLY when absent (in-body pytest.skip per house pattern -- never stacked
skipif with f-strings). Pure-python, stdlib only, no Unity/wine required.
"""
import json
import math
import os
import subprocess
import sys

import pytest

REPO = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))
GATE = os.path.join(REPO, "scripts", "verify_physics_gate.py")
ENVELOPES = os.path.join(REPO, "scratch", "physics_bench_envelopes.json")

GATE_LOG = os.environ.get("DANCE_PHYSICS_GATE_LOG", "")
GATE_ENV = os.environ.get("DANCE_PHYSICS_GATE_ENVELOPES", ENVELOPES)
DT = 1.0 / 60.0


def _require_log():
    if not GATE_LOG:
        pytest.skip("DANCE_PHYSICS_GATE_LOG unset: run wine physics capture first")
    assert os.path.exists(GATE_LOG), f"log missing: {GATE_LOG}"


# ---- fixture builders --------------------------------------------------------

HEADER = "slot,t,spring_tag,bone_idx,x,y,z,phase,held"


def write_capture(path, rows, events=()):
    """rows: (slot, t, tag, bone, (x,y,z), phase, held); events: (t, name, detail)."""
    with open(path, "w") as fh:
        fh.write(HEADER + "\n")
        for (slot, t, tag, bone, xyz, phase, held) in rows:
            fh.write("%s,%.4f,%s,%d,%.6f,%.6f,%.6f,%s,%d\n" % (
                slot, t, tag, bone, xyz[0], xyz[1], xyz[2], phase, held))
        for (t, ev, det) in events:
            fh.write("%.4f,%s,%s\n" % (t, ev, det))


def swing_chain(slot, tag, n_bones=3, base=(0.0, 1.2, 0.0), amp=0.05,
                freq=2.0, decay=0.9995, t0=0.0, n=None, phase="solve", held=0):
    """Near-sustained sinusoid chain: root at base, children offset along a
    swing. Decay defaults to ~0.97 per SECOND (0.9995/frame) so the swing is
    still alive deep into the settled window -- a dancer's secondary motion
    does not die in 2 s; fast-decay fixtures would measure a dead chain."""
    rows = []
    n = n if n is not None else int(6.0 / DT)
    for i in range(n):
        t = t0 + i * DT
        a = amp * (decay ** i) * math.sin(2 * math.pi * freq * t)
        b = 0.7 * a
        for k in range(n_bones):
            frac = (k + 1) / n_bones
            xyz = (base[0] + a * frac,
                   base[1] - 0.08 * (k + 1) + b * frac * 0.3,
                   base[2] + 0.5 * b * frac)
            rows.append((slot, t, tag, k, xyz, phase, held))
    return rows


def build_good_trace(tmpdir):
    """All gates must PASS: settled swings inside every committed envelope band,
    clean suppress events followed by continuous recovery, a byte-frozen hold."""
    rows = []
    chains = [
        ("S0", "Sp_He_Hair0_C_00", 3, (0.0, 1.55, 0.0), 0.06),
        ("S0", "Sp_Hi_Tail0_B_00", 2, (0.0, 0.95, -0.1), 0.12),
        ("S0", "Sp_Ch_Bust0_L_00", 2, (0.05, 1.3, 0.08), 0.02),
        ("S0", "Sp_Hi_MSkirt0_F_00", 3, (0.0, 0.8, 0.0), 0.15),
        ("S1", "Sp_He_Hair4_R_00", 2, (0.4, 1.5, 0.0), 0.05),
    ]
    for slot, tag, nb, base, amp in chains:
        rows.extend(swing_chain(slot, tag, n_bones=nb, base=base, amp=amp))
    # held window mid-trace: positions byte-frozen. Frozen coords are each
    # bone's REST position (swing sine is ~0 at t=3.0/3.5 for freq=2Hz), so
    # entering and leaving the hold are continuous -- the freeze check tests
    # held-to-held motion, not the transition seam.
    tail_base = (0.0, 0.95, -0.1)  # matches the Sp_Hi_Tail0_B_00 chain above
    t = 3.0
    while t <= 3.5 + 1e-9:
        for bone in range(2):
            frozen = (tail_base[0], tail_base[1] - 0.08 * (bone + 1), tail_base[2])
            rows.append(("S0", t, "Sp_Hi_Tail0_B_00", bone, frozen, "hold", 1))
        t += DT
    events = [(3.0, "spring-hold", ""), (3.5, "spring-release", ""),
              (4.0, "spring-suppress", ""), (5.0, "spring-suppress", "")]
    path = os.path.join(tmpdir, "good.csv")
    write_capture(path, rows, events)
    return path


def build_explode_trace(tmpdir):
    """Snap-unsafe: during the suppress window at t=4.0 one bone teleports >0.9 m."""
    rows = swing_chain("S0", "Sp_He_Hair0_C_00", n_bones=3, amp=0.06)
    boom_t = 4.0
    out = []
    for r in rows:
        slot, t, tag, bone, xyz, phase, held = r
        if abs(t - boom_t) < DT / 2 and bone == 2:
            xyz = (xyz[0] + 1.5, xyz[1], xyz[2])  # teleport class, one frame
        out.append((slot, t, tag, bone, xyz, phase, held))
    path = os.path.join(tmpdir, "explode.csv")
    write_capture(path, out, [(boom_t, "spring-suppress", "Sp_He_Hair0_C_00")])
    return path


def build_missing_event_trace(tmpdir):
    """No suppress event AT ALL, yet a sustained 1.2 m single-frame jump exists."""
    rows = swing_chain("S0", "Sp_He_Hair0_C_00", n_bones=3, amp=0.06)
    out = []
    displaced = False
    for (slot, t, tag, bone, xyz, phase, held) in rows:
        if bone == 1 and 4.0 <= t < 4.0 + DT:
            xyz = (xyz[0] + 1.2, xyz[1], xyz[2])
            displaced = True
        elif bone == 1 and displaced and t < 5.0:
            xyz = (xyz[0] + 1.2, xyz[1], xyz[2])  # stays displaced (real jump)
        out.append((slot, t, tag, bone, xyz, phase, held))
    path = os.path.join(tmpdir, "noevent.csv")
    write_capture(path, out, [])
    return path


def build_hold_jitter_trace(tmpdir):
    """Hold-freeze violation: held=1 rows wobble 5 mm/frame."""
    rows = swing_chain("S0", "Sp_He_Hair0_C_00", n_bones=2, amp=0.06,
                       n=int(2.0 * 60))
    out = list(rows)
    t = 2.5
    i = 0
    while t <= 3.5:
        wob = 0.005 if i % 2 == 0 else -0.005
        out.append(("S0", t, "Sp_He_Hair0_C_00", 0, (wob, 1.4, 0.0), "hold", 1))
        t += DT
        i += 1
    path = os.path.join(tmpdir, "holdjitter.csv")
    write_capture(path, out, [(2.5, "spring-hold", ""), (3.5, "spring-release", "")])
    return path


def build_det_pair(tmpdir, mutate_at=None, drop_last=False):
    """Identical captures; optional single-cell mutation and/or row drop."""
    rows = swing_chain("S0", "Sp_He_Hair0_C_00", n_bones=2, amp=0.06, n=400)
    pa = os.path.join(tmpdir, "det_a.csv")
    pb = os.path.join(tmpdir, "det_b.csv")
    write_capture(pa, rows, [])
    mutated = list(rows)
    if mutate_at is not None:
        slot, t, tag, bone, xyz, phase, held = mutated[mutate_at]
        mutated[mutate_at] = (slot, t, tag, bone,
                              (xyz[0] + 0.01, xyz[1], xyz[2]), phase, held)
    if drop_last:
        mutated = mutated[:-1]
    write_capture(pb, mutated, [])
    return pa, pb


# ---- CLI runner ------------------------------------------------------------------

def run_cli(*argv, expect=None):
    cmd = [sys.executable, GATE] + list(argv)
    p = subprocess.run(cmd, capture_output=True, text=True, timeout=180)
    if expect is not None:
        assert p.returncode == expect, (
            f"exit {p.returncode} != expected {expect}\n"
            f"cmd={cmd}\nstdout:\n{p.stdout}\nstderr:\n{p.stderr}")
    return p


# ---- synthetic calibration: GOOD passes everything ------------------------------

def test_good_trace_passes_snap_hold_env(tmp_path):
    path = build_good_trace(str(tmp_path))
    r = run_cli(f"--snap={path}", expect=0)
    assert "RESULT: PASS" in r.stdout, r.stdout
    r = run_cli(f"--hold={path}", expect=0)
    assert "RESULT: PASS" in r.stdout, r.stdout
    r = run_cli(f"--env={path}", f"--envelopes={GATE_ENV}", expect=0)
    assert "RESULT: PASS" in r.stdout, r.stdout + r.stderr


def test_good_trace_determinism_self_parity(tmp_path):
    pa, pb = build_det_pair(str(tmp_path))
    r = run_cli("--det", pa, pb, expect=0)
    assert "RESULT: PASS" in r.stdout, r.stdout


# ---- synthetic calibration: BAD fails the targeted mode --------------------------

def test_snap_mode_fails_post_cut_teleport(tmp_path):
    path = build_explode_trace(str(tmp_path))
    r = run_cli(f"--snap={path}", expect=1)
    assert "TELEPORT class" in r.stderr, r.stderr


def test_snap_mode_fails_missing_event_but_jump(tmp_path):
    path = build_missing_event_trace(str(tmp_path))
    r = run_cli(f"--snap={path}", expect=1)
    assert "missing-event-but-jump" in r.stderr, r.stderr


def test_snap_mode_accepts_continuous_suppression_recovery(tmp_path):
    """Recovery right after suppress must NOT trip the continuity leg."""
    rows = swing_chain("S0", "Sp_He_Hair0_C_00", n_bones=3, amp=0.06, n=360)
    path = str(tmp_path / "cont.csv")
    write_capture(path, rows, [(2.0, "spring-suppress", "Sp_He_Hair0_C_00")])
    r = run_cli(f"--snap={path}", expect=0)
    assert "RESULT: PASS" in r.stdout, r.stdout + r.stderr


def test_hold_mode_fails_jitter_under_hold(tmp_path):
    path = build_hold_jitter_trace(str(tmp_path))
    r = run_cli(f"--hold={path}", expect=1)
    assert "held bone MOVED" in r.stderr, r.stderr


def test_det_mode_reports_first_divergent_row(tmp_path):
    pa, pb = build_det_pair(str(tmp_path), mutate_at=50)
    r = run_cli("--det", pa, pb, expect=1)
    assert "row 51" in r.stderr, r.stderr  # 1-based row of the mutation
    assert "column mismatch" in r.stderr, r.stderr


def test_det_mode_flags_row_count_mismatch(tmp_path):
    pa, pb = build_det_pair(str(tmp_path), drop_last=True)
    r = run_cli("--det", pa, pb, expect=1)
    assert "row count mismatch" in r.stderr, r.stderr


def test_det_mode_tolerates_timestamp_jitter_within_tol(tmp_path):
    rows = swing_chain("S0", "Sp_He_Hair0_C_00", n_bones=2, amp=0.06, n=400)
    pa = str(tmp_path / "tt_a.csv")
    pb = str(tmp_path / "tt_b.csv")
    shifted = []
    for i, r in enumerate(rows):
        # wall-clock-ish jitter: sub-tolerance time shift on even rows
        t = r[1] + (0.01 if i % 2 == 0 else 0.0)
        shifted.append((r[0], t) + r[2:])
    write_capture(pa, rows, [])
    write_capture(pb, shifted, [])
    r = run_cli("--det", pa, pb, "--ttol=0.05", expect=0)
    assert "RESULT: PASS" in r.stdout, r.stdout + r.stderr


# ---- structural guards -------------------------------------------------------------

def test_corrupt_schema_exits_2(tmp_path):
    p = str(tmp_path / "bad.csv")
    with open(p, "w") as fh:
        fh.write(HEADER + "\n")
        fh.write("S0,0.1,tag,0,1.0,2.0\n")  # 6 columns: malformed
    r = run_cli(f"--snap={p}", expect=2)
    assert "ERROR" in r.stderr, r.stderr


def test_unknown_phase_exits_2(tmp_path):
    p = str(tmp_path / "ph.csv")
    with open(p, "w") as fh:
        fh.write(HEADER + "\n")
        for i in range(30):
            fh.write("S0,%.3f,Sp_He_Hair0_C_00,0,1.0,2.0,3.0,wibble,0\n" % (i / 60))
    r = run_cli(f"--snap={p}", expect=2)
    assert "unknown phase" in r.stderr, r.stderr


def test_vacuous_capture_exits_2(tmp_path):
    p = str(tmp_path / "tiny.csv")
    with open(p, "w") as fh:
        fh.write(HEADER + "\n")
        fh.write("S0,0.1,Sp_He_Hair0_C_00,0,1.0,2.0,3.0,solve,0\n")
    r = run_cli(f"--snap={p}", expect=2)
    assert "vacuous" in r.stderr, r.stderr


def test_no_mode_is_usage_error():
    r = run_cli(expect=2)
    assert r.returncode == 2


def test_env_rejects_unprovenanced_bound(tmp_path):
    """A numeric bound without provenance sources must exit 2, not silently pass."""
    env = {"classes": {"hair": {"lo_m": 0.0, "hi_m": 1.0},
                       "tail": {"wide_default": True},
                       "bust": {"wide_default": True},
                       "skirt": {"wide_default": True}}}
    p = str(tmp_path / "fake_env.json")
    with open(p, "w") as fh:
        json.dump(env, fh)
    cap = str(tmp_path / "cap.csv")
    write_capture(cap, swing_chain("S0", "Sp_He_Hair0_C_00",
                                   n_bones=3, amp=0.06, n=300), [])
    r = run_cli(f"--env={cap}", f"--envelopes={p}", expect=2)
    assert "provenance" in r.stderr, r.stderr


def test_env_mode_fails_dead_chain(tmp_path):
    """Injected-bad envelope case: zero-amplitude (dead-flat) chains must FAIL.

    Mirrors the historical dead-flat bug class (pre-rewrite damper pinned
    rotations toward identity, doc L28): every class liveness floor rejects it."""
    rows = []
    for slot, tag, nb, base in [("S0", "Sp_He_Hair0_C_00", 3, (0.0, 1.55, 0.0)),
                                ("S0", "Sp_Hi_Tail0_B_00", 2, (0.0, 0.95, -0.1)),
                                ("S0", "Sp_Ch_Bust0_L_00", 2, (0.05, 1.3, 0.08)),
                                ("S0", "Sp_Hi_MSkirt0_F_00", 3, (0.0, 0.8, 0.0))]:
        rows.extend(swing_chain(slot, tag, n_bones=nb, base=base, amp=0.0,
                                n=int(5.0 / DT)))
    cap = str(tmp_path / "dead.csv")
    write_capture(cap, rows, [])
    r = run_cli(f"--env={cap}", f"--envelopes={GATE_ENV}", expect=1)
    assert "outside envelope" in r.stderr, r.stderr
    assert "hair" in r.stderr and "skirt" in r.stderr, r.stderr


def test_committed_envelopes_have_provenance_and_sane_bands():
    with open(ENVELOPES) as fh:
        env = json.load(fh)
    for cls in ("hair", "tail", "bust", "skirt"):
        e = env["classes"][cls]
        assert e.get("wide_default") is False, f"{cls} unexpectedly wide-default"
        assert isinstance(e["lo_m"], float) and isinstance(e["hi_m"], float)
        assert 0.0 <= e["lo_m"] < e["hi_m"], f"{cls} band degenerate"
        prov = e.get("provenance") or {}
        srcs = prov.get("sources") or []
        assert len(srcs) >= 2, f"{cls} provenance must cite >=2 sources"
        joined = " ".join(srcs)
        assert ("overnight_physics_20261012.md" in joined
                or "physics_bench" in joined), (
            f"{cls} provenance does not cite UV2 bench evidence")


# ---- env-gated real capture (house skip pattern; loud, never vacuous) ---------------

def test_real_capture_snap_when_present():
    _require_log()
    r = run_cli(f"--snap={GATE_LOG}")
    assert r.returncode in (0, 1), f"gate crashed rc={r.returncode}: {r.stderr}"
    print(r.stdout)


def test_real_capture_hold_when_present():
    _require_log()
    r = run_cli(f"--hold={GATE_LOG}")
    assert r.returncode in (0, 1, 2), f"gate crashed rc={r.returncode}: {r.stderr}"


def test_real_capture_env_when_present():
    _require_log()
    r = run_cli(f"--env={GATE_LOG}", f"--envelopes={GATE_ENV}")
    assert r.returncode in (0, 1, 2), f"gate crashed rc={r.returncode}: {r.stderr}"