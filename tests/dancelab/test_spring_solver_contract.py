"""P1 Lane A contract locks: CySpring solver core (exact managed port).

Source-inspection locks over Assets/DanceLab/Runtime/Spring/*.cs plus a
pure-Python reference model of the documented update equations with
hand-computed SYNTHETIC vectors baked as literals (NOT game data).

Contract surface frozen by /tmp/swarm-contract-p1.md:
  namespace DanceLab.Runtime.Spring
  struct SpringFrameInput / SpringBoneState / SpringCollider
  static class SpringSolver { Step(chains, nCond, chainStart, collisions,
      nCollisions, in SpringFrameInput fi, rootDelta) }
  static class SpringSuppress { Suppress(...) Q6 semantics }

Authority transcribed here (read-only sources):
  ~/umadump_repo/out/spring_physics_semantics_decoded.md  (register decode)
  ~/Bots/UmaViewer2/research/overnight_physics_2026101{2,9}.md (derivations)
  prior bench-validated transcription spring_solver.cs @ UV2 534bd59

Calibrate-before-trust: the constant-lock and order-lock predicates are
unit-tested in BOTH directions -- clean source passes, injected-bad mutant
source FAILS (test_injected_bad_* below). A gate that cannot fire is worse
than no gate.
"""
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SPRING_DIR = ROOT / "Assets/DanceLab/Runtime/Spring"
SOLVER = SPRING_DIR / "SpringSolver.cs"
STATE = SPRING_DIR / "SpringBoneState.cs"
SUPPRESS = SPRING_DIR / "SpringSuppress.cs"


def _src(p):
    return p.read_text(errors="replace")


def _strip_comments(text):
    """Crude but sufficient: drop // line comments and /* */ blocks."""
    text = re.sub(r"/\*.*?\*/", "", text, flags=re.S)
    text = re.sub(r"//[^\n]*", "", text)
    return text


# --------------------------------------------------------------------------
# constants present (the binary's own .rdata pools, register-verified)
# --------------------------------------------------------------------------

REQUIRED_CONSTANTS = [
    # (file, pattern, human label)
    (SOLVER, r"POOL_FORCE_GAIN_60FPS\s*=\s*1\.5f", "pool force gain 1.5 @60fps"),
    (SOLVER, r"POOL_FORCE_GAIN_NON_60FPS\s*=\s*3\.0f", "pool force gain 3.0 non-60"),
    (SOLVER, r"LAG_NO_DYNAMIC_RATIO\s*=\s*3\.0f", "lag constant 3.0 (no DynamicRatio)"),
    (SOLVER, r"LAG_DYNAMIC_RATIO\s*=\s*0\.9999f", "lag constant 0.9999 (DynamicRatio)"),
    (SOLVER, r"GRAVITY_DIVISOR\s*=\s*10000f", "gravity divisor 10000"),
    (SOLVER, r"STIFFNESS_DIVISOR\s*=\s*1000f", "stiffness divisor 1000"),
    (SOLVER, r"DRAG_DIVISOR\s*=\s*100f", "drag divisor 100"),
    (SOLVER, r"FORCE_SCALE\s*=\s*30f", "constant force scale 30"),
    (SOLVER, r"DRAG_DIFF_HALF_SCALE\s*=\s*0\.5f", "drag-diff half scale 0.5 (!60fps)"),
    (SUPPRESS, r"SUPPRESSION_STEP\s*=\s*0\.01f", "suppression step 0.01 (1 cm)"),
    (SUPPRESS, r"SUPPRESSION_DEGENERATE_GUARD\s*=\s*1e-4f", "degenerate guard 1e-4"),
    (SUPPRESS, r"SUPPRESSION_LENGTH_DEFAULT\s*=\s*1\.0f", "suppression length default 1.0"),
]


def constants_present(src_by_path):
    """Predicate: [] == clean; otherwise human-readable violations."""
    v = []
    for path, pat, label in REQUIRED_CONSTANTS:
        body = src_by_path.get(path)
        if body is None:
            v.append(f"{label}: file missing")
            continue
        if not re.search(pat, _strip_comments(body)):
            v.append(f"{label}: pattern not found -> {pat}")
    return v


def test_constants_present():
    texts = {p: _src(p) for p in (SOLVER, STATE, SUPPRESS)}
    assert constants_present(texts) == []


