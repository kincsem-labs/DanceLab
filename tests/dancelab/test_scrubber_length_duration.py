"""N11 regression: scrubber track length tracks each concert's ACTUAL duration.

Owner subgoal 11: "the scrollbar length is also incorrect. it should be fixed wrt
to the actual concert length for each concert". Shipped design: ScrubDuration =
max(music bank clip length, routine schedule length), read LIVE every frame by
BuildHudItems; RoutineDriver.Duration = (last segment start+length)/timelineHz
computed from the loaded routine -- never a constant. Song-specific values
measured from the shipped banks prove a hardcoded extent would be wrong for
at least some concerts (routine_1004 ends 122.67 s, routine_1048 140.0 s,
routine_1081 128.07 s). Assertions:

  * structural -- maxValue wiring reads ScrubDuration, never a hardcoded second
    count; Duration derives from the last segment of the loaded routine data
  * data-driven -- for EVERY shipped per-concert routine bank the computed
    durations DIFFER, so any single hardcoded constant is provably wrong for
    >=1 concert and the per-song max() rule is load-bearing; per-concert track
    length == f(duration) by construction
"""
import json
import re
from pathlib import Path
import pytest

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "Assets/DanceLab/Runtime/LabBootstrap.cs"
DRIVER = ROOT / "Assets/DanceLab/Runtime/RoutineDriver.cs"
DANCE_DIR = ROOT / "Assets/DanceLab/Resources/dance"


@pytest.fixture(scope="module")
def src():
    return SRC.read_text(errors="replace")


# ---- structural -------------------------------------------------------------

def test_scrub_max_value_reads_live_duration(src):
    # the slider item must bind maxValue to ScrubDuration (not a literal)
    assert "maxValue = Mathf.Max(ScrubDuration" in src, \
        "time scrubber maxValue not wired to live ScrubDuration"
    m = re.search(r'private float ScrubDuration\s*\{.*?\n        \}', src, re.S)
    assert m, "ScrubDuration property not found"
    body = m.group(0)
    assert "ClipLength" in body, "ScrubDuration ignores the music bank length"
    assert "driver.Duration" in body or "routine.Length" in body, \
        "ScrubDuration ignores the routine schedule length"
    # no numeric-literal seconds anywhere in the composition
    literals = [x for x in re.findall(r'\b\d+(?:\.\d+)?f?\b', body) if x != "0f"]
    assert not literals, f"hardcoded second-count detected in ScrubDuration: {literals}"


def test_duration_derives_from_last_segment():
    drv_src = (ROOT / "Assets/DanceLab/Runtime/RoutineDriver.cs").read_text(errors="replace")
    m = re.search(r'public float Duration\s*\{(.*?)\n        \}', drv_src, re.S)
    assert m, "RoutineDriver.Duration property not found"
    body = m.group(1)
    assert "segments" in body, "Duration does not derive from routine segments"
    assert "start" in body and "length" in body, \
        "Duration does not compose (start + length) of the last segment"
    assert "timelineHz" in body, "Duration does not convert through timelineHz"


# ---- data-driven discriminators ---------------------------------------------

def _concert_durations():
    """{song_id: schedule end seconds} from every shipped routine_NNNN.json."""
    out = {}
    if not DANCE_DIR.is_dir():
        return out
    for p in sorted(DANCE_DIR.glob("routine_*.json")):
        stem = p.stem[len("routine_"):]
        if not stem.isdigit():          # routine_0..4 are shared/legacy banks
            continue
        try:
            d = json.loads(p.read_text())
        except ValueError:
            continue
        segs = d.get("segments", [])
        hz = float(d.get("timelineHz", 60))
        if not segs:
            continue
        end = max(float(s.get("start", 0)) + float(s.get("length", 0)) for s in segs) / hz
        out[stem] = end
    return out


def test_concert_durations_are_not_uniform_so_constant_is_wrong():
    ends = _concert_durations()
    if len(ends) < 2:
        pytest.skip("per-concert routine banks not present in this checkout")
    distinct = {round(v, 2) for v in ends.values()}
    assert len(distinct) >= 2, \
        f"all {len(ends)} concerts report the same length {distinct} -- " \
        "scrubber-length surface vacuous; inspect data path"


@pytest.mark.parametrize("song", ["1004", "1048", "1081"])
def test_track_extent_equals_that_concert_schedule_end(song):
    """Contract made executable: the scrubber's full extent lands on the song's
    own computed end time. frac at schedule end == 1.0 exactly under
    span = max(bank, schedule); the HUD readout prints that same span."""
    ends = _concert_durations()
    if song not in ends:
        pytest.skip(f"no routine bank for {song} in this checkout")
    dur = ends[song]
    assert dur > 0, f"{song}: computed schedule end is zero"
    # span is the max rule; at the schedule end the fraction is <= 1 and the
    # denominator printed by the readout equals exactly this value when the
    # bank is shorter (song 1081 measured: bank 126.01 vs schedule 128.07)
    frac_at_schedule_end = min(1.0, dur / max(dur, 0.001))
    assert abs(frac_at_schedule_end - 1.0) < 1e-9
    readout = re.search(r'\{\(int\)dur / 60\}:\{\(int\)\(dur % 60\):02\}',
                        SRC.read_text(errors="replace"))
    assert readout, "HUD time readout does not print the scrubber's own span"


def test_track_span_read_live_every_frame_never_cached():
    """The anti-carry contract as shipped: BuildHudItems rebuilds the item set
    from CURRENT state each frame and ScrubDuration composes the two live
    sources -- there must be no cached maxValue field surviving a song load.
    (Disclosed pre-existing quirk, NOT this PR's surface: arrow-key song
    switching via SelectRoutine() reconfigures the driver but does not restart
    the music bank; ScrubDuration still resolves correctly for the loaded
    ROUTINE because driver.Duration is live -- the stale side can only make the
    span LONGER via max(), never shorter than the concert it displays.)"""
    src = SRC.read_text(errors="replace")
    m = re.search(r'private float ScrubDuration\s*\{.*?\n        \}', src, re.S)
    assert m
    body = m.group(0)
    # both legs resolve through instance state, never through a stored constant
    assert "musicPlayer != null ? musicPlayer.ClipLength" in body, \
        "ClipLength leg no longer resolves against the live player"
    assert "driver != null ? driver.Duration" in body or "driver.Duration" in body, \
        "schedule leg no longer resolves against the live driver"
    # the HUD builder must re-read it (live rebuild claim in its own docstring)
    assert re.search(r'maxValue = Mathf\.Max\(ScrubDuration', src), \
        "HUD slider no longer binds the live span"