using UnityEngine;

namespace DanceLab.Runtime.Spring
{
    /// <summary>
    /// Per-frame solver globals. Field names and shapes mirror the native ABI
    /// stack-arg block of Gallop.CySpringNative::UpdateNativeCloth (decoded doc,
    /// "ABI surface"): (cond[], nCond, collisions[], pRootParentWork[],
    /// stiffnessForceRate, dragForceRate, gravityRate, windX/Y/Z, windStrength,
    /// bCollisionSwitch, timescale, is60FPS, moveRate, addMoveRate, springRate).
    ///
    /// FROZEN by /tmp/swarm-contract-p1.md -- do not rename or reorder fields
    /// mid-flight; other lanes (rig builder, director) code against these names.
    ///
    /// NOTE on wind: the frozen struct carries only the scalar windStrength.
    /// The Q5 oscillator needs per-root direction cones, cycle periods and a
    /// power scale plus per-root phase accumulators, none of which the frozen
    /// input can carry -- see SpringSolver's wind section for the dormancy
    /// contract this implies.
    /// </summary>
    public struct SpringFrameInput
    {
        public float stiffnessForceRate;
        public float dragForceRate;
        public float gravityRate;
        public float windStrength;
        public float moveRate;
        public float addMoveRate;
        public float springRate;
        public float timescale;
        public bool is60FPS;
        public bool collisionSwitch;
    }

    /// <summary>
    /// Managed mirror of NativeClothCollision (0x4C bytes, explicit layout):
    /// Position/Position2/Normal (v3), Type(0x30), IsInner(0x34), Radius(0x38),
    /// Distance(0x3C), ParentWorkIndex(0x40), IsEnable(0x44),
    /// IsCharaCollision(0x48).
    ///
    /// Type codes (Q9, CollisionDetect 0x7ff8e49a7630): 0 = sphere (Position +
    /// Radius), 2 = capsule (Position..Position2 + Radius), 1 = plane -- the
    /// plane dispatch is compiled out of the shipped build and falls through
    /// to a no-op here as well. IsInner/Distance/IsEnable/IsCharaCollision are
    /// carried for rig-builder fidelity; the solver's push-out path consults
    /// Position/Position2/Radius/Type exactly as CollisionDetect does (the
    /// resolved per-bone index list pre-filters what the solver must test).
    /// </summary>
    public struct SpringCollider
    {
        public Vector3 Position;
        public Vector3 Position2;
        public Vector3 Normal;
        public int Type;
        public int IsInner;
        public float Radius;
        public float Distance;
        public int ParentWorkIndex;
        public int IsEnable;
        public int IsCharaCollision;
    }

