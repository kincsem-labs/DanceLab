"""Check a DanceLab concert's cast against the game's own camera keys.

The game's camera keys carry `charaPos`, the world position of the character
they track. Two keys naming different characters at the same frame give the
authored cast spacing directly, with no assumption about how DanceLab
composes a position.

This resolves every anchor to the slot whose composed position reproduces its
own `charaPos`, then compares the authored spread at that frame with the
composed spread. A spread error far below the spread itself means the wide
casts are the concert's own staging.

    python3 scripts/camera_authored_spread.py 1060 1084 1093 1177
"""

import collections
import json
import math
import os
import pathlib
import statistics
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
TIMELINE = ROOT.parent / "UmaViewer2" / "datapack" / "timeline"
CLEAN = 0.05


def load_concert(concert_id):
    """Return the concert's timeline sheet."""
    path = TIMELINE / f"{concert_id}.json"
    if not path.exists():
        raise SystemExit(f"no such timeline sheet: {path}")
    return json.loads(path.read_text())


def formation_tracks(sheet):
    """Return each formation group's keys, sorted by time."""
    tracks = {}
    for name, value in sheet["formationOffsetSet"].items():
        group = name[:-4] if name.endswith("Keys") else name
        keys = []
        for key in value["thisList"]:
            position = key.get("Position", {})
            keys.append(
                dict(
                    frame=int(key["frame"]),
                    time=int(key["frame"]) / 60.0,
                    x=float(position.get("x", 0)),
                    z=float(position.get("z", 0)),
                    visible=int(key.get("visible", 1)),
                    interp=int(key.get("interpolateType", 0)),
                )
            )
        keys.sort(key=lambda item: item["time"])
        tracks[group] = keys
    return tracks


def usable(key):
    """A formation key is usable when it is a position, not a sentinel."""
    if abs(key["x"]) > 50 or abs(key["z"]) > 50:
        return False
    return True


def formation_at(tracks, group, time):
    """The formation offset for a group at a time, or None."""
    keys = tracks.get(group)
    if not keys:
        return None
    index = -1
    for position, key in enumerate(keys):
        if key["time"] <= time:
            index = position
        else:
            break
    if index < 0:
        return None
    while index >= 0 and not usable(keys[index]):
        index -= 1
    if index < 0:
        return None
    current = keys[index]
    following = keys[index + 1] if index + 1 < len(keys) else None
    blend = 0.0
    if following is not None and following["interp"] != 0:
        span = following["time"] - current["time"]
        raw = 0.0 if span <= 0 else (time - current["time"]) / span
        blend = max(0.0, min(1.0, raw))
    x = current["x"]
    z = current["z"]
    if following is not None:
        x += (following["x"] - x) * blend
        z += (following["z"] - z) * blend
    return x, z


def clip_root_curves(clip_name):
    """The clip's root position over time, read from the game assets.

    The reader lives outside this repository because it needs the local game
    install and the umadump extraction tools. Point GAMECLIP_PATH at the
    directory that holds gameclip.py.
    """
    reader_dir = os.environ.get("GAMECLIP_PATH")
    if not reader_dir:
        raise SystemExit(
            "set GAMECLIP_PATH to the directory holding gameclip.py, the "
            "reader that pulls a clip's root track out of the game assets"
        )
    if reader_dir not in sys.path:
        sys.path.insert(0, reader_dir)
    from gameclip import clip_root_curves as read_curves

    return read_curves(clip_name)


def clip_root_at(curves, time):
    """The clip root's position at a clip time."""
    if not curves:
        return None
    rate, keys = curves
    if not keys:
        return None
    times = [key[0] for key in keys]
    if time <= times[0]:
        return keys[0][1]
    if time >= times[-1]:
        return keys[-1][1]
    index = 0
    while index + 1 < len(times) and times[index + 1] <= time:
        index += 1
    start, value = keys[index]
    end, next_value = keys[index + 1]
    if end <= start:
        return value
    blend = (time - start) / (end - start)
    return tuple(
        value[axis] + (next_value[axis] - value[axis]) * blend for axis in range(3)
    )


def motion_segments(sheet):
    """Each slot's scheduled clip segments."""
    segments = []
    for sequence in sheet["charaMotSeqList"]:
        entries = []
        for key in sequence["keys"]["thisList"]:
            entries.append(
                dict(
                    start=int(key["frame"]),
                    clip=key["motionName"],
                    head=int(key.get("motionHeadFrame", 0)),
                    speed=float(key.get("playSpeed", 1.0)),
                )
            )
        segments.append(entries)
    return segments


def segment_at(segments, frame):
    """The segment covering a frame."""
    for index, segment in enumerate(segments):
        if segment["start"] <= frame and (
            index + 1 == len(segments) or frame < segments[index + 1]["start"]
        ):
            return segment
    return segments[-1] if segments else None


def clip_time_of(segment, frame):
    """The clip time for a frame inside a segment."""
    return segment["head"] / 60.0 + (frame - segment["start"]) / 60.0 * segment["speed"]


