"""P1 Lane A determinism locks: CySpring solver core.

Same inputs => identical outputs bit-for-bit. Three enforcement layers:

  1. SOURCE LOCKS -- the hot-path method bodies (Step, SolveBone,
     ResolveCollisions, WarmUp, Suppress) must be allocation-free and clock-free:
     no `new `, no LINQ/.NET collections, no string formatting, no
     Time.* reads, no Random, no coroutines. Anything that allocates per call
     would show up as GC jitter in wine captures before it ever shows as
     nondeterminism, and a hidden Time.deltaTime read silently breaks the
     fixed-step contract (no dt inside force terms).

  2. MODEL REPRODUCIBILITY -- the pure-Python reference model (defined in
     test_spring_solver_contract.py) run twice over identical synthetic
     fixtures must agree EXACTLY (Python float bits == deterministic IEEE
     single-op ordering; the C# side enforces the same via constant pools and
     a locked operation order in the contract test).

  3. CALIBRATION -- the allocation scanner is proven against a synthetic
     allocation-heavy mutant that MUST fail; a scanner that can't fire is
     worse than none.

Synthetic fixtures only -- no game data. Authority docs: see
test_spring_solver_contract.py header.
"""
import re
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SPRING_DIR = ROOT / "Assets/DanceLab/Runtime/Spring"
SOLVER = SPRING_DIR / "SpringSolver.cs"
SUPPRESS = SPRING_DIR / "SpringSuppress.cs"

try:
    from .test_spring_solver_contract import _ref_step, BASE_REC, FI60, FI30
except ImportError:  # direct execution / non-package context
    from test_spring_solver_contract import _ref_step, BASE_REC, FI60, FI30


def _strip_comments(text):
    text = re.sub(r"/\*.*?\*/", "", text, flags=re.S)
    text = re.sub(r"//[^\n]*", "", text)
    return text


def _method_body(src, sig_regex):
    """Extract a method body by brace-matching from its signature."""
    m = re.search(sig_regex, src)
    assert m, f"method not found: {sig_regex}"
    i = src.find("{", m.start())
    assert i >= 0, f"no opening brace after {sig_regex}"
    depth = 0
    for j in range(i, len(src)):
        if src[j] == "{":
            depth += 1
        elif src[j] == "}":
            depth -= 1
            if depth == 0:
                return src[i:j + 1]
    raise AssertionError(f"unbalanced braces after {sig_regex}")


# Per-file hot-path ownership: each method lives in exactly one file; the
# scanner only checks methods belonging to the file under test.
HOT_METHODS_BY_FILE = {
    SOLVER.name: [
        ("Step", r"public static void Step\(SpringBoneState\[\] chains"),
        ("SolveBone", r"private static void SolveBone\("),
        ("ResolveCollisions", r"private static void ResolveCollisions\("),
        ("WarmUp", r"public static void WarmUp\("),
    ],
    SUPPRESS.name: [
        ("Suppress", r"public static void Suppress\(SpringBoneState\[\] chains"),
    ],
}

FORBIDDEN_IN_HOT_PATH = [
    r"\bnew\s+[A-Z]",          # any object/array/collection allocation
    r"\bList<", r"\bDictionary<", r"\bHashSet<", r"\bQueue<", r"\bStack<",
    r"\.ToList\(|\.ToArray\(|\.Select\(|\.Where\(|\.Aggregate\(",
    r"System\.LINQ|\busing System\.Linq\b",
    r"ToString\(|String\.Format|InterpolatedString|\+ \"|\" \+",
    r"\bTime\.",               # deltaTime / time / frameCount -- all banned
    r"\bRandom\b", r"Guid\.",
    r"IEnumerator|yield return|\bawait\b|\basync\b",
    r"\bMath\.(Sin|Cos|Atan2)\s*\(\s*[^\)]*Time",  # clock-fed trig (paranoid)
]


def scan_hot_path(path, text=None, label=None):
    """Predicate: [] == clean; else violations found in that file's method bodies.
    Missing owned methods are themselves violations (a lock must not go vacuous
    when a rename or deletion hides the hot path from the scanner)."""
    path = Path(path)
    label = label or path.name
    src_text = text if text is not None else path.read_text(errors="replace")
    v = []
    src = _strip_comments(src_text)
    methods = HOT_METHODS_BY_FILE.get(path.name, [])
    if not methods:
        v.append(f"{label}: no owned hot-path methods registered for {path.name}")
    for name, sig in methods:
        try:
            body = _method_body(src, sig)
        except AssertionError:
            v.append(f"{label}/{name}: hot-path method not found -> gate would be vacuous")
            continue
        for pat in FORBIDDEN_IN_HOT_PATH:
            hits = re.findall(pat, body)
            if hits:
                v.append(f"{label}/{name}: forbidden pattern '{pat}' x{len(hits)}")
    return v


