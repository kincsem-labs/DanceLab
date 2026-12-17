#!/usr/bin/env python3
"""Static verification gates for DanceLab - deterministic, no Unity required.

Run from the repository root (or pass an alternate root as argv[1]):

    python3 scripts/verify_static_gates.py [ROOT]

Exit 0 when every gate passes, 1 when any gate fails, 2 on internal error.
Stdlib only, no network access, no writes, no git required: it inspects the
checked-out tree, so it runs identically on the kincsem Linux box, on macOS,
and on a fresh clone. Intended as a pre-push review gate alongside
scripts/ci_local.sh (which additionally needs dotnet and/or the Unity editor).

Gates
  1. no-conflict-markers    no tracked text file contains git merge-conflict
                            markers (they silently corrupt Unity .meta files
                            and produce duplicate/invalid asset guids)
  2. asset-meta-integrity   every file and folder under Assets/ has exactly
                            one sibling .meta, and every .meta has a target
  3. meta-guid-unique       no two conflict-free .meta files claim the same
                            32-hex guid
  4. script-guids-resolve   every fileID-11500000 m_Script guid referenced by
                            a scene or prefab resolves to a shipped .cs.meta
                            guid (an unresolved guid is the documented silent
                            "referenced script is missing" runtime failure).
                            References from .asset/.mat/.controller files are
                            reported as WARN, not FAIL: a package-owned script
                            (e.g. URP renderer features listed in
                            Packages/manifest.json) legitimately points outside
                            Assets/, and offline static analysis cannot tell
                            the two apart without the package cache.
  5. asmdef-graph           every .asmdef parses, names are unique, every
                            reference resolves (repo asmdef name or engine/
                            package guid hex) and the reference graph is
                            acyclic
  6. dance-resources        every Resources/dance JSON parses; each cast file
                            points at an existing formation resource and at a
                            routine id that exists; timeline Hz agrees across
                            the cast/routine/formation/camera family of one
                            concert (numeric values compared, so 60 == 60.0)
  7. editor-version-parity  ProjectSettings/ProjectVersion.txt agrees with
                            the unityVersion pinned in .github/workflows/
                            build.yml and with the unityci editor image tag

Ownership policy hook (gate 5): FORBIDDEN_ASMDEF_REFS maps an assembly name
to reference names it must never declare. The table is intentionally EMPTY
today because the repo ships a single asmdef (Runtime/Stubs/umamusume);
when a Core/Visual/Physics assembly split lands, add rows such as
{"DanceLab.Core": ["DanceLab.Visual", "DanceLab.Physics"]} and this gate
starts enforcing the boundary with no further changes.
"""

import json
import os
import re
import sys

SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))
DEFAULT_ROOT = os.path.dirname(SCRIPT_DIR)

# Flags are baked into compilation on purpose: Pattern.search()/match() take
# pos/endpos positionally, so a stray flags argument there silently changes
# the search offset instead of enabling MULTILINE.
GUID_RE = re.compile(r"^guid:\s*([0-9a-f]{32})\s*$", re.MULTILINE)
SCRIPT_REF_RE = re.compile(
    r"m_Script:\s*\{fileID:\s*(\d+),\s*guid:\s*([0-9a-f]{32})")
HEX32_RE = re.compile(r"^[0-9a-f]{32}$")
EDITOR_VERSION_RE = re.compile(r"^m_EditorVersion:\s*(\S+)\s*$", re.MULTILINE)
UNITY_PIN_RE = re.compile(r"^\s*unityVersion:\s*(\S+)\s*$", re.MULTILINE)

# Built by repetition so this scanner never matches its own source and no
# angle-bracket literal sits in the file verbatim.
CONFLICT_PREFIX_OPEN = "<" * 7
CONFLICT_PREFIX_CLOSE = ">" * 7
CONFLICT_EXACT_MID = "=" * 7

SKIP_DIRS = {".git"}
TEXT_SCAN_EXTS = {".md", ".markdown"}  # setext headings make these noisy

FORBIDDEN_ASMDEF_REFS = {}  # see module docstring; empty until splits land


def iter_files(root):
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames[:] = sorted(d for d in dirnames if d not in SKIP_DIRS)
        for name in sorted(filenames):
            yield os.path.join(dirpath, name)


def read_text(path):
    try:
        with open(path, "rb") as fh:
            return fh.read().decode("utf-8")
    except (UnicodeDecodeError, OSError):
        return None  # binary or unreadable; skipped by text gates


def rel(root, path):
    return os.path.relpath(path, root)