def anchors(sheet):
    """Every camera key that carries a character position."""
    found = []
    for source, list_name, mask_field in (
        ("pos", "cameraPosKeys", "charaRelativeBase"),
        ("look", "cameraLookAtKeys", "lookAtCharaPos"),
    ):
        for key in sheet[list_name]["thisList"]:
            position = key.get("charaPos") or {}
            if not position:
                continue
            x = float(position.get("x", 0))
            y = float(position.get("y", 0))
            z = float(position.get("z", 0))
            if x == 0 and y == 0 and z == 0:
                continue
            mask = int(key.get(mask_field, 0))
            slot = -1
            for candidate in range(32):
                if mask & (1 << candidate):
                    slot = candidate
                    break
            found.append(dict(frame=int(key["frame"]), slot=slot, mask=mask,
                              chara=(x, z), source=source))
    return found


def composed_positions(sheet, tracks, segments, curves_cache, frame):
    """Every slot's composed world position at a frame."""
    positions = []
    for slot in range(len(segments)):
        segment = segment_at(segments[slot], frame)
        if segment is None:
            return None
        name = segment["clip"]
        if name not in curves_cache:
            curves_cache[name] = clip_root_curves(name)
        root = clip_root_at(curves_cache[name], clip_time_of(segment, frame))
        if root is None:
            return None
        group = _group_for(slot)
        offset = formation_at(tracks, group, frame / 60.0)
        if offset is None:
            return None
        positions.append((root[0] + offset[0], root[2] + offset[1]))
    return positions


def _group_for(slot):
    """The formation group bound to a slot."""
    groups = [
        "center", "left1", "right1", "left2", "right2",
        "place06", "place07", "place08", "place09", "place10",
        "place11", "place12", "place13", "place14", "place15",
        "place16", "place17", "place18", "place19", "place20",
    ]
    return groups[slot] if slot < len(groups) else "center"


def report(concert_id):
    """Print the authored-versus-composed spread for one concert."""
    sheet = load_concert(concert_id)
    tracks = formation_tracks(sheet)
    segments = motion_segments(sheet)
    curves_cache = {}
    by_frame = collections.defaultdict(list)
    for anchor in anchors(sheet):
        by_frame[anchor["frame"]].append(anchor)

    rows = []
    for frame, frame_anchors in by_frame.items():
        resolved = []
        for anchor in frame_anchors:
            positions = composed_positions(
                sheet, tracks, segments, curves_cache, frame
            )
            if positions is None:
                continue
            best = None
            for slot, position in enumerate(positions):
                error = math.hypot(
                    position[0] - anchor["chara"][0], position[1] - anchor["chara"][1]
                )
                if best is None or error < best[0]:
                    best = (error, slot)
            resolved.append((anchor, best[0], best[1]))
        clean = [item for item in resolved if item[1] <= CLEAN]
        slots = {item[2] for item in clean}
        if len(slots) < 2:
            continue
        best_per_slot = {}
        for anchor, error, slot in clean:
            if slot not in best_per_slot or error < best_per_slot[slot][1]:
                best_per_slot[slot] = (anchor, error)
        if len(best_per_slot) < 2:
            continue
        positions = composed_positions(
            sheet, tracks, segments, curves_cache, frame
        )
        truth = [best_per_slot[slot][0]["chara"] for slot in best_per_slot]
        composed = [positions[slot] for slot in best_per_slot]
        truth_x = max(item[0] for item in truth) - min(item[0] for item in truth)
        truth_z = max(item[1] for item in truth) - min(item[1] for item in truth)
        composed_x = max(item[0] for item in composed) - min(item[0] for item in composed)
        composed_z = max(item[1] for item in composed) - min(item[1] for item in composed)
        rows.append(dict(frame=frame, truth_x=truth_x, composed_x=composed_x,
                         truth_z=truth_z, composed_z=composed_z))

    if not rows:
        print(f"{concert_id}: no frame carries two characters the composed rule resolves")
        return
    errors_x = sorted(abs(row["composed_x"] - row["truth_x"]) for row in rows)
    errors_z = sorted(abs(row["composed_z"] - row["truth_z"]) for row in rows)
    p90_x = errors_x[int(round(0.9 * (len(errors_x) - 1)))]
    p90_z = errors_z[int(round(0.9 * (len(errors_z) - 1)))]
    print(
        f"{concert_id}: {len(rows)} frames with two resolved characters | "
        f"spread X error med {statistics.median(errors_x):.3f} p90 {p90_x:.3f} "
        f"max {errors_x[-1]:.3f} | spread Z error med {statistics.median(errors_z):.3f} "
        f"p90 {p90_z:.3f} max {errors_z[-1]:.3f}"
    )
    for row in sorted(rows, key=lambda item: -item["truth_x"])[:3]:
        print(
            f"    f={row['frame']:6d} authored X {row['truth_x']:7.2f} "
            f"composed X {row['composed_x']:7.2f} | authored Z {row['truth_z']:6.2f} "
            f"composed Z {row['composed_z']:6.2f}"
        )


def main():
    """Score every concert named on the command line."""
    concerts = sys.argv[1:] or ["1060", "1084", "1093", "1177"]
    for concert_id in concerts:
        report(concert_id)


if __name__ == "__main__":
    main()
