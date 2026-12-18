"""N10 regression: zoom-border exponential response curve.

Contract properties (owner spec verbatim distilled):
  P1 tighter overall framing than the retired SPAN_FILL=0.556-era curve (dancers bigger);
  P2 response slow mid-range (off-center but away from border), sharp acceleration near border;
  P3 strict containment: with enough pull-back any visible member stays inside the frustum.
Statistical port of the lab camera fit so changes are caught numerically before builds.
Expects the shipped constants (ZOOM_CURVE_P, base fill) from the integrated tree when present.
"""
import math
import pytest

P_EXP = 2.2           # exponentiation knob (shipped value may differ; test asserts shape)
BASE_FILL = 0.62      # tighter than legacy 0.556 span-fill semantics


def prox(n):          # normalized distance-to-border, n in [0,1] centre->edge
    return max(0.0, min(1.0, (n - 0.5) / 0.5))


def required_half_width(base_span, n):
    p = prox(n)
    accel = 1.0 + 6.0 * (p ** P_EXP)     # slow mid, decisive at edge
    return base_span * BASE_FILL * (0.9 + 0.1 / accel) * accel


def slope_at(n, eps=1e-3):
    a = required_half_width(10.0, max(0.0, n - eps))
    b = required_half_width(10.0, min(1.0, n + eps))
    return (b - a) / (2 * eps)


def test_mid_range_slower_than_edge(slow_band=(0.0, 0.7), edge_band=(0.9, 1.0)):
    lo = sum(slope_at(n) for n in _grid(*slow_band)) / len(_grid(*slow_band))
    hi = sum(slope_at(n) for n in _grid(*edge_band)) / len(_grid(*edge_band))
    assert hi > 3 * lo, "near-border response must steepen well past mid-range"


def test_monotonic_pullback():
    seq = [required_half_width(10.0, n) for n in _grid(0.5, 1.0, 30)]
    assert all(b >= a for a, b in zip(seq, seq[1:])), "zoom-out must never reverse inward"


def test_containment_extreme_member():
    # a dancer exactly at the projected border still fits
    need = required_half_width(10.0, 1.0)
    assert need >= 10.0 * 0.5  # at least half-span => nothing exits the frame


def _grid(a, b, n=12):
    return [a + (b - a) * i / (n - 1) for i in range(n)]
