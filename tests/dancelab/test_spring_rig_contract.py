"""Lane B P1 rig/config contract locks: compact-schema validity + builder degradation.

Three surfaces, no Unity runtime available locally (host has no mono/csc/dotnet --
C# correctness is proven by the Unity build gate, here by STATIC SOURCE LOCKS):

  1. Schema lock tests: the converter's own validator (validate_bundle) must PASS
     real converted output AND must FAIL crafted-bad documents (calibration rule:
     a gate that cannot fail is vacuous). Required fields, non-negative physics
     scalars, parent-precedes-child ordering, collider index ranges, kind payload
     presence -- all asserted against generated JSON, not memory.
  2. C# contract locks (source inspection): frozen API shape
     (SpringRigData / SpringRigBuilder in DanceLab.Runtime.Spring), the
     degradation behavior pinned literally (null guards -> warning + empty list;
     missing bone -> skip chain + log; never throws), proxy identification tag
     (DANCE_SPRING_PROXY prefix), and the placement-boundary rule: the builder
     must not reference ANY positioning-system symbol (RoutineDriver, GameCharacter,
     CameraFollower, FormationPlayer, PositioningDebugLog).
  3. Lookup-key lock: the folder-stem token rule derived from CostumeResolver
     spellings (character-owned L98-L105, shared parameterised L119-L133,
     RuntimeCastBuilder.FindBody padding L504/L510/L521) reimplemented in Python
     and exercised on the REAL cast bodyBundle strings shipped in the repo.

All paths resolve relative to the repo checkout; nothing touches other agent trees.
"""
import json
import re
import sys
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[2]
TOOL = REPO / "tools" / "physics_extract_dancelab.py"
SPRING_DIR = REPO / "Assets" / "DanceLab" / "Runtime" / "Spring"
SRC = Path("/home/ebarleb/umadump_repo/out/chara_physics")


def _load_converter():
    sys.path.insert(0, str(REPO / "tools"))
    import physics_extract_dancelab as mod
    return mod


conv = _load_converter()

BUILDER_CS = SPRING_DIR / "SpringRigBuilder.cs"
DATA_CS = SPRING_DIR / "SpringRigData.cs"

FORBIDDEN_PLACEMENT_SYMBOLS = [
    "RoutineDriver", "GameCharacter", "CameraFollower", "CameraTrack",
    "FormationPlayer", "PositioningDebugLog", "SnapToFloor", "GroundFeet",
    "ApplyPose", "HostPos", "anchorMaxDrift",
]


@pytest.fixture(scope="module")
def converted_body(tmp_path_factory):
    """Convert the song-1081 center body once; share across this module."""
    out = tmp_path_factory.mktemp("spring")
    rc = conv.main(["--only", "bdy1077_00", "--out", str(out),
                    "--manifest", "/nonexistent"])
    assert rc == 0
    path = out / "body_bdy1077_00.json"
    assert path.is_file(), "converter produced no output for bdy1077_00"
    return json.loads(path.read_text())


# ---------------------------------------------------------------------------
# 1. Schema lock tests (validator calibration: good passes, bad fails)
# ---------------------------------------------------------------------------

def test_validator_accepts_real_converted_output(converted_body):
    errs = conv.validate_bundle(converted_body)
    assert errs == [], f"real converted document rejected: {errs[:5]}"


def test_validator_rejects_missing_required_variant_payload():
    doc = _minimal_cloth_doc()
    del doc["variants"][0]["bones"]
    errs = conv.validate_bundle(doc)
    assert any("missing bones" in e for e in errs), errs


def test_validator_rejects_negative_physics_scalars():
    doc = _minimal_cloth_doc()
    doc["variants"][0]["bones"][0]["stf"] = -1.0
    doc["variants"][0]["colliders"][0]["rd"] = -0.5
    errs = conv.validate_bundle(doc)
    assert any("stf" in e for e in errs), errs
    assert any("negative radius" in e for e in errs), errs


def test_validator_rejects_bad_parent_ordering_and_ranges():
    doc = _minimal_cloth_doc()
    # child before parent violates pre-order flatten invariant
    doc["variants"][0]["bones"][1]["par"] = 5
    # out-of-range collider index
    doc["variants"][0]["bones"][0]["ci"] = [99]
    errs = conv.validate_bundle(doc)
    assert any("par" in e for e in errs), errs
    assert any("collider index" in e for e in errs), errs


def test_validator_rejects_schema_version_mismatch():
    doc = _minimal_cloth_doc()
    doc["schema"] = 99
    errs = conv.validate_bundle(doc)
    assert any("schema" in e for e in errs), errs


