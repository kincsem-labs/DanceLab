#!/usr/bin/env python3
"""Measure camera roughness from a captured frame sequence.

Phase-correlates textured floor tiles between consecutive frames and reports
roughness, speed p95 and acceleration p95 in pixels per frame.

The median across tiles is what makes this robust: a performer walking
through one tile corrupts that tile's correlation, and the median survives
it while a mean would drag the whole series off.

Use it as an A/B instrument on two captures that differ only in the camera
change, and compare against the baselines recorded in
references/practice-room-placement-and-camera-framing.md.
"""

import argparse
import re
import subprocess
import sys
from pathlib import Path

import numpy as np


def find_binary(name, explicit):
    candidates = []
    if explicit:
        candidates.append(explicit)
    candidates.append(name)
    candidates.append(str(Path.home() / ".hermes/tools/ffmpeg-9.0.1-linux-x64/bin" / name))
    for candidate in candidates:
        try:
            result = subprocess.run([candidate, "-version"], capture_output=True, text=True)
        except OSError:
            continue
        if result.returncode == 0:
            return candidate
    raise SystemExit(f"{name} not found; pass --{name}")


def detect_pattern(files):
    """Return an image2 printf pattern if every frame name shares one shape."""
    match = re.match(r"^(.*?)(\d+)(\.[^.]+)$", files[0].name)
    if not match:
        return None
    prefix, digits, suffix = match.groups()
    width = len(digits)
    pattern = re.compile(re.escape(prefix) + r"(\d+)" + re.escape(suffix) + r"$")
    for path in files:
        found = pattern.match(path.name)
        if not found or len(found.group(1)) != width:
            return None
    return str(files[0].parent / (prefix + "%0" + str(width) + "d" + suffix))


def probe_size(ffprobe, path):
    result = subprocess.run(
        [
            ffprobe,
            "-v", "error",
            "-select_streams", "v:0",
            "-show_entries", "stream=width,height",
            "-of", "csv=s=x:p=0",
            str(path),
        ],
        capture_output=True,
        text=True,
    )
    if result.returncode != 0:
        raise SystemExit(result.stderr.strip())
    width, height = result.stdout.strip().split("x")[:2]
    return int(width), int(height)


def load_frames(ffmpeg, pattern, width, height, limit):
    command = [
        ffmpeg,
        "-hide_banner",
        "-loglevel", "error",
        "-i", pattern,
        "-f", "rawvideo",
        "-pix_fmt", "gray",
        "-",
    ]
    result = subprocess.run(command, capture_output=True)
    if result.returncode != 0:
        raise SystemExit(result.stderr.decode(errors="replace"))
    frame_bytes = width * height
    count = len(result.stdout) // frame_bytes
    if count == 0:
        raise SystemExit("no frames decoded")
    frames = np.frombuffer(result.stdout[: count * frame_bytes], dtype=np.uint8)
    frames = frames.reshape(count, height, width)
    if limit:
        frames = frames[:limit]
    return frames


def parabolic_offset(values, index):
    if index <= 0 or index >= values.shape[0] - 1:
        return 0.0
    left, centre, right = values[index - 1], values[index], values[index + 1]
    denominator = left - 2.0 * centre + right
    if abs(denominator) < 1e-12:
        return 0.0
    return 0.5 * (left - right) / denominator


def tile_shift(previous, current):
    """Return (dx, dy, confidence) for the best integer shift of current."""
    height, width = previous.shape
    window = np.hanning(height)[:, None] * np.hanning(width)[None, :]
    spectrum_previous = np.fft.fft2(previous * window)
    spectrum_current = np.fft.fft2(current * window)
    correlation = spectrum_current * np.conj(spectrum_previous)
    magnitude = np.abs(correlation)
    correlation /= np.where(magnitude > 1e-12, magnitude, 1.0)
    surface = np.fft.ifft2(correlation).real
    peak_y, peak_x = np.unravel_index(int(np.argmax(surface)), surface.shape)
    dx = float(peak_x)
    dy = float(peak_y)
    if peak_x > 0 and peak_x < width - 1:
        dx += parabolic_offset(surface[peak_y], peak_x)
    if peak_y > 0 and peak_y < height - 1:
        dy += parabolic_offset(surface[:, peak_x], peak_y)
    if peak_x > width / 2:
        dx -= width
    if peak_y > height / 2:
        dy -= height
    positive = surface[surface > 0]
    confidence = float(surface[peak_y, peak_x] / (positive.sum() + 1e-9))
    return dx, dy, confidence


