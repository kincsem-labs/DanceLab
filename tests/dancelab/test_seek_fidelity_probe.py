"""N6 regression: seeking reproduces the computed placement at t.

Consumes DANCE_SEEK_PROBE output emitted by LabBootstrap.LogSeekProbe: paired lines per
sample -- rendered=(group=(x,y,z);...) then predicted=(group=(px,pz)|na|miss;...). Compares
RENDERED x/z to PREDICTED x/z (Y is authored-body height, no stage-space counterpart).
Pure-string parser (no regex -- immune to escape-layer corruption). Threshold default
1e-3 per owner contract, override via DANCELAB_SEEK_TOL for calibrated runs. Skips loudly
when artifact absent so gate runs cannot pass vacuously.
"""
import os
import pytest

LOG = os.environ.get("DANCELAB_VERIFY_LOG", "")
TOL = float(os.environ.get("DANCELAB_SEEK_TOL", "1e-3"))


def _parse_slots(blob, want_n):
    out = {}
    for part in blob.split(";"):
        part = part.strip()
        if "=" not in part:
            continue
        name, val = part.split("=", 1)
        name = name.strip()
        if name in ("na", "miss"):
            continue
        vals = [v for v in val.strip().strip("()").split(",")]
        if len(vals) < want_n:
            continue
        try:
            out[name] = tuple(float(v) for v in vals[:want_n])
        except ValueError:
            continue
    return out


def _pairs(path):
    rows = []
    pending = None
    with open(path, errors="replace") as fh:
        for line in fh:
            tag = "[seek-probe]"
            k = line.find(tag)
            if k < 0:
                continue
            rest = line[k + len(tag):].strip()
            fields = rest.split(" ")
            t = None
            kind = None
            blob = None
            for f in fields:
                if f.startswith("t="):
                    try:
                        t = float(f[2:])
                    except ValueError:
                        pass
                elif f.startswith("actual="):
                    pass
                elif f.startswith("rendered="):
                    kind = "r"; blob = f[9:].strip().lstrip("(").rstrip(")")
                elif f.startswith("predicted="):
                    kind = "p"; blob = f[10:].strip().lstrip("(").rstrip(")")
            if t is None or blob is None:
                continue
            if kind == "r":
                pending = dict(t=t, rendered=_parse_slots(blob, 3))
            elif kind == "p" and pending is not None and abs(t - pending["t"]) < 0.05:
                pred = _parse_slots(blob, 2)
                shared = sorted(set(pending["rendered"]) & set(pred))
                if shared:
                    # rendered triple is (x, y-body-height, z); predicted pair is (x, z).
                    # Compare like-for-like: x <-> x and z <-> z, never height vs depth.
                    rows.append(dict(t=pending["t"], groups=shared,
                                     act={g: (pending["rendered"][g][0], pending["rendered"][g][2]) for g in shared},
                                     pred={g: pred[g] for g in shared}))
                pending = None
    return rows


def _require_log():
    if not LOG:
        pytest.skip("DANCELAB_VERIFY_LOG unset: run wine verify capture first")
    assert os.path.exists(LOG), f"log missing: {LOG}"


def test_seek_rendered_matches_predicted_within_contract_tolerance():
    _require_log()
    rows = _pairs(LOG)
    assert len(rows) >= 3, f"expected >=3 paired seek samples, got {len(rows)}"
    fails = []
    for r in rows:
        for g in r["groups"]:
            d = max(abs(a - b) for a, b in zip(r["act"][g], r["pred"][g]))
            if d > TOL:
                fails.append((round(r["t"], 2), g, round(d, 5)))
    if fails:
        raise AssertionError(f"{len(fails)} component deviations > {TOL}: " + "; ".join(map(str, fails[:12])))


def test_seek_probes_cover_multiple_times():
    _require_log()
    rows = _pairs(LOG)
    ts = sorted({round(r["t"], 3) for r in rows})
    assert len(ts) >= 3, f"seek probes only exercised times {ts}"