def conflict_lines(text):
    out = []
    for lineno, line in enumerate(text.splitlines(), 1):
        stripped = line.rstrip("\r")
        if stripped.startswith(CONFLICT_PREFIX_OPEN) or \
                stripped.startswith(CONFLICT_PREFIX_CLOSE) or \
                stripped == CONFLICT_EXACT_MID:
            out.append(lineno)
    return out


def gate_conflict_markers(root):
    """Gate 1: no merge-conflict markers in any decodable text file."""
    fails = []
    scanned = 0
    for path in iter_files(root):
        ext = os.path.splitext(path)[1].lower()
        if ext in TEXT_SCAN_EXTS:
            continue
        text = read_text(path)
        if text is None:
            continue
        scanned += 1
        for lineno in conflict_lines(text):
            fails.append("%s:%d: conflict marker at line start"
                         % (rel(root, path), lineno))
    return scanned, fails, []


def gate_meta_integrity(root):
    """Gate 2: one .meta per file/folder under Assets/, none orphaned."""
    assets = os.path.join(root, "Assets")
    if not os.path.isdir(assets):
        return 0, ["Assets/ directory missing"], []
    missing = []
    orphans = []
    for dirpath, dirnames, filenames in os.walk(assets):
        dirnames[:] = sorted(d for d in dirnames if d not in SKIP_DIRS)
        entries = [(os.path.join(dirpath, d), True) for d in dirnames]
        entries += [(os.path.join(dirpath, f), False) for f in filenames]
        for path, is_dir in entries:
            meta = path + ".meta"
            if os.path.basename(path).endswith(".meta"):
                target = path[:-len(".meta")]
                if not os.path.exists(target):
                    orphans.append(rel(root, path))
            elif not os.path.exists(meta):
                missing.append(rel(root, path) + ("/" if is_dir else ""))
    fails = ["missing .meta: %s" % m for m in sorted(missing)]
    fails += ["orphan .meta (no target): %s" % o for o in sorted(orphans)]
    counted = len(missing) + len(orphans)
    return counted, fails, []


def collect_meta_guids(root):
    """guid -> [meta paths]; conflicted metas are excluded and reported."""
    assets = os.path.join(root, "Assets")
    by_guid = {}
    conflicted = []
    clean = 0
    for dirpath, dirnames, filenames in os.walk(assets):
        for name in sorted(filenames):
            if not name.endswith(".meta"):
                continue
            path = os.path.join(dirpath, name)
            text = read_text(path)
            if text is None:
                continue
            if conflict_lines(text):
                conflicted.append(rel(root, path))
                continue
            match = GUID_RE.search(text)
            if match:
                clean += 1
                by_guid.setdefault(match.group(1), []).append(
                    rel(root, path))
    return by_guid, conflicted, clean


def gate_guid_unique(root):
    by_guid, _, clean = collect_meta_guids(root)
    fails = []
    for guid, paths in sorted(by_guid.items()):
        if len(paths) > 1:
            fails.append("guid %s claimed by: %s" % (guid, ", ".join(paths)))
    return clean, fails, []


def gate_script_guids(root):
    """Scenes/prefabs must resolve m_Script guids; other refs warn."""
    cs_guids_map = {}
    assets = os.path.join(root, "Assets")
    for path in iter_files(assets):
        if not path.endswith(".cs.meta"):
            continue
        text = read_text(path)
        if not text:
            continue
        match = GUID_RE.search(text)
        if match:
            cs_guids_map[match.group(1)] = rel(root, path)
    ref_exts = {".unity", ".prefab", ".asset", ".mat", ".controller"}
    hard_exts = {".unity", ".prefab"}
    fails = []
    warns = []
    checked = 0
    for path in iter_files(assets):
        if os.path.splitext(path)[1].lower() not in ref_exts:
            continue
        text = read_text(path)
        if text is None:
            continue
        for lineno, line in enumerate(text.splitlines(), 1):
            match = SCRIPT_REF_RE.search(line)
            if not match:
                continue
            file_id, guid = match.groups()
            if file_id != "11500000":
                continue
            checked += 1
            if guid in cs_guids_map:
                continue
            entry = "%s:%d: m_Script guid %s resolves to no .cs.meta" \
                % (rel(root, path), lineno, guid)
            if os.path.splitext(path)[1].lower() in hard_exts:
                fails.append(entry)
            else:
                warns.append(entry + " (possibly package-owned)")
    return checked, fails, warns


def load_asmdefs(root):
    assets = os.path.join(root, "Assets")
    return sorted(p for p in iter_files(assets) if p.endswith(".asmdef"))


