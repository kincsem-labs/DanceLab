"""N8 regression: launch window opens maximised-WINDOWED, never fullscreen.

Owner subgoal 8: "default the dancelab launch window to maximized (not
fullscreen)". Structural assertion over LabBootstrap.ApplyNativeResolution:
the default path must set FullScreenMode.Windowed (native-resolution buffer)
and obtain the real maximise from user32 ShowWindow on Windows -- MaximizedWindow
is macOS-only so it must NOT be used as the Windows default. The kill-switch
(DANCE_NATIVE_RES=0) disables the whole path without flipping any mode.
Pure source check; catches an accidental revert to true fullscreen or to the
macOS-only enum leaking into the Windows path.
"""
import re
from pathlib import Path
import pytest

ROOT = Path(__file__).resolve().parents[2]
SRC = ROOT / "Assets/DanceLab/Runtime/LabBootstrap.cs"


@pytest.fixture(scope="module")
def src():
    return SRC.read_text(errors="replace")


def _fn_body(src, name):
    m = re.search(r'private void %s\((.*?)\n        \}' % re.escape(name), src, re.S)
    assert m, f"{name} not found in LabBootstrap.cs"
    return m.group(0)


def test_apply_native_resolution_defaults_to_windowed(src):
    body = _fn_body(src, "ApplyNativeResolution")
    # First statement class: windowed, unconditionally, before any env gate
    head = body[:400]
    assert "FullScreenMode.Windowed" in head, \
        "ApplyNativeResolution does not start from FullScreenMode.Windowed"
    assert "MaximizedWindow" not in body.split("WindowsPlayer")[0], \
        "macOS-only MaximizedWindow mode must not gate the Windows path"


def test_true_fullscreen_is_never_requested_on_default_path(src):
    body = _fn_body(src, "ApplyNativeResolution")
    # Every SetResolution call inside the function must pass Windowed
    for m in re.finditer(r"SetResolution\([^)]*\)", body):
        assert "Windowed" in m.group(0), \
            f"default path requests non-windowed mode: {m.group(0)}"
    assert "FullScreenMode.FullScreen" not in body, \
        "default launch path must never request FullScreen mode"


def test_windows_maximise_comes_from_showwindow_with_retry(src):
    body = _fn_body(src, "ApplyNativeResolution")
    assert "WindowsMaximizePlayerWindow()" in body, \
        "no user32 ShowWindow maximise call on the default path"
    assert "RetryMaximizePlayerWindow" in body, \
        "no deferred retry for the shell-resize race (small-window fallback)"


def test_kill_switch_disables_without_mode_flip(src):
    body = _fn_body(src, "ApplyNativeResolution")
    kill = re.search(r'DANCE_NATIVE_RES.*?==\s*"0"', body, re.S)
    assert kill, "DANCE_NATIVE_RES kill-switch missing"
    # windowed default is set BEFORE the kill-switch early return, so disabling
    # the native-res path still leaves a sane windowed player
    idx_mode = body.index("FullScreenMode.Windowed")
    idx_kill = body.index('DANCE_NATIVE_RES')
    assert idx_mode < idx_kill, \
        "kill-switch returns before the windowed default is applied"


def test_startup_override_honours_env_for_captures(src):
    # capture rig needs plain windowed small buffers; startup path must keep
    # DANCE_HIDE_GUI/ApplyStartupOverrides able to steer mode independently
    assert "ApplyNativeResolution" in src and "ApplyStartupOverrides" in src, \
        "expected both startup hooks present"