    /// <summary>
    /// Managed mirror of the native NativeClothWorking record (0x168 bytes,
    /// explicit layout) -- the solver's per-bone state. Field names follow the
    /// decoded doc's register-verified table 1:1 (authority:
    /// ~/umadump_repo/out/spring_physics_semantics_decoded.md, "ABI surface").
    ///
    /// Offset map (record-relative):
    ///   0x000 InitLocalRotation (quat)   0x0D4 VerticalWindRateSlow
    ///   0x010 ParentRotation    (quat)   0x0D8 VerticalWindRateFast
    ///   0x020 FinalRotation     (quat)   0x0DC HorizontalWindRateSlow
    ///   0x030 BoneAxis          (v3)     0x0E0 HorizontalWindRateFast
    ///   0x040 TargetPosition    (v3)     0x0E4 CheckCharaCollision (int)
    ///   0x050 PrevTargetPosition(v3)     0x0E8 IsSkip              (int)
    ///   0x060 Force             (v3)     0x0EC IsLimit             (int)
    ///   0x070 AimVector         (v3)     0x0F0 ActiveCollision     (int)
    ///   0x080 Diff              (v3)     0x0F4..0x102 CIndex0..7   (short)
    ///   0x090 SelfPosition      (v3)     0x104 DynamicRatio        (float)
    ///   0x0A0 LimitRotationMin  (v3)     0x108 AnimationRotation   (quat)
    ///   0x0B0 LimitRotationMax  (v3)     0x118 SkirtKneeNormal     (v3)
    ///   0x0C0 InitBoneDistance  (float)  0x128 SkirtNormalPos      (v3)
    ///   0x0C4 StiffnessForce    (float)  0x138 IsCheckSkirtKnee    (int)
    ///   0x0C8 DragForce         (float)  0x13C MoveSpringApplyRate (float)
    ///   0x0CC CollisionRadius   (float)  0x140 ParentWorkIndex     (int)
    ///   0x0D0 Gravity           (float)  0x144 ConnectedForce      (v3)
    ///                                     0x154..0x162 CIndex8..15 (short)
    ///                                     0x164 IsAddSpring        (int)
    ///   record size 0x168
    ///
    /// CIndex0..CIndex15 are collapsed into the single CIndex array (the two
    /// native ranges 0xF4..0x102 and 0x154..0x162 are contiguous in this
    /// managed mirror); index 0..7 and 8..15 map to the native low/high slots.
    /// The solver reads CIndex[c] for c &lt; ActiveCollision. Open risk recorded
    /// in the lane report: CollisionDetect's own table is described as
    /// 20-slot (_cIndex0..19) in the decode doc while the 0x168 record carries
    /// 16; the record layout (binding for this struct) wins, and the solver
    /// clamps reads to the array length so >16 cannot overflow -- chains that
    /// need more slots must be flagged to the rig builder (Lane B).
    ///
    /// Skirt* fields belong to the skirt pipeline (NativeSkirtWorking link,
    /// separate 4-column solver); they are carried here for record fidelity but
    /// the cloth solver never reads them.
    /// </summary>
    public struct SpringBoneState
    {
        // -- transforms / anchors -------------------------------------------
        public Quaternion InitLocalRotation;   // 0x000 bind local pose (mutated by the DynamicRatio relax)
        public Quaternion ParentRotation;      // 0x010 parent's solved world rotation (driver-coupled)
        public Quaternion FinalRotation;       // 0x020 this bone's solved world rotation (output)
        public Vector3 BoneAxis;               // 0x030 rest direction of the segment (bind space)
        public Vector3 TargetPosition;         // 0x040 verlet position (output carrier)
        public Vector3 PrevTargetPosition;     // 0x050 verlet history slot
        public Vector3 Force;                  // 0x060 rebuilt fresh every step (no cross-frame accumulation)
        public Vector3 AimVector;              // 0x070 rest line direction in the current parent frame
        public Vector3 Diff;                   // 0x080 negated velocity proxy (PrevTargetPosition - TargetPosition)
        public Vector3 SelfPosition;           // 0x090 parent's solved position (segment anchor)

        // -- limits ------------------------------------------------------------
        public Vector3 LimitRotationMin;       // 0x0A0 per-axis lower magnitude (applied as -min)
        public Vector3 LimitRotationMax;       // 0x0B0 per-axis upper magnitude

        // -- serialized bone parameters ----------------------------------------
        public float InitBoneDistance;         // 0x0C0 hard segment length (snap target)
        public float StiffnessForce;           // 0x0C4 rest-direction pull amplitude
        public float DragForce;                // 0x0C8 velocity-difference damping amplitude
        public float CollisionRadius;          // 0x0CC bone keep-out radius
        public float Gravity;                  // 0x0D0 per-bone gravity scalar (plain -Y in the shipped path)

        // -- wind rate slots (Q5; zeroed-native-memory default = windless bone) --
        public float VerticalWindRateSlow;     // 0x0D4
        public float VerticalWindRateFast;     // 0x0D8
        public float HorizontalWindRateSlow;   // 0x0DC
        public float HorizontalWindRateFast;   // 0x0E0

        // -- flags ---------------------------------------------------------------
        public int CheckCharaCollision;        // 0x0E4
        public int IsSkip;                     // 0x0E8 chain/whole-update skip guard (checked at the root)
        public int IsLimit;                    // 0x0EC limit-clamp gate
        public int ActiveCollision;            // 0x0F0 number of valid CIndex entries

        // -- collision index list --------------------------------------------------
        public short[] CIndex;                 // 0x0F4..0x102 + 0x154..0x162 (CIndex0..CIndex15)

        // -- animation tracking / blending ------------------------------------------
        public float DynamicRatio;             // 0x104 < 1 => rest pose chases AnimationRotation each step
        public Quaternion AnimationRotation;   // 0x108 bone's own animated local rotation (gathered per frame)

        // -- skirt pipeline (carried, unread by the cloth solver) ---------------------
        public Vector3 SkirtKneeNormal;        // 0x118
        public Vector3 SkirtNormalPos;         // 0x128
        public int IsCheckSkirtKnee;           // 0x138

        // -- move-spring / connected forces --------------------------------------------
        public float MoveSpringApplyRate;      // 0x13C hip-blend mixer weight (msa)
        public int ParentWorkIndex;            // 0x140
        public Vector3 ConnectedForce;         // 0x144 external force accumulated by the managed side BETWEEN steps
        public int IsAddSpring;                // 0x164 select addMoveRate instead of moveRate in the hip blend
    }
}