def gate_asmdef_graph(root):
    fails = []
    names = {}
    parsed = []
    for path in load_asmdefs(root):
        text = read_text(path)
        if text is None:
            fails.append("%s: unreadable" % rel(root, path))
            continue
        try:
            doc = json.loads(text)
        except ValueError as exc:
            fails.append("%s: invalid JSON (%s)" % (rel(root, path), exc))
            continue
        if not isinstance(doc, dict) or not isinstance(doc.get("name"), str):
            fails.append("%s: missing string 'name'" % rel(root, path))
            continue
        refs = doc.get("references")
        if not isinstance(refs, list):
            fails.append("%s: 'references' is not a list" % rel(root, path))
            continue
        name = doc["name"]
        if name in names:
            fails.append("duplicate asmdef name %s: %s and %s"
                         % (name, names[name], rel(root, path)))
            continue
        names[name] = rel(root, path)
        parsed.append((name, refs))
    edges = {}
    for name, refs in parsed:
        edges[name] = []
        for ref in refs:
            if not isinstance(ref, str) or not ref:
                fails.append("%s: non-string reference %r"
                             % (names.get(name, "?"), ref))
                continue
            if HEX32_RE.match(ref):
                continue  # engine/package assembly guid: legal, opaque here
            if ref in names:
                edges[name].append(ref)
                continue
            fails.append("%s: reference '%s' matches no repo asmdef name "
                         "and is not a 32-hex package guid"
                         % (names[name], ref))
    # cycle detection (iterative DFS)
    WHITE, GRAY, BLACK = 0, 1, 2
    color = {n: WHITE for n in edges}
    for start in sorted(edges):
        if color[start] != WHITE:
            continue
        stack = [(start, iter(edges[start]))]
        color[start] = GRAY
        while stack:
            node, it = stack[-1]
            descended = False
            for nxt in it:
                if color.get(nxt) == GRAY:
                    fails.append("asmdef reference cycle involving '%s'" % nxt)
                    stack = []
                    descended = True
                    break
                if color.get(nxt) == WHITE:
                    color[nxt] = GRAY
                    stack.append((nxt, iter(edges[nxt])))
                    descended = True
                    break
            if not stack:
                break
            if descended:
                continue
            color[node] = BLACK
            stack.pop()
    # ownership policy (empty until an assembly split lands; see docstring)
    for owner, banned in sorted(FORBIDDEN_ASMDEF_REFS.items()):
        if owner not in edges:
            continue
        for ref in sorted(edges[owner]):
            if ref in banned:
                fails.append("policy: %s must not reference %s"
                             % (owner, ref))
    return len(parsed), fails, []


def _hz_key(value):
    try:
        return ("num", round(float(value), 6))
    except (TypeError, ValueError):
        return ("str", str(value))


def gate_dance_resources(root):
    res_dir = os.path.join(root, "Assets", "DanceLab", "Resources", "dance")
    fails = []
    if not os.path.isdir(res_dir):
        return 0, ["Resources/dance directory missing"], []

    def family(prefix):
        out = {}
        for name in sorted(os.listdir(res_dir)):
            if name.startswith(prefix + "_") and name.endswith(".json"):
                path = os.path.join(res_dir, name)
                stem = name[len(prefix) + 1:-len(".json")]
                try:
                    with open(path, encoding="utf-8") as fh:
                        out[stem] = json.load(fh)
                except (ValueError, OSError) as exc:
                    fails.append("%s_%s.json: unparseable (%s)"
                                 % (prefix, stem, exc))
        return out

    casts = family("cast")
    routines = family("routine")
    formations = family("formation")
    cameras = family("camera")
    parsed_count = sum(len(x) for x in
                       (casts, routines, formations, cameras))

    routine_ids = {}
    for stem, doc in sorted(routines.items()):
        rid = doc.get("id") if isinstance(doc, dict) else None
        if not isinstance(rid, str) or not rid:
            fails.append("routine_%s.json: missing string 'id'" % stem)
            continue
        if rid in routine_ids:
            fails.append("routine id '%s' duplicated by routine_%s.json and "
                         "routine_%s.json" % (rid, routine_ids[rid], stem))
            continue
        routine_ids[rid] = stem

    for stem, doc in sorted(casts.items()):
        if not isinstance(doc, dict):
            fails.append("cast_%s.json: not an object" % stem)
            continue
        members = doc.get("members")
        if not isinstance(members, list) or not members:
            fails.append("cast_%s.json: 'members' missing or empty" % stem)
        formation = doc.get("formationResource")
        if not isinstance(formation, str) or not formation:
            fails.append("cast_%s.json: 'formationResource' missing" % stem)
        else:
            target = formation if formation.endswith(".json") \
                else formation + ".json"
            if not os.path.isfile(os.path.join(res_dir, target)):
                fails.append("cast_%s.json: formationResource '%s' has no "
                             "file" % (stem, formation))
        routine_ref = doc.get("routine")
        if not isinstance(routine_ref, str) or not routine_ref:
            fails.append("cast_%s.json: 'routine' missing" % stem)
        elif routine_ref not in routine_ids:
            fails.append("cast_%s.json: routine '%s' matches no routine_*.json "
                         "'id'" % (stem, routine_ref))
        hz_values = {}
        cast_hz = doc.get("timelineHz")
        if cast_hz is not None:
            hz_values["cast_%s.json" % stem] = cast_hz
        if isinstance(routine_ref, str) and routine_ref in routine_ids:
            rdoc = routines[routine_ids[routine_ref]]
            if isinstance(rdoc, dict) and rdoc.get("timelineHz") is not None:
                hz_values["routine_%s.json" % routine_ids[routine_ref]] = \
                    rdoc["timelineHz"]
        fdoc = formations.get(stem)
        if isinstance(fdoc, dict) and fdoc.get("timelineHz") is not None:
            hz_values["formation_%s.json" % stem] = fdoc["timelineHz"]
        cdoc = cameras.get(stem)
        if isinstance(cdoc, dict) and cdoc.get("timelineHz") is not None:
            hz_values["camera_%s.json" % stem] = cdoc["timelineHz"]
        distinct = {_hz_key(v) for v in hz_values.values()}
        if len(distinct) > 1:
            detail = ", ".join("%s=%s" % (k, hz_values[k])
                               for k in sorted(hz_values))
            fails.append("cast_%s.json: timeline Hz disagrees across family "
                         "(%s)" % (stem, detail))
    return parsed_count, fails, []


