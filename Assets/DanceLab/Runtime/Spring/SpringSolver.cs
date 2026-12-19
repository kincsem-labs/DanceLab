using UnityEngine;

namespace DanceLab.Runtime.Spring
{
    /// <summary>
    /// Exact managed port of Gallop.CySpringNative::UpdateNativeClothInternalMono
    /// (GameAssembly.fixed.dll VA 0x7ff8e49a8c70) -- the verlet solver that the
    /// shipped build actually runs (the CySpringPlugin.dll pinvoke path is dead
    /// code; see decoded doc Q0). Authority, in order:
    ///   1. ~/umadump_repo/out/spring_physics_semantics_decoded.md
    ///      ("ABI surface", Q0-Q10, and especially the "Implementation contract
    ///      (builder-facing summary)" pseudocode, transcribed literally).
    ///   2. ~/Bots/UmaViewer2/research/overnight_physics_20261012.md and
    ///      _20261019.md (prior exact-transcription derivation + bench evidence).
    ///   3. the prior bench-validated transcription spring_solver.cs @ UV2 534bd59
    ///      (found via `git log --all -S STIFFNESS_DIV`), whose constants are
    ///      cross-checked below.
    ///
    /// FROZEN public surface (/tmp/swarm-contract-p1.md): Step() is the only
    /// entry; it is a SYNCHRONOUS per-frame function called by the director
    /// (Lane C owns scheduling). No coroutines, no Time.deltaTime reads, no
    /// Random, no allocation inside the hot loop (all arrays are passed in).
    /// Same inputs => identical outputs bit-for-bit.
    ///
    /// Per-bone per-step ORDER (decoded doc Q1 steps 1-13, one pass, no
    /// iteration): diff -> history shift -> aim -> force(stiff,drag,connected,
    /// gravity[,wind]) -> verlet integrate -> hard length snap -> collision
    /// push-out + re-snap -> rotation write -> parent-local euler limit clamp.
    /// Position-then-collision-then-limit; the limit acts on the rotation, not
    /// the position.
    ///
    /// ---------------------------------------------------------------------
    /// SOURCE DISAGREEMENT ON THE POSITION-LAG TERM (RECORDED, not silent):
    /// Three authorities conflict on whether a separate "position-lag" force
    /// term exists alongside the pool force-gain:
    ///   * decoded doc SUPERSEDED box correction (a) + the FINAL bench-validated
    ///     UV2 solver (534bd59, hair hangs -8cm, zero exceptions): NO separate
    ///     lag term; the damping is the pool force-gain
    ///     (new = target - diff*ts + force*pool*ts, pool 1.5@60 / 3.0 else).
    ///   * decoded doc Q3 PROVEN block (lines 218-237) + THIS BRIEF: a lag term
    ///     EXISTS -- Force -= 2*(PrevLagPosition - TargetPosition), lag = 3.0
    ///     (no DynamicRatio) or 0.9999*MoveSpringApplyRate (DynamicRatio path).
    ///   * overnight_physics_20261019.md: the lag term exists BUT its constant
    ///     is 1.5 (not 0.9999) and it keys on is60fps, not DynamicRatio.
    /// RESOLUTION FOR THIS PORT: the constants 3.0 / 0.9999 are DEFINED and
    /// ASSERTED (the brief mandates their presence), and the lag computation is
    /// implemented per the Q3 PROVEN block, but it is GUARDED by
    /// APPLY_POSITION_LAG_TERM which DEFAULTS TO FALSE. The shipped default
    /// therefore reproduces the bench-proven 534bd59 pool-verlet EXACTLY (the
    /// reference-model literals in the tests are baked from that path). Flipping
    /// the single const to true engages the literal brief reading. This is the
    /// #1 calibration A/B item for Lane D's gate; see the lane REPORT.
    /// ---------------------------------------------------------------------
    /// </summary>
    public static class SpringSolver
    {
        // ---- binary force-term divisors (.rdata, register-verified) ----
        public const float STIFFNESS_DIVISOR = 1000f;   // UpdateForce 0x7ff8e49a8a80
        public const float DRAG_DIVISOR      = 100f;
        public const float GRAVITY_DIVISOR   = 10000f;  // divss @ 0x7ff8e49a8b68
        // the constant scale arg InternalMono passes to UpdateForce
        // (DAT_7ff8e63bb5d0 = 30.0; correction (e): every UpdateForce term
        //  divides by the serialized divisor AND this constant scale).
        public const float FORCE_SCALE       = 30f;