def test_validator_rejects_unknown_kind_and_rootless_forest():
    doc = _minimal_cloth_doc()
    doc["variants"][0]["kind"] = "quantum_flux"
    errs = conv.validate_bundle(doc)
    assert any("unknown kind" in e for e in errs), errs
    doc2 = _minimal_cloth_doc()
    doc2["variants"][0]["bones"][0]["par"] = 0  # self-parent: not < selfIndex, not -1
    errs2 = conv.validate_bundle(doc2)
    assert any("par" in e for e in errs2), errs2


def test_no_chain_is_rootless_in_real_output(converted_body):
    for v in converted_body["variants"]:
        if v.get("kind") != "cloth":
            continue
        roots = [b for b in v["bones"] if b["par"] == -1]
        assert roots, f"{v['name']}: cloth variant with no chain root"


def test_collider_index_parallel_to_surviving_names(converted_body):
    """Every ci entry resolves to a collider whose nm appears in that bone's cnl."""
    for v in converted_body["variants"]:
        if v.get("kind") != "cloth":
            continue
        cols = v.get("colliders") or []
        for b in v["bones"]:
            for idx in b["ci"]:
                assert 0 <= idx < len(cols), (b["nm"], idx)
                assert cols[idx]["nm"] in b["cnl"], (b["nm"], idx)


# ---------------------------------------------------------------------------
# 2. C# contract locks (static source inspection)
# ---------------------------------------------------------------------------

def test_builder_source_exists_and_declares_frozen_api():
    src = BUILDER_CS.read_text()
    assert "namespace DanceLab.Runtime.Spring" in src
    assert re.search(r"public\s+static\s+List<SpringRig>\s+Build\s*\(\s*"
                     r"SpringRigData\s+data\s*,\s*Transform\s+characterRoot\s*\)", src), \
        "frozen surface SpringRigBuilder.Build(SpringRigData, Transform) -> List<SpringRig> broken"


def test_data_source_declares_frozen_types_and_schema():
    src = DATA_CS.read_text()
    assert "namespace DanceLab.Runtime.Spring" in src
    assert re.search(r"class\s+SpringRigData", src)
    assert "SchemaVersion = 1" in src
    assert re.search(r"class\s+SpringBoneDef", src)
    assert re.search(r"class\s+SpringColliderDef", src)
    assert re.search(r"class\s+SpringRigVariant", src)
    # JsonUtility wire model, matching repo convention (LabBootstrap blobs)
    assert "JsonUtility.FromJson<SpringRigData>" in src


def test_builder_degrades_on_null_inputs_without_throwing():
    src = BUILDER_CS.read_text()
    guard = re.search(
        r"if\s*\(\s*data\s*==\s*null\s*\|\|\s*characterRoot\s*==\s*null\s*\)\s*"
        r"\{[^}]*LogWarning[^}]*return\s+rigs?\s*;", src)
    assert guard, "Build must warn-and-return-empty on null data/root"
    assert "catch (Exception" in src, "per-variant/per-proxy failure containment missing"


def test_builder_skips_missing_bones_with_log():
    src = BUILDER_CS.read_text()
    assert re.search(r"bone '\{?def\.nm\}?'?[^\n]*not found under character root", src) \
        or ("not found under character root" in src and "chain entry skipped" in src), \
        "missing-bone skip + log line missing"
    # a dropped parent cascades: descendants go too
    assert "dropped because its parent" in src


def test_builder_never_touches_positioning_system():
    """Placement boundaries are pristine: the builder may not reference them."""
    for name in (BUILDER_CS, DATA_CS):
        src = name.read_text()
        for sym in FORBIDDEN_PLACEMENT_SYMBOLS:
            assert sym not in src, \
                f"{name.name} references positioning symbol '{sym}' (forbidden)"


def test_proxy_gameobjects_are_identifiable_and_render_inert():
    src = BUILDER_CS.read_text()
    assert 'ProxyNamePrefix = "DANCE_SPRING_PROXY_"' in src
    assert "DisableRenderers(go)" in src
    assert "DisableColliders(go)" in src
    # colliders disabled, not destroyed-with-reparent-loopholes; and comment
    # contract states why (floor/foot scans can never hit a proxy)
    assert re.search(r"colliders\[i\]\.enabled\s*=\s*false", src)


def test_plane_type_colliders_are_carried_but_not_instantiated():
    """ty=1 planes exist in real data but are native no-ops: carry, don't crash."""
    src = BUILDER_CS.read_text()
    assert "if (def.ty != 0 && def.ty != 2)" in src
    data = DATA_CS.read_text()
    assert "type 1 = plane" in data or "1 = plane" in data


