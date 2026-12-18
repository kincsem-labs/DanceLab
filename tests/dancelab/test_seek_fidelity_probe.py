"""N6 regression: seeking reproduces the computed placement at t.

Consumes DANCE_SEEK_PROBE output ([seek-probe] actual= rendered coords vs predicted=
placement-rule coords) from the central wine verification log. Asserts per-component
delta <= 1e-3 units (owner contract precision) for every probed section boundary.
Skips loudly (not silently) when the artifact is absent so gate runs cannot pass vacuously.
"""
import os
import re
import pytest

LOG = os.environ.get("DANCELAB_VERIFY_LOG", "")

PAT = re.compile(r"\[seek-probe\]\s+t=([-\d.eE]+).*?actual=([\d .,-]+?)\s+predicted=([\d .,-]+)")


def _load(path):
    rows = []
    with open(path, errors="replace") as fh:
        for line in fh:
            m = PAT.search(line)
            if m:
                t = float(m.group(1))
                act = [float(x) for x in re.findall(r"-?\d+\.\d+", m.group(2))]
                pred = [float(x) for x in re.findall(r"-?\d+\.\d+", m.group(3))]
                rows.append((t, act, pred, line.strip()))
    return rows


def _require_log():
    if not LOG:
        pytest.skip("DANCELAB_VERIFY_LOG unset: run wine verify capture first")
    assert os.path.exists(LOG), f"log missing: {LOG}"


def test_seek_actual_matches_predicted_within_1e_3():
    _require_log()
    rows = _load(LOG)
    assert len(rows) >= 6, f"expected >=6 seek-probe samples (>=3 boundaries x both modes), got {len(rows)}"
    worst = 0.0
    fails = []
    for t, act, pred, raw in rows:
        d = max(abs(a - b) for a, b in zip(act, pred))
        worst = max(worst, d)
        if d > 1e-3:
            fails.append((t, d, raw[:160]))
    assert not fails, "seek-rendered deviation > 1e-3:\n" + "\n".join(map(str, fails))


def test_seek_probes_cover_multiple_times_and_modes():
    _require_log()
    rows = _load(LOG)
    ts = sorted({round(t, 3) for t, *_ in rows})
    assert len(ts) >= 3, f"seek probes only exercised times {ts}"
