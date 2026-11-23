#!/usr/bin/env python3
"""Regenerates the LiveTimelineWorkSheet binding stubs from the game's type tree.

The installed game serializes its concert worksheets as a MonoBehaviour with a
large tree of nested structs. Unity only binds that data when the managed types
match the serialized layout, so this script reads the type tree straight out of
the installed bundle and writes matching C# classes.

The type tree is dumped with tools/dump_worksheet_typetree.py. The stubs are
split into several files so no single file grows past a readable size.
"""

import json
import os
import re
import sys

BUILTIN = {
    "int", "UInt8", "SInt64", "float", "string", "bool", "char",
    "SInt16", "UInt16", "UInt32", "SInt32", "double", "long", "Type*",
    "UInt64", "SInt8",
}

CS_TYPES = {
    "int": "int", "UInt8": "byte", "SInt64": "long", "float": "float",
    "string": "string", "bool": "bool", "char": "char", "SInt16": "short",
    "UInt16": "ushort", "UInt32": "uint", "SInt32": "int", "double": "double",
    "long": "long", "UInt64": "ulong", "SInt8": "sbyte", "Type*": "int",
    "unsigned int": "uint",
}

HEADER = """// generated from the game's own typetree node dump: field names, types and
// order match the serialized format exactly, so bundle data binds with no
// extraction step.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Gallop.Live.Cutt
{
"""


class Node:
    """One node of the serialized type tree."""

    def __init__(self, entry):
        self.level = entry["level"]
        self.type = entry["type"]
        self.name = entry["name"]
        self.meta = entry["meta"]
        self.size = entry["size"]
        self.children = []

    def __repr__(self):
        return f"{self.type} {self.name} meta={self.meta} size={self.size} kids={len(self.children)}"


def build_tree(flat):
    """Turns the flat node dump into a tree."""
    roots = []
    stack = []
    for entry in flat:
        node = Node(entry)
        while stack and stack[-1].level >= node.level:
            stack.pop()
        if stack:
            stack[-1].children.append(node)
        else:
            roots.append(node)
        stack.append(node)
    return roots[0]


def collect_composites(root):
    """Finds every composite struct the worksheet uses."""
    definitions = {}

    def walk(node):
        for child in node.children:
            if child.type not in BUILTIN and child.type != "Array" and child.children:
                current = definitions.get(child.type)
                if current is None or len(child.children) > len(current.children):
                    definitions[child.type] = child
            walk(child)

    walk(root)
    return definitions


def is_array(node):
    """True when a field node carries the array marker child."""
    return any(child.type == "Array" and child.name == "Array" for child in node.children)


def csharp_type(node, definitions):
    """Returns the C# type for a field node, or None when it has no binding."""
    if node.type == "Array":
        element = None
        for child in node.children:
            if child.type == "int" and child.name == "size":
                continue
            element = child
            break
        if element is None:
            return None
        element_type = csharp_type(element, definitions)
        if element_type is None:
            return None
        return element_type + "[]"
    if node.type in CS_TYPES:
        return CS_TYPES[node.type]
    if node.type.startswith("PPtr<"):
        return "UnityEngine.Object"
    if node.type in definitions:
        # the array marker is a child of the field, so a field whose type is the
        # element type is still a list when that marker is present
        if is_array(node):
            return node.type + "[]"
        return node.type
    return None


def safe_name(name):
    """Turns a serialized type name into a valid C# identifier."""
    cleaned = re.sub(r"[^A-Za-z0-9_]", "", name)
    if not cleaned or cleaned[0].isdigit():
        cleaned = "T" + cleaned
    return cleaned


def render_class(type_name, node, definitions):
    """Renders one struct as a C# class."""
    fields = []
    for child in node.children:
        # the array marker is a child of the field it belongs to, so it is
        # skipped here and the field type carries the list itself
        if child.type == "Array" and child.name == "Array":
            continue
        field_type = csharp_type(child, definitions)
        if field_type is None:
            continue
        fields.append((safe_name(child.name), field_type))

    lines = ["    [Serializable]", f"    public class {safe_name(type_name)}", "    {"]
    for field_name, field_type in fields:
        lines.append(f"        public {field_type} {field_name};")
    lines.append("    }")
    return "\n".join(lines)


def file_for(type_name):
    """Picks the output file a struct belongs in."""
    if "Motion" in type_name or "MotSeq" in type_name:
        return "LiveTimelineMotionStubs.cs"
    if any(word in type_name for word in ("Camera", "LookAt", "Fov", "Roll", "Shake", "Switcher", "Layer")):
        return "LiveTimelineCameraStubs.cs"
    if any(word in type_name for word in ("Timescale", "RipSync", "LipSync", "Fluctuation", "Vortex", "Fade")):
        return "LiveTimelineTimingStubs.cs"
    if any(word in type_name for word in ("Target", "Pos", "Rot", "Scale")):
        return "LiveTimelineMotionTargetStubs.cs"
    if type_name.startswith("LiveTimelineKey"):
        return "LiveTimelineKeyDataStubs.cs"
    if type_name.startswith("LiveTimeline"):
        return "LiveTimelineSequenceDataStubs.cs"
    return "LiveTimelinePrimitiveStubs.cs"


def main():
    if len(sys.argv) < 3:
        print("usage: generate_worksheet_stubs.py <typetree.json> <output-dir>")
        return 1

    tree_path = sys.argv[1]
    out_dir = sys.argv[2]

    data = json.load(open(tree_path))
    candidates = [d for d in data if len(d["tree"]) > 1000]
    if not candidates:
        print("no worksheet type tree found in the dump")
        return 1

    root = build_tree(candidates[0]["tree"])
    definitions = collect_composites(root)

    worksheet_fields = []
    for child in root.children:
        field_type = csharp_type(child, definitions)
        if field_type is None:
            continue
        worksheet_fields.append((child.name, field_type))

    rendered = {}
    emitted = set()

    def emit(type_name):
        if type_name in emitted or type_name not in definitions:
            return
        # the generic pointer helpers carry no fields of their own and their
        # names are not valid C# identifiers, so they are not needed
        if type_name.startswith("PPtr<"):
            return
        emitted.add(type_name)
        node = definitions[type_name]
        rendered[type_name] = render_class(type_name, node, definitions)
        for child in node.children:
            if child.type == "Array":
                for grandchild in child.children:
                    if grandchild.type == "int" and grandchild.name == "size":
                        continue
                    emit(grandchild.type)
            else:
                emit(child.type)

    for _, field_type in worksheet_fields:
        match = re.search(r"LiveTimeline\w+", field_type)
        if match:
            emit(match.group(0))

    worksheet = ["    [Serializable]", "    public class LiveTimelineWorkSheet : MonoBehaviour", "    {"]
    for field_name, field_type in worksheet_fields:
        worksheet.append(f"        public {field_type} {field_name};")
    worksheet.append("    }")
    rendered["LiveTimelineWorkSheet"] = "\n".join(worksheet)

    buckets = {}
    for type_name, text in rendered.items():
        buckets.setdefault(file_for(type_name), []).append(text)

    os.makedirs(out_dir, exist_ok=True)
    for file_name, texts in sorted(buckets.items()):
        path = os.path.join(out_dir, file_name)
        with open(path, "w") as handle:
            handle.write(HEADER + "\n".join(texts) + "\n}\n")
        print(f"{file_name}: {len(texts)} classes")

    print(f"worksheet fields: {len(worksheet_fields)}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
