#!/usr/bin/env python3
"""Dumps the serialized type tree of a concert worksheet bundle.

The type tree is what tells Unity how the worksheet's nested structs are laid
out in the file. generate_worksheet_stubs.py turns that dump into the managed
classes the runtime binds against.

    dump_worksheet_typetree.py <data-root> <music-id> <output.json>
"""

import json
import os
import sys

# the extraction helpers live beside the other game dumping tools
TOOLS_DIR = os.environ.get("DANCELAB_EXTRACT_TOOLS", "/home/ebarleb/umadump/tools")
sys.path.insert(0, TOOLS_DIR)

import UnityPy
import layer2_extract as l
from pathlib import Path
from UnityPy.files import SerializedFile
from UnityPy.streams import EndianBinaryReader

UnityPy.config.FALLBACK_UNITY_VERSION = "2022.3.62f1"

MANIFEST = os.environ.get("DANCELAB_META_MANIFEST",
                          "/home/ebarleb/umadump/out/meta_manifest.json")
KEY_MAP = os.environ.get("DANCELAB_META_KEY_MAP",
                         "/home/ebarleb/umadump/out/hkey_map.json")


def find_manifest_row(manifest, name):
    """Finds one asset row in the meta manifest dump."""
    found = []

    def walk(node):
        if isinstance(node, dict):
            if node.get("name") == name:
                found.append(node)
            for value in node.values():
                walk(value)
        elif isinstance(node, list):
            for value in node:
                walk(value)

    walk(manifest)
    return found[0] if found else None


def flatten(root):
    """Turns the type tree into a flat list of node dictionaries."""
    entries = []

    def walk(node, level):
        entries.append({
            "level": level,
            "type": node.m_Type,
            "name": node.m_Name,
            "meta": node.m_MetaFlag,
            "size": node.m_ByteSize,
        })
        for child in node.m_Children:
            walk(child, level + 1)

    walk(root, 0)
    return entries


def main():
    if len(sys.argv) < 4:
        print("usage: dump_worksheet_typetree.py <data-root> <music-id> <output.json>")
        return 1

    data_root = Path(sys.argv[1])
    music_id = int(sys.argv[2])
    out_path = sys.argv[3]

    manifest = json.load(open(MANIFEST))
    keys = json.load(open(KEY_MAP))

    asset_name = f"cutt/cutt_son{music_id:04d}/son{music_id:04d}_camera"
    row = find_manifest_row(manifest, asset_name)
    if row is None:
        print(f"no manifest row for {asset_name}")
        return 1

    key = keys.get(row["url"], row.get("key"))
    path = data_root / "dat" / row["url"][:2] / row["url"]
    decrypted = l.decrypt(path.read_bytes(), key)
    stream, files = l.parse_bundle(decrypted)

    dumped = []
    for file_name, offset, size, _flags in files:
        cab = l.fix_cab(stream[offset:offset + size])
        serialized = SerializedFile(EndianBinaryReader(cab, "<"), None, name=file_name)
        for serialized_type in serialized.types:
            root = getattr(serialized_type, "node", None) or getattr(serialized_type, "nodes", None)
            if root is None:
                continue
            dumped.append({"file": file_name, "tree": flatten(root)})

    if not dumped:
        print("no type tree found in the bundle")
        return 1

    with open(out_path, "w") as handle:
        json.dump(dumped, handle)

    biggest = max(len(d["tree"]) for d in dumped)
    print(f"dumped {len(dumped)} type trees, largest has {biggest} nodes -> {out_path}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