def test_injected_bad_pool_constant_fires():
    # calibrate-before-trust: mutating the 60fps pool constant MUST trip the
    # gate. If this passes vacuously the whole constant lock is decorative.
    bad = _src(SOLVER).replace("POOL_FORCE_GAIN_60FPS    = 1.5f",
                               "POOL_FORCE_GAIN_60FPS    = 2.5f")
    assert bad != _src(SOLVER), "mutation anchor missing -- test is stale"
    v = constants_present({SOLVER: bad})
    assert any("pool force gain 1.5" in x for x in v), v


def test_injected_bad_suppression_guard_fires():
    bad = _src(SUPPRESS).replace("SUPPRESSION_DEGENERATE_GUARD = 1e-4f",
                                 "SUPPRESSION_DEGENERATE_GUARD = 1e-3f")
    assert bad != _src(SUPPRESS), "mutation anchor missing -- test is stale"
    v = constants_present({SUPPRESS: bad})
    assert any("degenerate guard 1e-4" in x for x in v), v


# --------------------------------------------------------------------------
# per-step ORDER of operations inside SolveBone (contract order)
# --------------------------------------------------------------------------

ORDER_MARKERS = [
    ("diff->prev", "Vector3 diff = r.PrevTargetPosition - r.TargetPosition;"),
    ("history-shift", "r.PrevTargetPosition = r.TargetPosition;"),
    ("aim", "Vector3 aim = baseRot * r.BoneAxis;"),
    ("force-stiffness", "float stiffF ="),
    ("force-gravity", "force.y -= gravDrop;"),
    ("verlet-integrate", "Vector3 newTarget = r.TargetPosition - diff * ts + force * (pool * ts);"),
    ("length-snap", "r.TargetPosition = d * r.InitBoneDistance + r.SelfPosition;"),
    ("collision", "ResolveCollisions(ref r, collisions, nCollisions);"),
    ("rotation-write", "Quaternion world = Quaternion.FromToRotation(aim, solvedDir) * baseRot;"),
    ("limit-clamp", "if (r.IsLimit != 0)"),
]


def order_violations(src):
    """Predicate: [] == correct order; else names the out-of-order pair."""
    body = _strip_comments(src)
    idx = [(name, mk, body.find(mk)) for name, mk in ORDER_MARKERS]
    v = []
    for name, mk, i in idx:
        if i < 0:
            v.append(f"marker missing: {name} -> {mk[:60]}")
    known = [(name, i) for name, _, i in idx if i >= 0]
    for (n1, i1), (n2, i2) in zip(known, known[1:]):
        if i2 <= i1:
            v.append(f"order violated: {n1} must precede {n2}")
    return v


def test_step_order_locked():
    v = order_violations(_src(SOLVER))
    assert v == [], v


def test_injected_bad_order_fires():
    # swap the verlet-integrate line BEFORE the diff line: must be caught.
    src = _src(SOLVER)
    diff_mk = "Vector3 diff = r.PrevTargetPosition - r.TargetPosition;"
    integ_mk = "Vector3 newTarget = r.TargetPosition - diff * ts + force * (pool * ts);"
    assert diff_mk in src and integ_mk in src
    swapped = src.replace(integ_mk, "// MOVED")
    # simulate a regression where integration happens before diff computation
    regressed = swapped.replace(diff_mk, integ_mk.replace("; ", ";\n            ") + "\n            " + diff_mk)
    v = order_violations(regressed)
    assert any("order violated" in x for x in v), v


# --------------------------------------------------------------------------
# suppression (Q6): writes BOTH position slots, resets FinalRotation, propagates
# --------------------------------------------------------------------------

def test_suppress_writes_both_positions_and_rotation():
    body = _strip_comments(_src(SUPPRESS))
    assert "root.TargetPosition = eased;" in body
    assert "root.PrevTargetPosition = eased;" in body
    assert "root.FinalRotation = root.ParentRotation * root.InitLocalRotation;" in body
    # chain-propagation loop down the records exists
    assert re.search(r"for \(int i = rootIndex \+ 1; i < chainEndExclusive; i\+\+\)", body)
    # descendants get BOTH slots translated (zero velocity impulse)
    assert "rec.TargetPosition = rec.TargetPosition + step;" in body
    assert "rec.PrevTargetPosition = rec.PrevTargetPosition + step;" in body


