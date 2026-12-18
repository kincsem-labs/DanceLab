"""N2/N12 regression: repeated lanes-toggle presses are position-idempotent.

Consumes DANCE_TOGGLE_SPAM=N output ([toggle-probe] lines) from the central wine log.
Contract: after each flip settles, the set of per-slot rendered positions must return to
the SAME state when the press count returns to the same parity/mode — i.e. spamming the
button cannot accumulate drift. Strict: byte-identical coordinate tuples per slot index.
"""
import os
import re
import hashlib
import pytest

LOG = os.environ.get("DANCELAB_VERIFY_LOG", "")

PAT = re.compile(r"\[toggle-probe\]\s+i=(\d+)\s+mode=(\w+)")
SLOT = re.compile(r"slot=\(([-\d.eE]+),([-\d.eE]+)\)")


def _load(path):
    samples = {}
    cur = None
    with open(path, errors="replace") as fh:
        for line in fh:
            m = PAT.search(line)
            if m:
                cur = dict(i=int(m.group(1)), mode=m.group(2), slots={})
                continue
            if cur is not None:
                pts = SLOT.findall(line)
                if pts:
                    for j, (x, z) in enumerate(pts):
                        cur["slots"][j] = (float(x), float(z))
                elif "slots=" in line or cur["slots"]:
                    samples[cur["i"]] = cur
                    cur = None
    if cur is not None:
        samples[cur["i"]] = cur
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
    for smp in s.values():
        by_mode.setdefault(smp["mode"], []).append(
            hashlib.sha256(repr(sorted(smp["slots"].items())).encode()).hexdigest())
    modes_seen = list(by_mode)
    assert set(modes_seen) == {"authored", "lanes"}, \
        f"N12 two-mode semantics violated: probe logged modes {modes_seen}"
    for mode, hashes in by_mode.items():
        assert len(set(hashes)) == 1, (
            f"{mode}: toggling accumulated drift — settled states differ across press counts: {set(hashes)}")


def test_slot_count_is_stable_across_toggles():
    _require_log()
    s = _load(LOG)
    counts = {len(smp["slots"]) for smp in s.values()}
    assert len(counts) == 1, f"slot population changed between flips: {counts}"
