"""N2/N12 regression: repeated lanes-toggle presses are position-idempotent.

Consumes DANCE_TOGGLE_SPAM=N output emitted by LabBootstrap.LogToggleProbe:
    [toggle-probe] i=<idx> mode=<AuthoredTrack|FixedLane> slots=(group=(x,z);...)
Contract: within each mode, EVERY settled sample must share byte-identical per-group
coordinates regardless of intermediate press history (toggling cannot accumulate
drift), and exactly TWO legal modes must appear (N12 semantics). Pure-string parser
(no regex — immune to escape-layer corruption). Skips loudly when artifact absent.
"""
import os
import hashlib
import pytest

LOG = os.environ.get("DANCELAB_VERIFY_LOG", "")


def _parse_slots(blob):
    slots = {}
    for part in blob.split(";"):
        part = part.strip()
        if "=" not in part:
            continue
        name, val = part.split("=", 1)
        val = val.strip().strip("()")
        if name in ("na", "miss") or "," not in val:
            continue
        try:
            x, z = val.split(",", 1)
            slots[name.strip()] = (float(x), float(z))
        except ValueError:
            continue
    return slots


def _load(path):
    samples = []
    with open(path, errors="replace") as fh:
        for line in fh:
            tag = "[toggle-probe]"
            k = line.find(tag)
            if k < 0:
                continue
            rest = line[k + len(tag):].strip()
            fields = rest.split(" ")
            idx = None
            mode = None
            slot_blob = None
            for f in fields:
                if f.startswith("i="):
                    idx = int(f[2:])
                elif f.startswith("mode="):
                    mode = f[5:]
                elif f.startswith("slots="):
                    slot_blob = f[6:].strip().lstrip("(").rstrip(")")
            if idx is None or not mode or slot_blob is None:
                continue
            slots = _parse_slots(slot_blob)
            if slots:
                samples.append(dict(i=idx, mode=mode, slots=slots))
    return samples


def _require_log():
    if not LOG:
        pytest.skip("DANCELAB_VERIFY_LOG unset: run wine verify capture first")
    assert os.path.exists(LOG), f"log missing: {LOG}"


def test_same_mode_settles_byte_identical_regardless_of_press_history():
    _require_log()
    s = _load(LOG)
    assert len(s) >= 4, f"expected >=4 toggle-probe samples, got {len(s)}"
    by_mode = {}
    for smp in s:
        h = hashlib.sha256(repr(sorted(smp["slots"].items())).encode()).hexdigest()
        by_mode.setdefault(smp["mode"], set()).add(h)
    modes = set(by_mode)
    assert modes == {"AuthoredTrack", "FixedLane"}, (
        f"N12 two-mode semantics violated: probe logged modes {sorted(modes)}")
    for mode, hashes in sorted(by_mode.items()):
        assert len(hashes) == 1, (
            f"{mode}: toggling accumulated drift - {len(hashes)} distinct settled states")


def test_slot_group_population_stable_across_toggles():
    _require_log()
    s = _load(LOG)
    counts = {frozenset(smp["slots"]) for smp in s}
    assert len(counts) == 1, (
        f"slot population changed between flips: {[sorted(c) for c in counts]}")