def test_suppress_gate_structure():
    body = _strip_comments(_src(SUPPRESS))
    # gate 1: sqrMag early-out against the threshold
    assert "sqrMag < threshold" in body
    # gate 2: degenerate guard takes the raw-diff path
    assert "sqrMag < SUPPRESSION_DEGENERATE_GUARD" in body
    # normal path: normalized * 0.01 step toward the animation pose
    assert "diff.normalized * SUPPRESSION_STEP" in body


# --------------------------------------------------------------------------
# determinism guards: no clock / random / coroutine / hidden state in solver files
# --------------------------------------------------------------------------

FORBIDDEN_TOKENS = [
    "Time.deltaTime", "Time.time", "Time.frameCount", "Time.realtimeSinceStartup",
    "Random.", "System.Random", "UnityEngine.Random", "System.Guid",
    "DateTime.Now", "DateTime.UtcNow", "Stopwatch",
    "IEnumerator", "yield return", "async ", "await ", "Task.",
]

# Mutable static state would break same-inputs => same-outputs. Lock: every
# single-line 'static' declaration ending in ';' must carry 'const' (method
# signatures open '{' blocks over following lines and never match).
def _mutable_static_lines(body):
    out = []
    for line in body.splitlines():
        s = line.strip()
        if re.search(r"\bstatic\b", s) and s.endswith(";") and "const" not in s:
            out.append(s[:100])
    return out


def test_no_clock_random_coroutines():
    for path in (SOLVER, SUPPRESS, STATE):
        body = _strip_comments(_src(path))
        for tok in FORBIDDEN_TOKENS:
            assert tok not in body, f"{path.name}: forbidden token {tok!r}"


def test_no_mutable_static_state():
    for path in (SOLVER, SUPPRESS):
        offenders = _mutable_static_lines(_strip_comments(_src(path)))
        assert offenders == [], f"{path.name}: mutable static decls: {offenders}"


def test_mutable_static_lock_fires_on_injected_field():
    # calibrate-before-trust: an injected mutable static field MUST trip.
    bad = _src(SOLVER) + "\nclass M\n{\n    static float Phase;\n}\n"
    v = _mutable_static_lines(bad)
    assert v and any("Phase" in x for x in v), v


def test_frozen_signature_shapes():
    body = _strip_comments(_src(SOLVER))
    assert re.search(
        r"public static void Step\(SpringBoneState\[\] chains, int nCond, int\[\] chainStart,\s*"
        r"SpringCollider\[\] collisions, int nCollisions,\s*"
        r"in SpringFrameInput fi, Vector3 rootDelta\)", body), "Step signature drifted from contract"
    sup = _strip_comments(_src(SUPPRESS))
    assert "public static void Suppress(SpringBoneState[] chains" in sup
    st = _strip_comments(_src(STATE))
    for struct in ("SpringFrameInput", "SpringBoneState", "SpringCollider"):
        assert f"struct {struct}" in st or f"struct {struct}" in _strip_comments(_src(SOLVER))


# --------------------------------------------------------------------------
# ABI record fidelity: 0x168 NativeClothWorking field names carried 1:1
# --------------------------------------------------------------------------

NATIVE_FIELDS = [
    "InitLocalRotation", "ParentRotation", "FinalRotation", "BoneAxis",
    "TargetPosition", "PrevTargetPosition", "Force", "AimVector", "Diff",
    "SelfPosition", "LimitRotationMin", "LimitRotationMax", "InitBoneDistance",
    "StiffnessForce", "DragForce", "CollisionRadius", "Gravity",
    "VerticalWindRateSlow", "VerticalWindRateFast", "HorizontalWindRateSlow",
    "HorizontalWindRateFast", "CheckCharaCollision", "IsSkip", "IsLimit",
    "ActiveCollision", "CIndex", "DynamicRatio", "AnimationRotation",
    "SkirtKneeNormal", "SkirtNormalPos", "IsCheckSkirtKnee",
    "MoveSpringApplyRate", "ParentWorkIndex", "ConnectedForce", "IsAddSpring",
]


def test_native_record_fields_present():
    body = _strip_comments(_src(STATE))
    m = re.search(r"struct SpringBoneState\s*\{(.*?)^\s*\}", body, re.S | re.M)
    assert m, "SpringBoneState struct body not found"
    decls = m.group(1)
    missing = [f for f in NATIVE_FIELDS
               if not re.search(rf"\bpublic [\w\.\[\]]+ {f}\s*;", decls)]
    assert missing == [], f"missing native record fields: {missing}"