        // ---- pool force-gain (superseded correction (a) + 534bd59) ----
        // new = target - diff*ts + force*pool*ts
        public const float POOL_FORCE_GAIN_60FPS    = 1.5f;  // 0x7ff8e6155e34
        public const float POOL_FORCE_GAIN_NON_60FPS = 3.0f; // 0x7ff8e6155d7c

        // ---- diff handling ----
        // correction (d) + 534bd59: the displacement fed into the DRAG force is
        // halved when the solver is NOT in 60fps mode (0x7ff8e6155d60 = 0.5);
        // the verlet keeps its own (full) diff copy.
        public const float DRAG_DIFF_HALF_SCALE = 0.5f;

        // ---- position-lag term constants (Q3 PROVEN block; GUARDED, default off) ----
        public const float LAG_NO_DYNAMIC_RATIO = 3.0f;    // 0x7ff8e6155d7c site
        public const float LAG_DYNAMIC_RATIO    = 0.9999f; // x MoveSpringApplyRate

        // Master switch for the contested position-lag term. FALSE reproduces
        // the bench-validated 534bd59 pool-verlet (the reference literals).
        // Lane D must A/B this before trusting either reading. See REPORT.
        public const bool APPLY_POSITION_LAG_TERM = false;

        // small guards (match 534bd59; not physics constants)
        const float kSegLenEpsilon   = 1e-8f;
        const float kCapsuleLenEpsSq = 1e-10f;
        const float kResnapEpsSq     = 1e-12f;

        /// <summary>
        /// Solve one simulation step across all chains. One verlet step per bone,
        /// topological parent->child within each chain. `chains` is a flat array
        /// of bone records; `chainStart[c]` is the index of chain c's root bone
        /// (chains of a condition are assumed laid out contiguously in order).
        /// `collisions`/`nCollisions` select the collider table; each record's
        /// ActiveCollision + CIndex[] pick its own subset (native AddCollisionIndex
        /// contract -- a strand tests its own colliders, never the whole table).
        /// `rootDelta` is the root's per-frame world displacement (Q1 root-motion
        /// feedback): it is added to each chain root's SelfPosition anchor so
        /// trunk motion injects inertial response down the chain purely through
        /// the per-segment distance constraint. If the director pre-seeds absolute
        /// root anchors from rendered roots (shared rule: physics READS rendered
        /// roots), pass rootDelta = Vector3.zero to avoid double-applying --
        /// integration coupling note recorded for Lane C.
        /// </summary>
        public static void Step(SpringBoneState[] chains, int nCond, int[] chainStart,
                                SpringCollider[] collisions, int nCollisions,
                                in SpringFrameInput fi, Vector3 rootDelta)
        {
            if (chains == null || nCond <= 0 || chainStart == null)
                return;

            for (int c = 0; c < nCond; c++)
            {
                int start = chainStart[c];
                if (start < 0 || start >= chains.Length)
                    continue;
                int end = (c + 1 < nCond) ? chainStart[c + 1] : chains.Length;
                if (end > chains.Length)
                    end = chains.Length;

                // Q0 guard: the ROOT record's _isSkip gates the WHOLE root-chain
                // update (0x7ff8e49aa351 jne -- positions hold last frame's
                // values, no integration anywhere in the chain).
                if (chains[start].IsSkip != 0)
                    continue;

                // Q1 root-motion feedback: the chain root receives the root's
                // frame displacement on its anchor (SelfPosition). Child bones
                // couple to the parent's SOLVED TargetPosition below.
                SpringBoneState rootRec = chains[start];
                rootRec.SelfPosition = rootRec.SelfPosition + rootDelta;
                chains[start] = rootRec;

                for (int i = start; i < end; i++)
                {
                    if (i > start)
                    {
                        // driver coupling (534bd59, bench-validated): this bone's
                        // anchor rides the previous bone's solved position; its
                        // parent frame = the previous bone's solved world rotation.
                        // (the decoded doc's InitLocalRotation[i]*FinalRotation[i]
                        //  chain-driver reading was benched refuted -- 2x tail
                        //  stretch -- it describes native local-slot bookkeeping,
                        //  not a world-frame change; recorded, parent = prev final.)
                        SpringBoneState rec = chains[i];
                        SpringBoneState prev = chains[i - 1];
                        rec.SelfPosition = prev.TargetPosition;
                        rec.ParentRotation = prev.FinalRotation;
                        chains[i] = rec;
                    }
                    SolveBone(ref chains[i], in fi, collisions, nCollisions);
                }
            }
        }

