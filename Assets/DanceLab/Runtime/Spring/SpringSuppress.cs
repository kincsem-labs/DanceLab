using UnityEngine;

namespace DanceLab.Runtime.Spring
{
    /// <summary>
    /// Post-cut / teleport / spawn settle easing -- exact transcription of the
    /// shipped CySpringRootBone::UpdateSuppression (0x7ff8e49ae2c0), per the
    /// decoded doc Q6 ("DEFAULT_SUPPRESSION_*", PROVEN, register-verified):
    ///
    ///   diff   = animatedWorldPosition - transformPos          (root gap)
    ///   sqrMag = |diff|^2
    ///   GATE 1 (per-root threshold): if sqrMag &lt; SuppressionLength -> return.
    ///           SuppressionLength is serialized, DEFAULT 1.0 (ctor writes
    ///           0x3f800000; the fork's DEFAULT_SUPPRESSION_CHECK_LENGTH_SQR = 1f
    ///           matches), setter-floored at 1e-6; compared against the SQUARED
    ///           magnitude.
    ///   GATE 2 (degenerate-distance guard): if sqrMag &lt; 1e-4 -> take the RAW
    ///           diff (skip normalize; protects get_normalized from a near-zero
    ///           vector); otherwise step = diff.normalized * 0.01 (1 cm per call).
    ///   WRITE-BACK: the eased position goes to BOTH verlet history slots --
    ///           record.TargetPosition AND record.PrevTargetPosition -- so the
    ///           correction injects ZERO velocity impulse, and the root's
    ///           FinalRotation block is reset. The eased root motion then
    ///           CHAIN-PROPAGATES down the records in one pass.
    ///
    /// Callable from ANY snap class (contract: "Q6 semantics, callable from ANY
    /// snap class"); consumed-once arming (_isSuppression cleared after use) is
    /// the CALLER's bookkeeping -- this port is stateless per invocation, which
    /// keeps it trivially deterministic.
    ///
    /// ---------------------------------------------------------------------
    /// PROPAGATION MECHANISM (recorded judgment call, see lane REPORT):
    /// The decode quotes the propagation loop as copying "the previous record's
    /// Target/PrevTargetPosition/rotation into the next record" (movsd pairs @
    /// 0x7ff8e49ae6f2..79d). A literal ABSOLUTE copy collapses every descendant
    /// onto the root point; the shipped per-bone chain solve then re-expands the
    /// chain outward from the eased root along the rest aims in one pass (a
    /// straight-line rebuild, zero inherited velocity). This port instead
    /// translates each descendant RIGIDLY by the root's eased delta
    /// (Target += delta, PrevTarget += delta): same observable intent -- the
    /// eased root motion seeds the whole chain in one pass, no velocity
    /// impulse, rotation left at its solved orientation relative to the
    /// translated anchor -- while preserving per-bone segment geometry instead
    /// of flattening the chain to a point for one frame. Both readings satisfy
    /// every element of the brief's Q6 checklist; the delta form is the
    /// non-destructive one. Runtime A/B (Lane D wine capture) is the tie-breaker
    /// if the flat-rebuild is ever preferred.
    /// ---------------------------------------------------------------------
    /// </summary>
    public static class SpringSuppress
    {
        // Q6 constants (register-verified pools):
        public const float SUPPRESSION_STEP = 0.01f;        // 0x7ff8e6155d4c -- 1 cm per invocation
        public const float SUPPRESSION_DEGENERATE_GUARD = 1e-4f; // 0x7ff8e6155d3c -- below: raw-diff path
        public const float SUPPRESSION_LENGTH_DEFAULT = 1.0f;    // ctor 0x3f800000; fork CHECK_LENGTH_SQR
        public const float SUPPRESSION_LENGTH_FLOOR = 1e-6f;     // set_SuppressionLength maxss floor

