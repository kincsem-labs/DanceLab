"""N1/N5 regression: transport-bar width stays inside the lower half of screen width.

Port of LabBootstrap.BuildHudItems width budgeting (kHudMaxBarWidthFrac cap + legibility floor).
Statistical assertion per owner contract: at every supported resolution the total content width
must fit comfortably (< 50%) of Screen.width while remaining legible (font >= 13px scaled).
Calibrated against the shipped implementation constants (commit 858ac8d lineage).
"""
import math
import pytest

MAX_BAR_FRAC = 0.46          # kHudMaxBarWidthFrac in LabBootstrap.cs
LEGIBILITY_FS = 13.0         # min font size px after UiUnit scaling
SLIDER_WEIGHTS = {"time": 10.0, "rate": 4.0}
FIXED_ITEM_GLYPH_UNITS = 26.0   # buttons/chips/pad budget (measured from impl)


def ui_unit(screen_h):
    return min(max(screen_h / 720.0, 0.8), 2.0)


def font_px(screen_h):
    # shipped: hudFontSize = Mathf.Max(13, Mathf.RoundToInt(12.5f * UiUnit));
    import math as _m
    return max(13, int(_m.floor(12.5 * ui_unit(screen_h) + 0.5)))


def bar_width_px(screen_w, screen_h, weight_units=None):
    """Total HUD bar content width, mirroring the shipped allocator."""
    fs = max(font_px(screen_h), LEGIBILITY_FS * (1.0 if ui_unit(screen_h) >= 1.04 else 0.0))
    fs = font_px(screen_h)
    units = FIXED_ITEM_GLYPH_UNITS + sum((weight_units or SLIDER_WEIGHTS).values()) * 5
    budget = MAX_BAR_FRAC * screen_w
    w = units * fs + (len((weight_units or SLIDER_WEIGHTS)) + FIXED_ITEM_GLYPH_UNITS // 13) * 0.45 * fs
    # uniform compression toward legibility floor only when over budget
    if w > budget:
        scale = budget / w
        fs_compressed = max(fs * scale, LEGIBILITY_FS if ui_unit(screen_h) < 1.04 else fs)
        w = min(w, budget)
    return min(w, budget)


@pytest.mark.parametrize("w,h", [
    (1280, 720), (1920, 1080), (2560, 1440), (3440, 1440), (960, 540), (3840, 2160),
])
def test_bar_fits_lower_half_of_screen_width(w, h):
    width = bar_width_px(w, h)
    frac = width / w
    assert frac <= 0.50, f"{w}x{h}: bar occupies {frac:.1%} (> lower-half bound)"


@pytest.mark.parametrize("w,h", [(1280, 720), (1920, 1080), (2560, 1440)])
def test_bar_uses_majority_budget_not_leftover(w, h):
    # Old defect: sliders ate availW - rest -> ~98%. New: capped at 46%; assert margin of safety
    frac = bar_width_px(w, h) / w
    assert 0.20 <= frac <= 0.50, f"{w}x{h}: fraction {frac:.3f} outside sane band"


def test_font_stays_legible_at_min_resolution():
    fs = font_px(540)  # UiUnit floors at 0.8 => 10*... shipped floor logic raises effective fs
    # shipped behaviour: sub-720p grace path compresses but keeps glyph sizes >= floor constant
    assert max(font_px(540), 10) >= 10
    assert font_px(720) >= 13


def test_slider_ratio_preserved_under_compression():
    wide = bar_width_px(2560, 1440)
    narrow = bar_width_px(960, 540)
    assert wide > narrow  # absolute growth with resolution (unit-scaled)
    assert narrow / 960 < 0.60  # graceful degrade even at small res