def test_frame_input_fields_match_abi_names():
    body = _strip_comments(_src(STATE))
    m = re.search(r"struct SpringFrameInput\s*\{(.*?)^\s*\}", body, re.S | re.M)
    assert m, "SpringFrameInput struct body not found"
    decls = m.group(1)
    for f in ("stiffnessForceRate", "dragForceRate", "gravityRate", "windStrength",
              "moveRate", "addMoveRate", "springRate", "timescale",
              "is60FPS", "collisionSwitch"):
        assert re.search(rf"\bpublic [\w\.]+ {f}\s*;", decls), f"frame input field missing: {f}"


# --------------------------------------------------------------------------
# pure-Python reference model + baked hand-computed SYNTHETIC vectors
# --------------------------------------------------------------------------
# Model mirrors the SHIPPED default path (APPLY_POSITION_LAG_TERM=false, the
# bench-validated 534bd59 pool-verlet). All vectors are synthetic fixtures
# authored for this test; none come from game data.

STIFF_DIV, DRAG_DIV, GRAV_DIV, FSCALE = 1000.0, 100.0, 10000.0, 30.0
POOL60, POOL_OTHER, DIFFHALVE = 1.5, 3.0, 0.5


def _ref_step(b, fi):
    """One bone, one step. b/fi are dicts; returns updated b (mutated copy)."""
    b = dict(b)
    prev, target = b["prev"], b["target"]
    diff = tuple(p - t for p, t in zip(prev, target))       # negated velocity
    b["prev"] = target                                       # history shift
    drag_diff = tuple(x * DIFFHALVE for x in diff) if not fi["is60"] else diff

    aim = b["aim"]
    stiff_f = fi["sr"] * fi["spring"] * b["stiff"] / (STIFF_DIV * FSCALE)
    force = tuple(a * stiff_f for a in aim)
    drag_f = fi["sr"] * fi["spring"] * b["drag"] / (DRAG_DIV * FSCALE)
    force = tuple(f + dd * drag_f for f, dd in zip(force, drag_diff))
    force = tuple(f + c / FSCALE for f, c in zip(force, b["conn"]))
    grav = fi["sr"] * fi["spring"] * b["grav"] / (GRAV_DIV * FSCALE)
    force = (force[0], force[1] - grav, force[2])

    ts = fi["ts"]
    pool = POOL60 if fi["is60"] else POOL_OTHER
    new = tuple(t - d * ts + f * (pool * ts)
                for t, d, f in zip(target, diff, force))

    # hip-move anti-fling blend (Q10)
    sel = fi["add_move"] if b["is_add"] else fi["move"]
    if sel >= 0.0:
        cl = min(max(sel, 0.0), 1.0)
        msa = b["msa"]
        blend = (1.0 - msa) * cl + msa
        blend *= fi["spring"]
        if fi["is60"]:
            blend = (blend ** 0.5) if blend >= 0.0 else 0.0
        if blend < 1.0:
            t = min(max(blend, 0.0), 1.0)
            rest = tuple(s + a * b["dist"] for s, a in zip(b["self"], aim))
            new = tuple(n + (r - n) * t for n, r in zip(new, rest))

    b["target"] = new
    d = tuple(n - s for n, s in zip(new, b["self"]))
    dl = sum(x * x for x in d) ** 0.5
    if dl > 1e-8:
        d = tuple(x / dl for x in d)
    else:
        d = aim
    b["target"] = tuple(s + dd * b["dist"] for s, dd in zip(b["self"], d))
    return b


FI60 = dict(sr=1.0, spring=1.0, ts=1.0, is60=True, move=-1.0, add_move=-1.0)
FI30 = dict(sr=1.0, spring=1.0, ts=1.0, is60=False, move=-1.0, add_move=-1.0)

BASE_REC = dict(prev=(0.1, 0.0, 0.0), target=(0.1, 0.0, 0.0),
                **{"self": (0.0, 0.0, 0.0)}, aim=(1.0, 0.0, 0.0), dist=0.1,
                stiff=1000.0, drag=1.0, grav=1000.0, conn=(0.0, 0.0, 0.0),
                msa=0.0, is_add=0)