        /// <summary>
        /// One bone, one step. Mirrors UpdateNativeClothInternalMono instruction
        /// order. Allocation-free: Unity Vector3/Quaternion are structs, all
        /// arithmetic is stack-local, no arrays/LINQ/boxing/strings are created.
        /// </summary>
        private static void SolveBone(ref SpringBoneState r, in SpringFrameInput fi,
                                      SpringCollider[] collisions, int nCollisions)
        {
            // Whole-chain skip guard (Q0/guard paths): IsSkip holds last frame's
            // values, no integration. Checked at the record level too so a mid
            // chain can be parked.
            if (r.IsSkip != 0)
                return;

            // capture pre-shift history for the (guarded) lag term + diff.
            Vector3 prevBeforeShift = r.PrevTargetPosition;
            Vector3 targetBeforeIntegrate = r.TargetPosition;

            // 1. Diff = PrevTargetPosition - TargetPosition (NEGATED velocity proxy).
            Vector3 diff = r.PrevTargetPosition - r.TargetPosition;
            r.Diff = diff;

            // 2. PrevTargetPosition = TargetPosition (shift history one step).
            r.PrevTargetPosition = r.TargetPosition;

            // drag-diff copy: halved when NOT in 60fps mode (correction (d));
            // the verlet keeps its own full diff copy (net verlet velocity 1x).
            Vector3 dragDiff = diff;
            if (!fi.is60FPS)
                dragDiff = dragDiff * DRAG_DIFF_HALF_SCALE;

            // 3. AimVector = (ParentRotation * InitLocalRotation) * BoneAxis.
            //    correction (b): the InitLocalRotation hop is REQUIRED -- without
            //    it the rest line points along the parent frame ("hair north").
            Quaternion baseRot = r.ParentRotation * r.InitLocalRotation;
            Vector3 aim = baseRot * r.BoneAxis;
            r.AimVector = aim;

            // 4-8. Force accumulation (rebuilt fresh every step; Force is
            //      re-zeroed by UpdateForce writing it fresh -- no cross-frame
            //      accumulation). Every term carries the serialized divisor AND
            //      the constant scale 30 AND the global rate AND the group rate.
            //      Q8 3-layer rate path: serializedParam * globalRate * groupRate.
            float stiffF = fi.stiffnessForceRate * fi.springRate * r.StiffnessForce
                           / (STIFFNESS_DIVISOR * FORCE_SCALE);
            Vector3 force = aim * stiffF;

            float dragF = fi.dragForceRate * fi.springRate * r.DragForce
                          / (DRAG_DIVISOR * FORCE_SCALE);
            force = force + dragDiff * dragF;

            // connected-bone / external force accumulated by the managed side
            // BETWEEN steps (534bd59: divided by the constant scale 30).
            force = force + r.ConnectedForce / FORCE_SCALE;

            // 7. Gravity: plain -Y in the shipped path (capability-group gravity
            //    would enter through the same +0xd0 slot), /10000 and /scale.
            //    subss xmm0,xmm7 @ 0x7ff8e49a8b7d -- register-verified.
            float gravDrop = fi.gravityRate * fi.springRate * r.Gravity
                             / (GRAVITY_DIVISOR * FORCE_SCALE);
            force.y -= gravDrop;

            // 8. WIND -- DORMANT BY CONTRACT GAP (recorded, not invented).
            //    Q5 needs per-root direction cones (_upper/_downer/_right/_left
            //    WindDir), vertical/horizontal cycle periods, a power scale and
            //    per-root phase accumulators. The FROZEN SpringFrameInput carries
            //    only a scalar windStrength -- none of that geometry -- so the
            //    brief's conditional ("wind slow/fast sine oscillators per Q5
            //    ONLY IF the frame input carries wind params") is NOT met and the
            //    oscillator composer is deliberately NOT invoked. We read the
            //    per-bone wind-rate slots (zeroed-native-memory default = windless
            //    bone) but apply NO fabricated direction. Extend SpringFrameInput
            //    (contract v2) + wire ComposeWind() when the geometry is supplied.
            //    (Constants 0.005 vertical / 0.015 horizontal / 0.5 sin-norm are
            //     documented in ComposeWind for the future wiring; unused today.)

            // position-lag term (GUARDED, default OFF -- see header disagreement).
            // Q3 PROVEN block: PrevLagPosition = PrevTargetPosition * lag;
            // Force -= 2 * (PrevLagPosition - TargetPosition); lag = 3.0 (no
            // DynamicRatio) or 0.9999 * MoveSpringApplyRate (DynamicRatio path).
            // Uses the PRE-SHIFT history captured above (the only non-degenerate
            // reading; the 20261011 snapshot read post-shift, which collapses to
            // -2*target*(lag-1) -- recorded as an alternative ordering).
#pragma warning disable CS0162 // guarded-off lag path is intentionally unreachable until flipped
            if (APPLY_POSITION_LAG_TERM)
            {
                bool dynamic = r.DynamicRatio != 1f;
                float lag = dynamic ? LAG_DYNAMIC_RATIO * r.MoveSpringApplyRate
                                    : LAG_NO_DYNAMIC_RATIO;
                Vector3 prevLag = prevBeforeShift * lag;
                Vector3 lagTerm = (prevLag - targetBeforeIntegrate) * 2f;
                force = force - lagTerm;
            }
#pragma warning restore CS0162

            r.Force = force;

            // 9. verlet integrate: new = target - diff*ts + force*pool*ts.
            //    pool = 1.5@60fps / 3.0 else (superseded correction (a)); ts is the
            //    ABI timescale (1.0 live -- controller TimeScale defaults 1.0 and
            //    nothing sets it; correction (f)).
            float pool = fi.is60FPS ? POOL_FORCE_GAIN_60FPS : POOL_FORCE_GAIN_NON_60FPS;
            float ts = fi.timescale;
            Vector3 newTarget = r.TargetPosition - diff * ts + force * (pool * ts);

            // hip-move anti-fling blend (Q10): sel = IsAddSpring ? addMoveRate :
            // moveRate; if sel >= 0 clamp 0..1; group = ((1-msa)*sel + msa)*lag_pool
            // (lag_pool == springRate/group rate here); sqrt@60fps; group < 1 lerps
            // the verlet target toward the zero-deflection rest line, killing fling
            // energy instead of integrating it.
            float sel = (r.IsAddSpring != 0) ? fi.addMoveRate : fi.moveRate;
            if (sel >= 0f)
            {
                float clamped = Mathf.Clamp01(sel);
                float blend = (1f - r.MoveSpringApplyRate) * clamped + r.MoveSpringApplyRate;
                blend *= fi.springRate;
                if (fi.is60FPS)
                    blend = (blend >= 0f) ? Mathf.Sqrt(blend) : 0f;
                if (blend < 1f)
                {
                    float t = Mathf.Clamp(blend, 0f, 1f);
                    // rest_line = SelfPosition + aim * InitBoneDistance (534bd59:
                    // aim is already the normalized rest direction * parent frame).
                    Vector3 restLine = r.SelfPosition + aim * r.InitBoneDistance;
                    newTarget.x = (newTarget.x - restLine.x) * t + restLine.x;
                    newTarget.y = (newTarget.y - restLine.y) * t + restLine.y;
                    newTarget.z = (newTarget.z - restLine.z) * t + restLine.z;
                }
            }

            r.TargetPosition = newTarget;

            // 10. hard length snap: D = normalize(TargetPosition - SelfPosition);
            //     TargetPosition = D * InitBoneDistance + SelfPosition (segment
            //     length snapped back to InitBoneDistance exactly).
            Vector3 d = r.TargetPosition - r.SelfPosition;
            float dLen = d.magnitude;
            if (dLen > kSegLenEpsilon)
                d = d / dLen;
            else
                d = aim; // degenerate zero-length segment: fall back to rest dir
            r.TargetPosition = d * r.InitBoneDistance + r.SelfPosition;

            // 11. collisions (only if collisionSwitch && CheckCharaCollision &&
            //     ActiveCollision > 0): per-collision push-out + re-snap, index
            //     order, sequential, no batching/impulse/velocity (Q9). Plane
            //     (type 1) is compiled out of the shipped build: skipped.
            if (fi.collisionSwitch && r.CheckCharaCollision != 0 &&
                r.ActiveCollision > 0 && collisions != null && nCollisions > 0)
            {
                ResolveCollisions(ref r, collisions, nCollisions);
            }

            // 12-13. rotation write + parent-local euler limit clamp.
            //   world = FromToRotation(aim, solvedDir) * baseRot
            //   limit: euler delta of (world over base), RoundAngle-wrapped to
            //   (-180,180] via MakePositive, clamped per axis to [-min,max],
            //   rebuilt as base-with-clamped-euler. NO invented x30 damper
            //   (correction (c): 0x5d88 = 57.29578 is rad->deg INSIDE the limit
            //   path only; the x30 "damper" was an invention that collapsed local
            //   rotations ~52%/step toward identity).
            Vector3 solvedDir = (r.TargetPosition - r.SelfPosition).normalized;
            Quaternion world = Quaternion.FromToRotation(aim, solvedDir) * baseRot;

            if (r.IsLimit != 0)
            {
                Quaternion relative = world * Quaternion.Inverse(baseRot);
                Vector3 e = WrapEuler(relative.eulerAngles);
                e.x = Mathf.Clamp(e.x, -r.LimitRotationMin.x, r.LimitRotationMax.x);
                e.y = Mathf.Clamp(e.y, -r.LimitRotationMin.y, r.LimitRotationMax.y);
                e.z = Mathf.Clamp(e.z, -r.LimitRotationMin.z, r.LimitRotationMax.z);
                e = WrapEuler(e);
                world = r.ParentRotation * (r.InitLocalRotation * Quaternion.Euler(e));
            }

            r.FinalRotation = world;

            // DynamicRatio relax (Q10 / correction (g)): a bone whose ratio sits
            // under 1 lerps its rest LOCAL rotation toward the animation's own pose
            // by the ratio EACH FRAME (rest pose chases the animation => tail/bust
            // follow-through). It does NOT change drag or lag constants. Mutates
            // InitLocalRotation (the binary mutates it; set_DynamicsRatio writes
            // +0x104, the relax reads it at the tail of the step).
            if (r.DynamicRatio < 1f && r.DynamicRatio != 1f)
            {
                r.InitLocalRotation = Quaternion.Lerp(r.InitLocalRotation,
                    r.AnimationRotation, r.DynamicRatio);
            }
        }

