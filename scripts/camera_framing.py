"""Read a DanceLab camera trace and score its framing.

The CAMTRACE log carries, per song frame, the inputs the camera was fed and
the exact body bounds of every visible performer. This replays the camera's
own projection against those bounds, so a capture can be scored for
containment, body size and camera roughness without opening the frames.

    python3 scripts/camera_framing.py <song> [<tag>]
    python3 scripts/camera_framing.py --all <tag>

The tag names the capture run, so the same tool scores any run.
"""

import math
import pathlib
import re
import sys

import numpy as np

ROOT = pathlib.Path(__file__).resolve().parent.parent
FRAME_HEIGHT = 540.0
FRAME_WIDTH = 960.0
ASPECT = FRAME_WIDTH / FRAME_HEIGHT
FOV = 40.0
AIM_HEIGHT = 0.9
BODY_MIN = 0.24
BODY_MAX = 0.45

# the fields the camera logs per frame
TRACE_FIELDS = (
    "ct", "step", "fx", "fz", "camX", "camZ", "fit", "bodyD", "readD",
    "clear", "clearFloor", "visible", "solved", "followed", "floor", "dist",
    "rawFit", "pitch", "aimY", "fov",
)


def load_trace(song, tag):
    """Return the camera's own per-frame log rows for one capture."""
    path = ROOT / "wine_logs" / f"player_{tag}{song}.log"
    if not path.exists():
        raise SystemExit(f"no such trace log: {path}")
    rows = []
    for line in path.read_text(errors="replace").splitlines():
        if "CAMTRACE" not in line:
            continue
        row = {}
        for key in TRACE_FIELDS:
            match = re.search(rf"\b{key}=([-0-9.]+)", line)
            if match:
                row[key] = float(match.group(1))
        bodies: list[list[float]] = []
        cores: list[tuple[float, float]] = []
        match = re.search(r"\bbodies=(.*)$", line)
        if match and match.group(1).strip():
            for chunk in match.group(1).split(";"):
                # the camera's own body chunk carries six numbers and an
                # optional core pair, so the pair is split off first.
                core: tuple[float, float] | None = None
                core_match = re.search(r"\bcore=([-0-9.]+),([-0-9.]+)", chunk)
                if core_match:
                    core = (float(core_match.group(1)), float(core_match.group(2)))
                    chunk = chunk[:core_match.start()].strip()
                values = chunk.split(",")
                if len(values) == 6:
                    try:
                        bodies.append([float(value) for value in values])
                    except ValueError:
                        continue
                    cores.append(core if core is not None else (0.0, 0.0))
        row["bodies"] = bodies
        row["cores"] = cores
        rows.append(row)
    if not rows:
        raise SystemExit(f"the trace log has no camera frames: {path}")
    return rows


def camera_basis(cam_x, cam_z, dist, pitch):
    """Lens position and the forward ray the camera looks down."""
    ray = np.array([0.0, math.sin(pitch), math.cos(pitch)])
    focus = np.array([cam_x, AIM_HEIGHT, cam_z])
    lens = focus + ray * dist
    forward = -ray
    right = np.cross(np.array([0.0, 1.0, 0.0]), forward)
    right = right / max(1e-9, np.linalg.norm(right))
    up = np.cross(forward, right)
    return lens, forward, right, up


def project(lens, forward, right, up, point):
    """Project a world point to normalized viewport coordinates."""
    tan_v = math.tan(FOV * 0.5 * math.pi / 180.0)
    tan_h = tan_v * ASPECT
    rel = point - lens
    depth = float(np.dot(rel, forward))
    if depth <= 1e-6:
        return (0.0, 0.0, depth)
    vx = float(np.dot(rel, right)) / (depth * tan_h)
    vy = float(np.dot(rel, up)) / (depth * tan_v)
    return (vx * 0.5 + 0.5, vy * 0.5 + 0.5, depth)


def frame_state(cam_x, cam_z, dist, pitch, bodies):
    """Return (off_frame_count, body_fractions) for one frame."""
    lens, forward, right, up = camera_basis(cam_x, cam_z, dist, pitch)
    off = 0
    fracs = []
    for body in bodies:
        low = np.array(body[0:3])
        high = np.array(body[3:6])
        mid = (low + high) * 0.5
        center = project(lens, forward, right, up, mid)
        top = project(lens, forward, right, up, np.array([mid[0], high[1], mid[2]]))
        bottom = project(lens, forward, right, up, np.array([mid[0], low[1], mid[2]]))
        left = project(lens, forward, right, up, np.array([low[0], mid[1], mid[2]]))
        right_side = project(lens, forward, right, up, np.array([high[0], mid[1], mid[2]]))
        left_x = min(left[0], right_side[0])
        right_x = max(left[0], right_side[0])
        top_y = max(top[1], bottom[1])
        bottom_y = min(top[1], bottom[1])
        inside = (
            center[2] > 0
            and top_y <= 1.0
            and bottom_y >= 0.0
            and left_x >= -1.0
            and right_x <= 1.0
        )
        if not inside:
            off += 1
        fracs.append(abs(top_y - bottom_y))
    return off, fracs


