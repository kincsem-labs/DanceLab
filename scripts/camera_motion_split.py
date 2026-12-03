#!/usr/bin/env python3
"""Split a capture's camera motion into the part on a concert cut and the rest.

The pixel instrument in `camera_roughness.py` cannot answer this: a cut frame
is usually uncorrelatable, so the cut frames drop out of the pixel series and
the split comes out empty. The camera's own log has every frame, so the split
is done there, in world metres.

A deliberate cut is a discontinuity, so it carries large acceleration energy.
The question this answers is whether the camera is rough OR whether it is
cutting: the motion that sits on the concert's own cuts is the camera doing
what the concert asked, and the motion everywhere else is the camera's own
quality.

    python3 scripts/camera_motion_split.py wine_logs/player_<tag>.log
"""

import argparse
import math
import re
import sys

CUT_PATTERN = re.compile(r"\[dancelab\] CUTS? .*?\bt=([0-9.]+)")
CAMCUT_PATTERN = re.compile(r"\[dancelab\] CAMCUT\s+t=([0-9.]+)\s+reason=([\w-]+)")
CAMTRACE_PATTERN = re.compile(r"\[dancelab\] CAMTRACE\b")
FIELD_PATTERN = re.compile(r"\b(\w+)=(-?[0-9.]+)")


def read_cut_times(path):
    times = set()
    with open(path, errors="replace") as handle:
        for line in handle:
            for match in CUT_PATTERN.finditer(line):
                times.add(float(match.group(1)))
    return sorted(times)


def read_camera_cuts(path):
    """Return the camera's own reseeds and why the concert asked for them.

    The camera logs the reseed it made, so the split is against what the
    camera actually did and not against what the concert's data implies.
    """
    cuts = []
    reasons = {}
    with open(path, errors="replace") as handle:
        for line in handle:
            match = CAMCUT_PATTERN.search(line)
            if not match:
                continue
            moment = float(match.group(1))
            reason = match.group(2)
            cuts.append(moment)
            reasons[reason] = reasons.get(reason, 0) + 1
    return sorted(cuts), reasons


def read_camera(path):
    frames = []
    with open(path, errors="replace") as handle:
        for line in handle:
            if not CAMTRACE_PATTERN.search(line):
                continue
            fields = {key: float(value) for key, value in FIELD_PATTERN.findall(line)}
            if "ct" not in fields or "dist" not in fields:
                continue
            frames.append(fields)
    return frames


def percentile(values, fraction):
    if not values:
        return float("nan")
    ordered = sorted(values)
    index = min(len(ordered) - 1, int(round(fraction * (len(ordered) - 1))))
    return ordered[index]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("log", help="the player log the capture wrote")
    parser.add_argument("--gap", type=float, default=0.10, help="seconds around a cut that count as the cut")
    args = parser.parse_args()

    cuts = read_cut_times(args.log)
    camera_cuts, reasons = read_camera_cuts(args.log)
    frames = read_camera(args.log)
    if len(frames) < 3:
        raise SystemExit("not enough camera frames in the log")

    # camera position in world metres, and the distance it holds from the cast
    positions = []
    for frame in frames:
        positions.append((frame.get("camX", 0.0), frame.get("camZ", 0.0), frame.get("dist", 0.0)))
    times = [frame["ct"] for frame in frames]

    speed = []
    accel = []
    speed_times = []
    accel_times = []
    for index in range(1, len(positions)):
        previous = positions[index - 1]
        current = positions[index]
        travel = math.hypot(current[0] - previous[0], current[1] - previous[1])
        dolly = abs(current[2] - previous[2])
        speed.append(travel + dolly)
        speed_times.append(times[index])
    for index in range(1, len(speed)):
        accel.append(abs(speed[index] - 2.0 * speed[index - 1] + speed[index - 2]))
        accel_times.append(speed_times[index])

    # the camera's own reseed log is the cut list when it is present, because
    # that is what the camera actually did. the concert's cut times are the
    # fallback for a log written before the camera logged its reseeds.
    active_cuts = camera_cuts if camera_cuts else cuts

    def on_cut(moment):
        return any(abs(moment - cut) <= args.gap for cut in active_cuts)

    cut_mask = [on_cut(moment) for moment in accel_times]
    cut_speed = [value for value, flag in zip(speed[1:], cut_mask) if flag]
    off_speed = [value for value, flag in zip(speed[1:], cut_mask) if not flag]
    cut_accel = [value for value, flag in zip(accel, cut_mask) if flag]
    off_accel = [value for value, flag in zip(accel, cut_mask) if not flag]

    total_energy = sum(value * value for value in accel)
    cut_energy = sum(value * value for value in cut_accel)
    share = cut_energy / total_energy * 100.0 if total_energy > 0 else 0.0

    print(f"log                 {args.log}")
    print(f"frames              {len(frames)}")
    print(f"concert cuts        {len(cuts)}")
    print(f"camera reseeds      {len(camera_cuts)} {reasons if reasons else ''}")
    print(
        f"on cut              {len(cut_accel):3d} frames | "
        f"move p95 {percentile(cut_speed, 95):8.3f} m/frame | "
        f"accel p95 {percentile(cut_accel, 95):8.3f} m/frame^2"
    )
    print(
        f"off cut             {len(off_accel):3d} frames | "
        f"move p95 {percentile(off_speed, 95):8.3f} m/frame | "
        f"accel p95 {percentile(off_accel, 95):8.3f} m/frame^2"
    )
    print(f"accel energy on cuts {share:.1f}%")
    print(f"total accel energy   {total_energy:.2f}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