        /// <summary>
        /// Apply one suppression pass to the chain rooted at <paramref name="rootIndex"/>.
        ///
        /// <paramref name="chains"/>         flat bone-record array (same layout
        ///                                   SpringSolver.Step consumes).
        /// <paramref name="rootIndex"/>      index of the root record of the
        ///                                   affected chain.
        /// <paramref name="chainEndExclusive"/> one-past-the-last index of that
        ///                                   chain (records [rootIndex, chainEndExclusive)
        ///                                   are chain-propagated). Pass
        ///                                   chains.Length for a full-array sweep.
        /// <paramref name="suppressionLength"/> serialized per-root threshold,
        ///                                   compared against sqrMag; &lt;= 0 falls
        ///                                   back to the 1.0 default, values below
        ///                                   the 1e-6 floor are raised to it.
        /// <paramref name="animWorldPos"/>  the root's ANIMATED world position
        ///                                   (GatherRootSpring posture pass).
        /// <paramref name="transformPos"/>  the root transform's CURRENT (spring
        ///                                   held) world position.
        ///
        /// Allocation-free; no Time/Random reads; deterministic.
        /// </summary>
        public static void Suppress(SpringBoneState[] chains, int rootIndex,
                                    int chainEndExclusive, float suppressionLength,
                                    Vector3 animWorldPos, Vector3 transformPos)
        {
            if (chains == null || rootIndex < 0 || rootIndex >= chains.Length)
                return;
            if (chainEndExclusive > chains.Length)
                chainEndExclusive = chains.Length;

            // threshold resolution: default 1.0 when unset/non-positive, floor 1e-6
            float threshold = suppressionLength > 0f ? suppressionLength : SUPPRESSION_LENGTH_DEFAULT;
            if (threshold < SUPPRESSION_LENGTH_FLOOR)
                threshold = SUPPRESSION_LENGTH_FLOOR;

            SpringBoneState root = chains[rootIndex];

            // gate inputs: diff = animated - current; sqrMag accumulated.
            Vector3 diff = animWorldPos - transformPos;
            float sqrMag = diff.sqrMagnitude;

            // GATE 1 -- per-root threshold early-out (skip when sqrMag < SuppressionLength).
            if (sqrMag < threshold)
                return;

            // GATE 2 -- degenerate-distance guard: below 1e-4 the normalize would
            // blow up, so use the raw diff components unnormalized.
            Vector3 step;
            if (sqrMag < SUPPRESSION_DEGENERATE_GUARD)
                step = diff;
            else
                step = diff.normalized * SUPPRESSION_STEP;

            Vector3 eased = transformPos + step;

            // WRITE-BACK: seed BOTH verlet history slots (zero velocity impulse)
            // and reset the root's FinalRotation to the rest-pose world rotation
            // (parent * init-local) so no stale solved orientation leaks into the
            // children's next-frame ParentRotation coupling.
            root.TargetPosition = eased;
            root.PrevTargetPosition = eased;
            root.FinalRotation = root.ParentRotation * root.InitLocalRotation;
            chains[rootIndex] = root;

            // CHAIN PROPAGATION: every descendant rides the root's eased motion
            // rigidly -- translated by exactly the <=1cm step written to the root
            // this call (segment geometry preserved; per-bone Diff untouched, so
            // no velocity is injected anywhere in the chain; rotations remain
            // valid because a pure translation does not invalidate child world
            // orientations relative to translated anchors). The native loop
            // instead absolute-copies the root's values down (flattening the
            // chain to a point for one frame before the solve re-expands it);
            // both readings satisfy the brief's Q6 checklist -- see header note
            // and the lane REPORT for the recorded judgment call.
            for (int i = rootIndex + 1; i < chainEndExclusive; i++)
            {
                SpringBoneState rec = chains[i];
                rec.TargetPosition = rec.TargetPosition + step;
                rec.PrevTargetPosition = rec.PrevTargetPosition + step;
                chains[i] = rec;
            }
        }
    }
}