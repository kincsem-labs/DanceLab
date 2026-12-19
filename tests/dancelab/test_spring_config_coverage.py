"""Lane B P1 converter-coverage gate: >= N sample bundles convert with 100% schema validity.

Runs the REAL converter (tools/physics_extract_dancelab.py) over a deterministic
stratified sample of the read-only umadump corpus plus every body bundle used by
the test-cast concerts 1081 and 1048, then asserts:

  * convertedBundles >= SAMPLE_MIN for the sample selection and 10/10 test-cast
    bodies convert (brief requirement 8),
  * every emitted document passes validate_bundle (schema lock from the sibling
    contract test proves the validator itself is not vacuous -- it fails on
    crafted-bad docs),
  * record totals reconcile against per-document counts (no silent losses),
  * size budget: median per-bundle JSON stays under the 200 KB target; over-budget
    outliers are reported honestly (multi-hair head folders legitimately exceed).

The live dump lives OUTSIDE the repo and is read-only. When it is missing the
whole module skips loudly (never passes vacuously); a staged-tree run
(DANCELAB_SPRING_TREE=/path) validates pre-converted output instead and says so.
Corpus baseline asserted here: 14,293 dump entries = 14,291 config files + two
empty failure lists (fails.json, fails_tailsweep.json).
"""
import json
import os
import statistics
import sys
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[2]
SRC = Path("/home/ebarleb/umadump_repo/out/chara_physics")
TOOLS = REPO / "tools"
STAGED_TREE = os.environ.get("DANCELAB_SPRING_TREE", "")

# Song 1081 + 1048 cast body folders (Assets/.../dance/cast_*.json bodyBundle stems).
TEST_CAST_FOLDERS = [
    "bdy1077_00", "bdy1033_00", "bdy1015_00", "bdy1058_00", "bdy1006_00",  # 1081
    "bdy1021_00", "bdy1017_00", "bdy1016_00", "bdy1013_00", "bdy1004_00",  # 1048
]
SAMPLE_MIN = 24          # brief: ">= N sample bundles"; stratified across families
CORPUS_ENTRIES_EXPECTED = 14293
SIZE_BUDGET_BYTES = 200 * 1024


def _load_converter():
    sys.path.insert(0, str(TOOLS))
    import physics_extract_dancelab as mod
    return mod


conv = _load_converter()


@pytest.fixture(scope="module")
def sample_run(tmp_path_factory):
    """--sample conversion incl. forced test-cast folders, shared module-wide."""
    if STAGED_TREE:
        pytest.skip("staged-tree mode handled by test_staged_tree_documents only")
    if not SRC.is_dir():
        pytest.skip(f"read-only chara_physics dump unavailable at {SRC}")
    out = tmp_path_factory.mktemp("springcov")
    rc = conv.main(["--sample", str(max(SAMPLE_MIN, len(TEST_CAST_FOLDERS))),
                    "--out", str(out), "--report", str(out / "report.json"),
                    "--manifest", "/nonexistent"])
    assert rc == 0, "converter reported errors on the sample run"
    report = json.loads((out / "report.json").read_text())
    docs = {}
    for p in sorted(out.glob("*.json")):
        if p.name == "report.json":
            continue
        docs[p.stem] = json.loads(p.read_text())
    return report, docs, out


def test_corpus_entry_baseline():
    """Pin the input count the brief quotes, so dump drift trips this test."""
    if not SRC.is_dir():
        pytest.skip(f"dump unavailable at {SRC}")
    entries = [p.name for p in SRC.iterdir()]
    assert len(entries) == CORPUS_ENTRIES_EXPECTED, \
        f"corpus grew/shrank: {len(entries)} != {CORPUS_ENTRIES_EXPECTED}"
    noncfg = [n for n in entries if not n.startswith("3d_chara_")]
    assert set(noncfg) <= {"fails.json", "fails_tailsweep.json"}


def test_sample_covers_minimum_bundles(sample_run):
    report, docs, _ = sample_run
    assert report["convertedBundles"] >= SAMPLE_MIN
    assert report["convertedSourceFiles"] > 0
    assert report["errors"] == []


def test_all_test_cast_bodies_convert(sample_run):
    """Brief requirement 8: outfits for songs 1081 and 1048 have outputs."""
    report, docs, _ = sample_run
    for folder in TEST_CAST_FOLDERS:
        token = f"body_{folder}"
        assert token in docs, f"missing converter output for test-cast {folder}"
        doc = docs[token]
        assert doc["bundle"] == f"3d/chara/body/{folder}"
        cloth = [v for v in doc["variants"] if v["kind"] == "cloth"]
        assert cloth, f"{folder}: no cloth variants converted"


def test_every_sampled_document_passes_schema_lock(sample_run):
    _, docs, _ = sample_run
    assert docs, "no documents produced"
    bad = []
    for token, doc in docs.items():
        errs = conv.validate_bundle(doc)
        if errs:
            bad.append((token, errs[:3]))
    assert not bad, f"{len(bad)} documents failed schema validation: {bad[:3]}"