        /// <summary>
        /// Sphere/capsule push-out to (CollisionRadius + collider.Radius) along the
        /// contact normal, then a RE-SNAP of the segment length after every
        /// collision (Q9). Index order, sequential, last collision wins if two
        /// overlap. Type 1 (plane) is compiled out of the shipped build: no-op.
        /// Allocation-free; reads the record's resolved CIndex[] list (native
        /// AddCollisionIndex contract), bounds-clamped so >16 slots cannot overflow.
        /// </summary>
        private static void ResolveCollisions(ref SpringBoneState r,
                                              SpringCollider[] collisions, int nCollisions)
        {
            short[] idx = r.CIndex;
            if (idx == null)
                return;

            int count = r.ActiveCollision;
            if (count > idx.Length) count = idx.Length;
            if (count > nCollisions) count = nCollisions; // defensive; index list is authoritative

            for (int c = 0; c < count; c++)
            {
                int ci = idx[c];
                if (ci < 0 || ci >= collisions.Length)
                    continue;
                SpringCollider col = collisions[ci];
                float reach = r.CollisionRadius + col.Radius;
                Vector3 pos = r.TargetPosition;

                if (col.Type == 0) // sphere
                {
                    Vector3 away = pos - col.Position;
                    float dist = away.magnitude;
                    if (dist <= reach && dist > kSegLenEpsilon)
                        pos = col.Position + (away / dist) * reach;
                }
                else if (col.Type == 2) // capsule
                {
                    // closest point on the segment (clamped projection), then the
                    // same push-out; end caps fall out of the clamped projection.
                    Vector3 seg = col.Position2 - col.Position;
                    float len2 = seg.sqrMagnitude;
                    float t = (len2 > kCapsuleLenEpsSq)
                        ? Mathf.Clamp01(Vector3.Dot(pos - col.Position, seg) / len2)
                        : 0f;
                    Vector3 closest = col.Position + seg * t;
                    Vector3 away = pos - closest;
                    float dist = away.magnitude;
                    if (dist <= reach && dist > kSegLenEpsilon)
                        pos = closest + (away / dist) * reach;
                }
                // type 1 (plane): compiled out -- intentionally no-op.

                r.TargetPosition = pos;

                // re-snap the segment length after every collision.
                Vector3 d2 = pos - r.SelfPosition;
                if (d2.sqrMagnitude > kResnapEpsSq)
                    r.TargetPosition = d2.normalized * r.InitBoneDistance + r.SelfPosition;
            }
        }