def roughness(displacement):
    """Roughness of a per-frame pixel displacement series.

    The input is already the displacement from one frame to the next, so the
    roughness is the change in that displacement against the energy in the
    displacement itself: sqrt(sum(d^2)/sum(x^2)).
    """
    values = np.asarray(displacement, dtype=float)
    energy = float(np.sum(values * values))
    if energy <= 1e-12:
        return 0.0
    return float(np.sqrt(np.sum(np.diff(values) ** 2) / energy))


def camera_roughness(rows):
    """The camera's own horizontal and vertical roughness, in pixels."""
    tan_v = math.tan(FOV * 0.5 * math.pi / 180.0)
    dist = np.array([row["dist"] for row in rows])
    cam_x = np.array([row["camX"] for row in rows])
    pitch = np.array([row.get("pitch", 0.0) for row in rows])
    depth = np.maximum((dist[1:] + dist[:-1]) * 0.5, 0.5)
    dolly_px = -np.diff(dist) / (depth * tan_v) * FRAME_HEIGHT * 0.5
    truck_px = np.diff(cam_x) / (depth * tan_v * ASPECT) * FRAME_WIDTH * 0.5
    pitch_step = np.diff(pitch)
    strip_y = (0.55 + 0.97) * 0.5 - 0.5
    horizontal = truck_px - pitch_step * strip_y * (FRAME_WIDTH * 0.5)
    vertical = dolly_px + pitch_step * (FRAME_WIDTH * 0.5)
    return roughness(horizontal), roughness(vertical)


def score(song, tag):
    """Score one capture and return its measured framing."""
    rows = load_trace(song, tag)
    off_total = 0
    body_count = 0
    off_frames = 0
    body_max = []
    body_median = []
    for row in rows:
        pitch = row.get("pitch", 0.0)
        off, fracs = frame_state(
            row["camX"], row["camZ"], row["dist"], pitch, row["bodies"])
        off_total += off
        body_count += len(fracs)
        if off:
            off_frames += 1
        if fracs:
            body_max.append(max(fracs))
            body_median.append(float(np.median(fracs)))
    body_max = np.array(body_max)
    body_median = np.array(body_median)
    horizontal, vertical = camera_roughness(rows)
    dist = np.array([row["dist"] for row in rows])
    return {
        "song": song,
        "frames": len(rows),
        "off": off_total,
        "performers": body_count,
        "off_frames": off_frames,
        "over": int(np.sum(body_max > BODY_MAX + 0.0005)),
        "body_max": float(np.max(body_max)) if body_max.size else 0.0,
        "in_band": int(np.sum((body_median >= BODY_MIN) & (body_median <= BODY_MAX + 0.0005))),
        "horizontal": horizontal,
        "vertical": vertical,
        "max_step": float(np.max(np.abs(np.diff(dist)))),
    }


def main():
    args = sys.argv[1:]
    if not args:
        raise SystemExit(__doc__)
    if args[0] == "--all":
        tag = args[1] if len(args) > 1 else "trace"
        songs = ["1126", "1060", "1084", "1093", "1177", "1193", "1081", "1004"]
    else:
        tag = args[1] if len(args) > 1 else "trace"
        songs = [args[0]]

    total_off = 0
    total_performers = 0
    for song in songs:
        result = score(song, tag)
        total_off += result["off"]
        total_performers += result["performers"]
        print(
            f"{result['song']}: off {result['off']:4d}/{result['performers']} "
            f"on {result['off_frames']:3d}/{result['frames']} frames | "
            f"over {result['over']:3d} max {result['body_max']:.3f} | "
            f"band {result['in_band']:3d}/{result['frames']} | "
            f"rough h={result['horizontal']:.4f} v={result['vertical']:.4f} | "
            f"dist step max {result['max_step']:.3f} m"
        )
    if len(songs) > 1:
        print(f"TOTAL off {total_off}/{total_performers}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
