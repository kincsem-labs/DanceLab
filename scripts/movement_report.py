#!/usr/bin/env python3
"""Reports the dancer movement and camera motion from a capture's logs.

the positioning log carries one row per dancer per frame, and the player log
carries the camera trace. this turns both into the numbers the movement bugs
are judged on:

  * how far each dancer actually walked, so a pinned dancer is visible
  * how often the root correction flipped sign, so the repair's feedback loop
    is visible
  * how fast the camera moved through the room, so a fast pan is visible

usage:
    movement_report.py POSITION_LOG PLAYER_LOG
"""
import csv
import math
import re
import sys
from collections import defaultdict


def read_positions(path):
    rows = []
    with open(path, newline="") as handle:
        for row in csv.DictReader(handle):
            if not row.get("t") or row.get("world_x") in (None, ""):
                continue
            rows.append(row)

    by_slot = defaultdict(dict)
    for row in rows:
        by_slot[row["slot"]][float(row["t"])] = row
    return by_slot


def path_length(points):
    total = 0.0
    for i in range(1, len(points)):
        total += math.dist(points[i], points[i - 1])
    return total


def position_report(by_slot):
    print("== dancer movement")
    for slot, times in sorted(by_slot.items()):
        sequence = [times[t] for t in sorted(times)]
        world = [(float(r["world_x"]), float(r["world_z"])) for r in sequence]
        host = [(float(r["host_x"]), float(r["host_z"])) for r in sequence]
        correction = [(float(r["corr_x"]), float(r["corr_z"])) for r in sequence]
        raw = [
            (world[i][0] - correction[i][0] - host[i][0],
             world[i][1] - correction[i][1] - host[i][1])
            for i in range(len(sequence))
        ]

        flips = 0
        for i in range(2, len(correction)):
            dx0 = correction[i][0] - correction[i - 1][0]
            dx1 = correction[i - 1][0] - correction[i - 2][0]
            dz0 = correction[i][1] - correction[i - 1][1]
            dz1 = correction[i - 1][1] - correction[i - 2][1]
            if dx0 * dx1 < 0 or dz0 * dz1 < 0:
                flips += 1

        steps = [math.dist(world[i], world[i - 1]) for i in range(1, len(world))]
        max_step = max(steps) if steps else 0.0
        still = sum(1 for s in steps if s < 0.001)

        print(f"{slot:8s} frames={len(sequence):4d} walked={path_length(world):7.2f}m "
              f"rawWalked={path_length(raw):7.2f}m maxStep={max_step:6.3f}m "
              f"corrFlips={flips:4d} stillFrames={still:4d}")


def read_trace(path):
    rows = []
    pattern = re.compile(
        r"ct=([-\d.]+).*?step=([-\d.]+).*?camPX=([-\d.]+).*?camPY=([-\d.]+).*?camPZ=([-\d.]+)")
    with open(path, errors="replace") as handle:
        for line in handle:
            if "CAMTRACE" not in line:
                continue
            match = pattern.search(line)
            if not match:
                continue
            values = [float(v) for v in match.groups()]
            rows.append({
                "ct": values[0],
                "step": values[1],
                "camPX": values[2],
                "camPY": values[3],
                "camPZ": values[4],
            })
    return rows


def camera_report(rows, log_path):
    print("== camera motion (the camera's real position, as rendered)")
    if not rows:
        print("   no camera trace")
        return

    def world_pos(row):
        return (row["camPX"], row["camPY"], row["camPZ"])

    speeds = []
    for i in range(1, len(rows)):
        step = rows[i]["step"] or 1.0 / 60.0
        travel = math.dist(world_pos(rows[i]), world_pos(rows[i - 1]))
        speeds.append((travel / step, rows[i]["ct"]))

    speeds.sort(reverse=True)
    ordered = sorted(s[0] for s in speeds)
    print(f"   frames={len(rows)} max={speeds[0][0]:.3f}m/s at t={speeds[0][1]:.2f} "
          f"p99={ordered[int(len(ordered) * 0.99)]:.3f}m/s "
          f"p50={ordered[len(ordered) // 2]:.3f}m/s")
    print("   top 5:", ", ".join(f"{s:.3f}@{t:.1f}" for s, t in speeds[:5]))

    with open(log_path, errors="replace") as handle:
        text = handle.read()
    holds = text.count("ROOT_HOLD")
    off = sum(int(m) for m in re.findall(r"offFrame=(\d+)", text))
    print(f"   ROOT_HOLD repairs={holds} offFrameTotal={off}")


def main():
    if len(sys.argv) < 3:
        print(__doc__)
        return 1
    position_report(read_positions(sys.argv[1]))
    camera_report(read_trace(sys.argv[2]), sys.argv[2])
    return 0


if __name__ == "__main__":
    sys.exit(main())