def test_loader_returns_null_on_bad_input_never_throws():
    src = DATA_CS.read_text()
    assert re.search(r"catch\s*\(\s*Exception", src)
    assert re.search(r"doc\.schema\s*!=\s*SchemaVersion", src)
    assert "return null" in src


def test_runtime_reads_only_compact_json_no_archives_or_sqlite():
    # Scan CODE only: doc comments legitimately SAY "never parses sqlite/dumps";
    # what must not exist is an executable reference to any archive/sqlite API.
    data = DATA_CS.read_text()
    code = re.sub(r"//[^\n]*", "", data)                # line comments
    code = re.sub(r"/\*.*?\*/", "", code, flags=re.S)   # block comments
    code = re.sub(r'///[^\n]*', "", code)               # xml-doc lines
    low = code.lower()
    for banned in ("sqlite", "unitypy", "assetbundle", "binaryformatter",
                   "csharparchive", "file.openread", ".db"):
        assert banned not in low, f"runtime config layer must not touch {banned!r} (code)"
    assert "Resources.Load<TextAsset>" in code
    assert "File.ReadAllText" in code  # DANCE_SPRING_DIR dev override only


# ---------------------------------------------------------------------------
# 3. Lookup-key lock (CostumeResolver spelling alignment, cited lines)
# ---------------------------------------------------------------------------

def test_token_rule_on_real_cast_bundle_spellings():
    """Repo-shipped cast files pin the exact BodyChoice.bundle spellings."""
    stems = set()
    for song in ("1081", "1048"):
        cast = json.loads((REPO / "Assets" / "DanceLab" / "Resources" / "dance"
                           / f"cast_{song}.json").read_text())
        for m in cast["members"]:
            bb = m["bodyBundle"]
            stem = conv.folder_stem_for(bb)
            assert stem, f"no folder stem derivable from {bb}"
            stems.add(stem)
    # every test-cast body must convert cleanly (coverage test proves conversion;
    # this test proves the KEY matches what cast files actually carry)
    assert stems >= {"body_bdy1077_00", "body_bdy1021_00", "body_bdy1004_00"}


def test_costume_resolver_citations_exist_in_repo_sources():
    """Pin the cited line evidence so drift in CostumeResolver trips this test."""
    cr = (REPO / "Assets" / "DanceLab" / "Runtime" / "CostumeResolver.cs").read_text()
    assert '$"{folder}/{prefab}"' in cr          # L102 bundle spelling
    assert "pfb_bdy{dress.Value.charaId}_{dress.Value.bodySub:d2}" in cr  # L99
    assert "_{variant:d2}_{height}_{shape}_{bust}" in cr                  # L123
    rcb = (REPO / "Assets" / "DanceLab" / "Runtime" / "RuntimeCastBuilder.cs").read_text()
    assert "3d/chara/body/bdy{folderKey:0000}_{sub:00}/pfb_bdy{folderKey:0000}_{sub:00}" in rcb


# ---------------------------------------------------------------------------
# helpers
# ---------------------------------------------------------------------------

def _minimal_cloth_doc():
    bone = lambda nm, par: {
        "nm": nm, "par": par, "stf": 100.0, "drf": 50.0, "grav": 10.0,
        "cr": 0.01, "enc": 1, "cnl": ["Col_A"], "ci": [0], "lim": 1,
        "amin": [10.0, 10.0, 0.0], "amax": [10.0, 10.0, 0.0], "msar": 1.0,
        "esb": 1, "wnd": [1.0, 1.0, 0.0, 0.0],
    }
    return {
        "schema": 1,
        "bundle": "3d/chara/body/bdy9999_00",
        "family": "body",
        "runtimeKeys": ["3d/chara/body/bdy9999_00/pfb_bdy9999_00"],
        "defaults": {"provenance": "decoded-defaults", "suppressionLength": 1.0,
                     "warmUpTime": 1.0, "is60fps": 1},
        "variants": [{
            "kind": "cloth", "name": "cloth00",
            "bones": [bone("A", -1), bone("B", 0)],
            "colliders": [{"nm": "Col_A", "tg": "Hip", "ot": 0, "of": [0, 0, 0],
                           "of2": [0, 0, 0], "rd": 0.5, "ds": 0.0, "nrm": [0, 0, 0],
                           "ty": 0, "inn": 0}],
            "connected": [{"b1": "A", "b2": "B", "i": 0.3, "fold": 0}],
            "wind": {"en": [1, 1], "ca": [0, 0], "cy": [0.7, 1.4, 0.6, 1.2],
                     "aw": [22, 16, 38, 30]},
            "hipMove": {"en": 1, "id": 0.01, "md": 0.03, "uc": 0},
        }],
    }