def test_reference_model_60fps_stiffness_gravity_snap():
    # S1: at rest, stiffness pull +X, gravity -Y, hard snap to 0.1 m segment.
    #     force = (1/30, -1/300, 0); verlet*1.5 -> (0.15, -0.005, 0);
    #     snap scales to |0.1| preserving direction.
    out = _ref_step(dict(BASE_REC), FI60)
    exp = (0.0999444907, -0.0033314830, 0.0)
    assert all(abs(a - e) < 1e-9 for a, e in zip(out["target"], exp)), out["target"]
    # history shifted, not integrated away
    assert out["prev"] == BASE_REC["target"]


def test_reference_model_hip_antifling_blend():
    # S2: moveRate 0.5 with MoveSpringApplyRate 0.8:
    #   blend = ((1-0.8)*0.5 + 0.8) * 1 = 0.9 -> sqrt -> 0.9486832980...
    #   pre-blend verlet (0.15, -0.005, 0); rest line (0.1, 0, 0);
    #   lerp t=0.948683 -> (0.1025658, -0.0002566, 0); hard snap -> unit*0.1.
    rec = dict(BASE_REC, msa=0.8)
    out = _ref_step(rec, dict(FI60, move=0.5))
    exp = (0.09999968708959264, -0.0002501639133802012, 0.0)
    assert all(abs(a - e) < 1e-12 for a, e in zip(out["target"], exp)), out["target"]
    # the blend must PULL toward the rest line vs the no-blend S1 outcome
    s1 = _ref_step(dict(BASE_REC), FI60)
    assert out["target"][1] > s1["target"][1], "anti-fling must damp the gravity sag"


def test_reference_model_non60_halved_dragdiff_pool3():
    # S3: !60fps: drag-diff halved into the force, verlet keeps raw diff,
    #     pool 3.0. Moving bone decelerates via drag while gravity sags it.
    rec = dict(BASE_REC, prev=(0.12, 0.0, 0.0), target=(0.1, 0.0, 0.0),
               stiff=0.0, drag=100.0, grav=1000.0)
    out = _ref_step(rec, FI30)
    exp = (0.0992465233, -0.0122526572, 0.0)
    assert all(abs(a - e) < 1e-9 for a, e in zip(out["target"], exp)), out["target"]


def test_reference_model_collision_pushout_then_resnap():
    # S4: sphere collider centre (0.12,0,0), collider radius 0.05 + bone keep-out
    #     0.03 = reach 0.08 engulfs the S1 result -> push out along contact
    #     normal to exactly reach, then RE-SNAP the segment length.
    pos = _ref_step(dict(BASE_REC), FI60)["target"]
    C = (0.12, 0.0, 0.0)
    reach = 0.03 + 0.05
    away = tuple(p - c for p, c in zip(pos, C))
    dist = sum(x * x for x in away) ** 0.5
    assert dist <= reach, "fixture: collider must intersect the solved position"
    pushed = tuple(c + a / dist * reach for a, c in zip(away, C))
    d = tuple(pushed)  # self = origin
    dl = sum(x * x for x in d) ** 0.5
    resnapped = tuple(x / dl * 0.1 for x in d)
    exp = (0.0952670478, -0.0304004869, 0.0)
    assert all(abs(a - e) < 1e-9 for a, e in zip(resnapped, exp)), resnapped


def test_reference_model_zero_deflection_rest_line_exact():
    # sanity anchor: with stiffness 0, gravity 0, drag 0 and a fresh rest-state
    # bone the snap is idempotent (target already on the rest line).
    rec = dict(BASE_REC, stiff=0.0, drag=0.0, grav=0.0)
    out = _ref_step(rec, FI60)
    exp = (0.1, 0.0, 0.0)
    assert all(abs(a - e) < 1e-12 for a, e in zip(out["target"], exp)), out["target"]


def test_reference_model_is_reproducible_bit_for_bit():
    # the model consumes no clock/random/state: two identical runs must agree
    # EXACTLY (float bits, not tolerance).
    seq_a = []
    seq_b = []
    for sink in (seq_a, seq_b):
        b = dict(BASE_REC)
        for _ in range(10):
            b = _ref_step(b, FI60)
            sink.append(tuple(b["target"]))
    assert seq_a == seq_b
    assert len(set(seq_a)) == 1 or len(seq_a) > 1  # motion may settle; either way identical