def gate_editor_version_parity(root):
    pv_path = os.path.join(root, "ProjectSettings", "ProjectVersion.txt")
    wf_path = os.path.join(root, ".github", "workflows", "build.yml")
    text = read_text(pv_path)
    if text is None:
        return 0, ["ProjectVersion.txt unreadable"], []
    match = EDITOR_VERSION_RE.search(text)
    if not match:
        return 0, ["ProjectVersion.txt has no m_EditorVersion line"], []
    version = match.group(1)
    wf = read_text(wf_path)
    if wf is None:
        return 0, ["build.yml unreadable"], []
    fails = []
    pin = UNITY_PIN_RE.search(wf)
    if not pin:
        fails.append("build.yml pins no unityVersion")
    elif pin.group(1) != version:
        fails.append("build.yml unityVersion %s != ProjectVersion.txt %s"
                     % (pin.group(1), version))
    image_hits = [line.strip() for line in wf.splitlines()
                  if "unityci/editor:" in line]
    if not image_hits:
        fails.append("build.yml references no unityci/editor image")
    elif not any(version in line for line in image_hits):
        fails.append("unityci editor image tag does not carry %s: %s"
                     % (version, "; ".join(image_hits)))
    return 1, fails, []


GATES = [
    ("no-conflict-markers", gate_conflict_markers),
    ("asset-meta-integrity", gate_meta_integrity),
    ("meta-guid-unique", gate_guid_unique),
    ("script-guids-resolve", gate_script_guids),
    ("asmdef-graph", gate_asmdef_graph),
    ("dance-resources", gate_dance_resources),
    ("editor-version-parity", gate_editor_version_parity),
]


def main(argv):
    root = os.path.abspath(argv[1]) if len(argv) > 1 else DEFAULT_ROOT
    if not os.path.isdir(root):
        print("verify_static_gates: no such root: %s" % root, file=sys.stderr)
        return 2
    print("verify_static_gates: root=%s" % root)
    total = len(GATES)
    passed = 0
    failed = 0
    for index, (name, fn) in enumerate(GATES, 1):
        count, fails, warns = fn(root)
        if fails:
            failed += 1
            status = "FAIL"
        else:
            passed += 1
            status = "PASS"
        detail = " (%s)" % count if count is not None else ""
        if warns:
            detail += " [%d warning(s)]" % len(warns)
        print("[%d/%d] %-24s %s%s" % (index, total, name, status, detail))
        for line in fails:
            print("        - %s" % line)
        for line in warns:
            print("        warn: %s" % line)
    print("SUMMARY: %d passed, %d failed" % (passed, failed))
    if failed:
        print("VERIFY_STATIC_GATES_FAILED")
        return 1
    print("VERIFY_STATIC_GATES_OK")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))