        /// <summary>
        /// Q7 warm-up -- TryUpdateWarmUp (0x7ff8e4965e90) + WarmUpCySpring
        /// (0x7ff8e49663d0), transcribed literally:
        ///   warmUpTime ~= 0 (approximately-equal-to-zero helper, consts 1e-6/8.0)
        ///     -> default 1.0 s; NO clamp (the earlier 1.6665 s claim was corrected:
        ///     exhaustive rip-relative scan shows zero references to that pool const).
        ///   fps = 30 if the controller is in 30fps mode else 60 ([ctl+0x158]==1 -> 30).
        ///   n = trunc(fps * warmUpTime)   (cvttss2si truncation).
        ///   dt = warmUpTime / fps         (exactly 1/fps for integer warmUpTime).
        ///   n iterations of the SAME fixed-step solver, resetting the Diff history
        ///   between steps (re-zero Diff/PrevTargetPosition so consecutive warm-up
        ///   steps do not accumulate velocity from the reset jumps).
        /// The once-at-load latch and the delay counter (frames to wait for loading)
        /// are CONTROLLER state -- Lane C's director owns arming; this is the stateless
        /// loop. Amortization across render frames (if the director wants it) is also
        /// Lane C's call; the STEP ITSELF must remain this solver's step.
        /// Runs the identical solver the live path runs, just without rendering
        /// between steps -- the first visible frame shows hair/skirt/tail already
        /// settled. No stabilization hacks (no extra damping, no forcing to rest pose).
        /// </summary>
        public static void WarmUp(SpringBoneState[] chains, int nCond, int[] chainStart,
                                  SpringCollider[] collisions, int nCollisions,
                                  in SpringFrameInput fi, Vector3 rootDelta,
                                  float warmUpTime)
        {
            float t = warmUpTime;
            if (Mathf.Abs(t) <= 1e-6f)
                t = 1.0f;                       // default 1 s of simulated time, no clamp
            int fps = fi.is60FPS ? 60 : 30;
            int n = (int)(fps * t);             // trunc(fps * warmUpTime)
            float dt = t / fps;                 // Q7 dt (carried for the record; the
                                                // fixed-step solver keeps NO dt inside
                                                // force terms -- live warm solves run at
                                                // timescale 1.0 per the 20261019 ledger;
                                                // dt is consumed only when the Q5 wind
                                                // phases are wired, which advance per
                                                // solver call by omega*dt).
            for (int s = 0; s < n; s++)
            {
                Step(chains, nCond, chainStart, collisions, nCollisions, in fi, rootDelta);
                ResetHistory(chains);           // history-reset helper @ 0x7ff8e4961d70
            }
            _ = dt;
        }