def frame_displacements(frames, region, rows, columns, min_std, min_confidence):
    height, width = frames.shape[1], frames.shape[2]
    x0 = int(region[0] * width)
    x1 = int(region[1] * width)
    y0 = int(region[2] * height)
    y1 = int(region[3] * height)
    if x1 - x0 < 16 or y1 - y0 < 16:
        raise SystemExit("tracking region is too small")
    tile_height = max(16, (y1 - y0) // rows)
    tile_width = max(16, (x1 - x0) // columns)
    displacements = []
    for index in range(1, len(frames)):
        previous = frames[index - 1].astype(np.float64)
        current = frames[index].astype(np.float64)
        shifts_x = []
        shifts_y = []
        for row in range(rows):
            for column in range(columns):
                ty0 = y0 + row * tile_height
                tx0 = x0 + column * tile_width
                ty1 = min(ty0 + tile_height, y1)
                tx1 = min(tx0 + tile_width, x1)
                if ty1 - ty0 < 16 or tx1 - tx0 < 16:
                    continue
                tile_previous = previous[ty0:ty1, tx0:tx1]
                tile_current = current[ty0:ty1, tx0:tx1]
                if tile_previous.std() < min_std:
                    continue
                dx, dy, confidence = tile_shift(tile_previous, tile_current)
                if confidence < min_confidence:
                    continue
                shifts_x.append(dx)
                shifts_y.append(dy)
        if len(shifts_x) < 2:
            displacements.append((np.nan, np.nan))
            continue
        displacements.append((float(np.median(shifts_x)), float(np.median(shifts_y))))
    return displacements


def percentile(values, fraction):
    clean = values[np.isfinite(values)]
    if clean.size == 0:
        return float("nan")
    return float(np.percentile(np.abs(clean), fraction))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", help="directory holding the captured frames")
    parser.add_argument("--pattern", default=None, help="image2 printf pattern; detected from filenames by default")
    parser.add_argument("--start", type=int, default=0, help="first frame index to include")
    parser.add_argument("--count", type=int, default=0, help="number of frames to include")
    parser.add_argument("--region", default="0.10,0.90,0.72,0.96", help="tracking region as x0,x1,y0,y1 fractions")
    parser.add_argument("--rows", type=int, default=2, help="tile rows inside the tracking region")
    parser.add_argument("--columns", type=int, default=4, help="tile columns inside the tracking region")
    parser.add_argument("--min-std", type=float, default=8.0, help="minimum tile standard deviation to correlate")
    parser.add_argument("--min-confidence", type=float, default=0.02, help="minimum correlation peak confidence")
    parser.add_argument("--ffmpeg", default=None)
    parser.add_argument("--ffprobe", default=None)
    parser.add_argument("--csv", default=None, help="write the per-frame displacement series here")
    args = parser.parse_args()

    directory = Path(args.directory).expanduser().resolve()
    files = sorted(directory.glob("*.jpg"))
    if not files:
        raise SystemExit(f"no jpg frames in {directory}")
    if args.start:
        files = files[args.start:]
    if args.count:
        files = files[: args.count]
    if len(files) < 3:
        raise SystemExit("need at least three frames")

    ffmpeg = find_binary("ffmpeg", args.ffmpeg)
    ffprobe = find_binary("ffprobe", args.ffprobe)
    width, height = probe_size(ffprobe, files[0])
    pattern = args.pattern or detect_pattern(files)
    if not pattern:
        raise SystemExit("could not infer an image2 pattern; pass --pattern")

    frames = load_frames(ffmpeg, pattern, width, height, 0)
    if args.start:
        frames = frames[args.start:]
    if args.count:
        frames = frames[: args.count]
    region = tuple(float(value) for value in args.region.split(","))
    if len(region) != 4:
        raise SystemExit("--region needs x0,x1,y0,y1")

    displacements = frame_displacements(
        frames, region, args.rows, args.columns, args.min_std, args.min_confidence
    )

    dx = np.array([value[0] for value in displacements])
    dy = np.array([value[1] for value in displacements])
    velocity_x = np.diff(dx)
    velocity_y = np.diff(dy)
    acceleration_x = np.diff(velocity_x)
    acceleration_y = np.diff(velocity_y)
    speed = np.hypot(velocity_x, velocity_y)
    acceleration = np.hypot(acceleration_x, acceleration_y)

    speed_energy = float(np.nansum(speed * speed))
    acceleration_energy = float(np.nansum(acceleration * acceleration))
    roughness = (
        float(np.sqrt(acceleration_energy / speed_energy)) if speed_energy > 1e-9 else float("nan")
    )

    print(f"frames             {len(frames)} at {width}x{height}")
    print(f"valid pairs        {int(np.isfinite(dx).sum())}/{len(dx)}")
    print(f"median step        {percentile(dx, 50):.4f} px/frame (x), {percentile(dy, 50):.4f} px/frame (y)")
    print(f"speed p95          {percentile(speed, 95):.4f} px/frame")
    print(f"acceleration p95   {percentile(acceleration, 95):.4f} px/frame^2")
    print(f"roughness          {roughness:.4f}")

    if args.csv:
        with open(args.csv, "w", encoding="utf-8") as handle:
            handle.write("pair,dx,dy\n")
            for index, (step_x, step_y) in enumerate(displacements):
                handle.write(f"{index},{step_x},{step_y}\n")
        print(f"series written     {args.csv}")
    return 0


if __name__ == "__main__":
    sys.exit(main())