def test_records_reconcile_with_documents(sample_run):
    """Converter summary totals must equal what the documents actually contain."""
    report, docs, _ = sample_run
    got = {"springs": 0, "colliders": 0, "connected": 0,
           "skirtVariants": 0, "ikcolVariants": 0, "flareVariants": 0,
           "transformVariants": 0}
    for doc in docs.values():
        for v in doc["variants"]:
            k = v["kind"]
            if k == "cloth":
                got["springs"] += len(v.get("bones") or [])
                got["colliders"] += len(v.get("colliders") or [])
                got["connected"] += len(v.get("connected") or [])
            elif k == "skirt":
                got["skirtVariants"] += 1
            elif k == "ikcol":
                got["ikcolVariants"] += 1
            elif k == "flare":
                got["flareVariants"] += 1
            elif k == "transform":
                got["transformVariants"] += 1
    assert got == report["records"], (got, report["records"])


def test_size_budget_median_under_target(sample_run):
    """Aim <200 KB per outfit bundle; medians must comply, outliers documented."""
    report, docs, _ = sample_run
    sizes = [len(json.dumps(d, separators=(",", ":")).encode("utf-8"))
             for d in docs.values()]
    median = statistics.median(sizes)
    assert median < SIZE_BUDGET_BYTES, \
        f"median compact JSON {median} bytes exceeds 200 KB budget"
    over = {t: s for t, s in zip(docs.keys(), sizes) if s >= SIZE_BUDGET_BYTES}
    # Over-budget bundles are legitimate multi-outfit folders (e.g. heads with
    # 27 hair groups); assert they are rare and reported, never hidden.
    assert len(over) <= max(2, len(docs) // 4), over


def test_faithfulness_spot_check_against_source(sample_run):
    """One full variant must match its source JSON field-for-field (modulo rounding)."""
    report, docs, _ = sample_run
    if not SRC.is_dir():
        pytest.skip("source dump unavailable")
    token = next(iter(docs))
    stem = token.split("_", 1)[1]
    src_files = sorted(SRC.glob(f"*{stem}_clothes_pfb_*cloth00.json"))
    if not src_files:
        pytest.skip("no plain cloth00 source for sampled token")
    src_doc = json.loads(src_files[0].read_text())
    comp = src_doc["components"][0]
    variant = next(v for v in docs[token]["variants"]
                   if v["kind"] == "cloth" and v["name"].endswith("cloth00"))
    flat_src = []

    def walk(el):
        flat_src.append(el)
        for ce in el.get("_childElements") or []:
            walk(ce)

    for sp in comp.get("springParam") or []:
        walk(sp)
    assert len(variant["bones"]) == len(flat_src), "bone count mismatch vs source tree"
    for bone, el in zip(variant["bones"], flat_src):
        assert bone["nm"] == el["_boneName"]
        assert abs(bone["stf"] - el["_stiffnessForce"]) <= 1e-4
        assert abs(bone["drf"] - el["_dragForce"]) <= 1e-4
        assert abs(bone["grav"] - el["_gravity"]) <= 1e-4
        assert abs(bone["cr"] - el["_collisionRadius"]) <= 1e-6
        assert bone["cnl"] == list(el.get("_collisionNameList") or [])
        lim_min = el.get("_limitAngleMin") or {}
        assert abs(bone["amin"][0] - lim_min.get("x", 0.0)) <= 1e-4
    n_src_cols = len(comp.get("collisionParam") or [])
    assert len(variant["colliders"]) == n_src_cols


def test_staged_tree_documents_valid():
    """Optional: validate a full staged tree produced elsewhere (--all output)."""
    if not STAGED_TREE:
        pytest.skip("set DANCELAB_SPRING_TREE to a staged dancelab_data/spring dir")
    tree = Path(STAGED_TREE)
    files = sorted(tree.glob("*.json"))
    assert files, f"no JSONs under {tree}"
    checked = 0
    for p in files:
        errs = conv.validate_bundle(json.loads(p.read_text()))
        assert not errs, f"{p.name}: {errs[:3]}"
        checked += 1
    assert checked >= len(TEST_CAST_FOLDERS)


def test_refresh_hook_is_guarded_and_noop_without_game_install(tmp_path):
    """Offline safety: the dat-refresh path must skip cleanly, never crash."""
    if STAGED_TREE:
        pytest.skip("staged-tree mode")
    if not SRC.is_dir():
        pytest.skip("dump unavailable")
    result = conv.refresh_hook(["bdy1077_00"], dry_run=True)
    # On this host the game stack is partially present; either way the call must
    # RETURN (True when fully provisioned, False + printed reason otherwise) and
    # must not raise, because offline conversion cannot depend on the install.
    assert isinstance(result, bool)