        /// <summary>
        /// Warm-up history reset: seed every record's PrevTargetPosition to its
        /// current TargetPosition and zero Diff, so the next step starts at zero
        /// velocity (the native helper re-zeroes Diff/PrevTargetPosition so
        /// consecutive warm-up steps do not accumulate velocity from the reset
        /// jumps -- absolute zeroing of PrevTargetPosition would teleport bones,
        /// the velocity-neutral reading is the coherent one).
        /// </summary>
        static void ResetHistory(SpringBoneState[] chains)
        {
            for (int i = 0; i < chains.Length; i++)
            {
                SpringBoneState rec = chains[i];
                rec.PrevTargetPosition = rec.TargetPosition;
                rec.Diff = Vector3.zero;
                chains[i] = rec;
            }
        }

        /// <summary>
        /// to-euler in [0,360) wrapped to (-180,180] -- Quaternion.Internal_MakePositive
        /// plus the binary's `if (180 &lt; v) v -= 360` re-centering step
        /// (RoundAngle @ 0x7ff8e49a88e0; additive re-range @ 0x7ff8e49a98d6).
        /// </summary>
        static Vector3 WrapEuler(Vector3 e)
        {
            if (e.x > 180f) e.x -= 360f;
            if (e.y > 180f) e.y -= 360f;
            if (e.z > 180f) e.z -= 360f;
            return e;
        }

