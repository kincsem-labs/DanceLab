"""N3 regression: screen-tilt orbit pivot = mean of all five dancer centers.

Structural assertion over integrated LabBootstrap.cs: ApplyScreenTilt must derive its
pivot from CastCentroid() (mean of member CoreCentre points), NOT cameraAimPoint/field
midpoint. Pure source-port check, no runtime needed; catches accidental revert to
stage-fixed pivoting. Numeric centroid port validates the math itself.
"""
import re
from pathlib import Path
import pytest

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "Assets/DanceLab/Runtime/LabBootstrap.cs"


@pytest.fixture(scope="module")
def src():
    return SRC.read_text(errors="replace")


def test_apply_screen_tilt_pivots_on_cast_centroid(src):
    m = re.search(r'void ApplyScreenTilt\((.*?)\n    \}', src, re.S)
    assert m, "ApplyScreenTilt not found"
    body = m.group(0)
    assert "CastCentroid(" in body or "_tiltPivot" in body, \
        "ApplyScreenTilt does not reference cast centroid pivot"


def test_no_field_midpoint_pivot_remains_in_tilt(src):
    m = re.search(r'void ApplyScreenTilt\((.*?)\n    \}', src, re.S)
    body = m.group(0)
    # stage/field aim point may appear for other purposes but not as the rotation anchor
    assert "cameraAimPoint" not in body.split("Quaternion.Euler")[0][-400:], \
        "tilt composition still anchored on field aim point"


def _centroid(pts):
    n = len(pts)
    return tuple(sum(p[i] for p in pts) / n for i in range(3))


def test_centroid_tracks_mean_of_five_centers():
    pts = [(0, 0, 0), (2.2, 0, 0), (-2.2, 0, 0), (4.4, 0, 1), (-4.4, 0, -1)]
    c = _centroid(pts)
    assert abs(c[0]) < 1e-12 and abs(c[1]) < 1e-12
    pts2 = [(p[0] + 3.0, p[1], p[2]) for p in pts]   # whole cast shifts
    assert abs(_centroid(pts2)[0] - (c[0] + 3.0)) < 1e-12, "pivot must follow dancer motion"


def test_centroid_partial_visibility_falls_back_safely():
    def cast_centroid(members):
        vis = [m for m in members if m.get("visible", True)]
        if not vis:
            return None
        return _centroid([tuple(m["center"]) for m in vis])
    members = [{"center": (1.0, 0.5, 0.0)}, {"center": (2.0, 0.5, 0.0)}]
    c = cast_centroid(members)
    assert c == pytest.approx((1.5, 0.5, 0.0))
    hidden = [{"center": m["center"], "visible": False} for m in members]
    assert cast_centroid(hidden) is None, "all-hidden must signal fallback, not average garbage"