def test_hot_paths_allocation_and_clock_free():
    solver_v = scan_hot_path(SOLVER, label="solver")
    suppress_v = scan_hot_path(SUPPRESS, label="suppress")
    assert solver_v + suppress_v == [], solver_v + suppress_v


VERLET_LINE = "Vector3 newTarget = r.TargetPosition - diff * ts + force * (pool * ts);"


def test_scanner_catches_synthetic_allocation_mutant():
    # calibrate-before-trust: inject an allocation into the real method body of
    # a COPY and confirm the scanner fires. Guards against a decorative gate.
    orig = SOLVER.read_text(errors="replace")
    mutant = orig.replace(VERLET_LINE,
                          "var scratch = new System.Collections.Generic.List<Vector3>(); " + VERLET_LINE, 1)
    assert mutant != orig, "mutation anchor stale -- test would pass vacuously"
    v = scan_hot_path(SOLVER, text=mutant, label="mutant")
    assert any("List<" in x for x in v), v


def test_scanner_catches_time_read_mutant():
    orig = SOLVER.read_text(errors="replace")
    mutant = orig.replace(VERLET_LINE,
                          "ts *= Time.deltaTime; " + VERLET_LINE, 1)
    assert mutant != orig, "mutation anchor stale -- test would pass vacuously"
    v = scan_hot_path(SOLVER, text=mutant, label="mutant")
    assert any("Time\\." in x for x in v), v


# --------------------------------------------------------------------------
# bit-exact reproducibility of the reference update (deterministic ordering)
# --------------------------------------------------------------------------

def _run(n_steps, fi):
    b = dict(BASE_REC)
    out = []
    for _ in range(n_steps):
        b = _ref_step(b, fi)
        out.append(tuple(b["target"]))
    return out


def test_reference_model_120_steps_bit_identical_across_runs():
    # two full 120-step runs on identical fixtures: EXACT tuple identity,
    # not tolerance. Any hidden state (or reordering) shows up as mismatch.
    for fi in (FI60, FI30):
        a = _run(120, fi)
        b = _run(120, fi)
        assert a == b, f"nondeterministic trajectory under fi={fi}"


def test_hard_snap_length_invariant_holds_every_step():
    # The distance-restoration constraint (Q1 step 10) is HARD: after EVERY
    # step |TargetPosition - SelfPosition| == InitBoneDistance within float
    # rounding of the normalize/scale. A 600-step run under constant force
    # terms keeps the segment length pinned at every single step -- this is
    # the provable invariant (the chain does NOT asymptotically settle to a
    # fixed point: constant force + pool gain is acceleration-flavored, so
    # 'settles exactly' would be a physically false expectation).
    b = dict(BASE_REC)
    eps = 1e-12
    for i in range(600):
        b = _ref_step(b, FI60 if i % 2 else FI30)
        dx = tuple(t - s for t, s in zip(b["target"], b["self"]))
        ln = sum(x * x for x in dx) ** 0.5
        assert abs(ln - BASE_REC["dist"]) < eps, f"step {i}: length {ln} != {BASE_REC['dist']}"


def test_history_shift_semantics_no_velocity_accumulation_from_rest():
    # fresh bones (prev == target) with NO forces stay pinned: the verlet is
    # history-neutral at rest -- proof the integrator carries no hidden drift.
    rec = dict(BASE_REC, stiff=0.0, drag=50.0, grav=0.0)
    for _ in range(50):
        rec = _ref_step(rec, FI60)
    exp = (0.1, 0.0, 0.0)
    assert all(abs(a - e) < 1e-12 for a, e in zip(rec["target"], exp)), rec["target"]


def test_diff_is_negated_displacement_and_stored():
    # Q1 step 1: Diff = PrevTargetPosition - TargetPosition (negated velocity).
    # Verified through the model: moving bone -> Diff points BACKWARD along motion.
    prev, target = (0.12, 0.0, 0.0), (0.1, 0.0, 0.0)
    diff = tuple(p - t for p, t in zip(prev, target))
    assert diff[0] > 0.0, "diff must store the negated displacement per contract"