        /// <summary>
        /// Q5 wind oscillator composer -- DOCUMENTED, NOT WIRED (see SolveBone
        /// step 8). Kept as the reference transcription of UpdateSpringHasWind
        /// (0x7ff8e496c4c0) so the future SpringFrameInput v2 wiring is a straight
        /// plug-in. Requires per-root direction cones, cycle periods, power scale
        /// and phase accumulators that the FROZEN input cannot carry; invoking it
        /// today would mean fabricating geometry, which the brief forbids
        /// ("only if the frame input carries wind params"). Constants preserved:
        ///   omega = 2*pi / cycle  (6.2831855f @ 0x7ff8e63bbb9c)
        ///   wV = sin(vPhase)*0.5 + 0.5 ; wH = sin(hPhase)*0.5 + 0.5  (0.5f norm)
        ///   dir = normalize(dirV)*powerScale*0.005 + normalize(dirH)*powerScale*0.015
        ///   wind = RootParentRotation * dir  (per-bone wind bit gates the add)
        /// </summary>
        public const float WIND_TWO_PI = 6.2831855f;
        public const float WIND_SIN_NORM = 0.5f;
        public const float WIND_VERTICAL_AMPLITUDE = 0.005f;
        public const float WIND_HORIZONTAL_AMPLITUDE = 0.015f;
    }
}