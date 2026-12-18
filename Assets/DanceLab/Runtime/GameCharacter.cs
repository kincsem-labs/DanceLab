using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>
    /// Loads a real game character from the local install and prepares it to wear the
    /// decoded dance clips. The character's own prefab supplies the mesh, the skinning
    /// and the rest pose; the clips drive the transforms underneath it.
    /// </summary>
    public class GameCharacter : MonoBehaviour
    {
        /// <summary>Prefab bundle name of the body this character uses.</summary>
        public string bodyBundleName = "3d/chara/body/bdy0001_00/pfb_bdy0001_00_01_0_0_0";
        /// <summary>The game's chara id (1001 etc.), taken from the cast definition.</summary>
        public int characterId;

        /// <summary>Where the game data lives on this machine.</summary>
        public string dataRoot = "";

        private void Awake()
        {
            dataRoot = GameStageLocator.Resolve();
        }

        /// <summary>The instantiated game prefab, parented under this object.</summary>
        public GameObject Instance { get; private set; }

        /// <summary>The animation component that plays the dance clips.</summary>
        public Animation Animator { get; private set; }

        /// <summary>The transform the clip curves bind to, named Position in the game rig.</summary>
        public Transform BindRoot { get; private set; }

        private readonly Dictionary<string, Transform> boundNodes = new Dictionary<string, Transform>();
        private readonly Dictionary<string, AnimationClip> boundClips = new Dictionary<string, AnimationClip>();
        private readonly Dictionary<string, Quaternion> smoothed = new Dictionary<string, Quaternion>();
        private Vector3 rootOffset;
        private bool rootOffsetCaptured;

        /// <summary>Previous frame's root world position, for teleport snap detection.</summary>
        public Vector3 PrevRootWorldPos { get; set; }
        /// <summary>Whether a previous root position has been recorded.</summary>
        public bool HasPrevRootPos { get; set; }

        /// <summary>
        /// Previous frame's RAW clip root position, sampled before the standing
        /// correction is added on top. Snap detection must measure the clip's own
        /// per-frame step: measuring against the corrected (possibly held) position
        /// feeds the repair back into the next frame's delta and latches the clamp
        /// on forever once a single snap holds.
        /// </summary>
        public Vector3 PrevRawRootPos { get; set; }
        /// <summary>Whether a previous raw clip root position has been recorded.</summary>
        public bool HasPrevRawRootPos { get; set; }

        /// <summary>
        /// This frame's RAW clip root position, written by the pose pass right
        /// after the clip sample and before any repair correction is added on
        /// top. Consumers that must compose against the clip's own demand (the
        /// even-row opening bake) read this instead of reverse-engineering it
        /// from the composed root minus the correction, which is ambiguous
        /// whenever a clamp hold rewrote the correction earlier the same frame.
        /// </summary>
        public Vector3 LastSampledRawRoot { get; set; }

        /// <summary>
        /// Consecutive frames where the clip's own root step exceeded the snap
        /// threshold. A snap is a one-frame event; a streak means the clip is
        /// carrying real travel and the clamp must release instead of pinning.
        /// </summary>
        public int OverThresholdFrames { get; set; }

        /// <summary>
        /// The correction kept on top of the clip's own root track. The clip writes
        /// the root every frame, so a snap is repaired by adding to this offset
        /// rather than by overwriting the sampled value, which the clip would undo
        /// on the next frame.
        /// </summary>
        public Vector3 RootCorrection { get; private set; }

        /// <summary>
        /// The stage track's move on the frame the root was last measured, so a
        /// stage move is not mistaken for a snap in the clip's own root track.
        /// </summary>
        public Vector3 PrevFormationOffset { get; set; }

        /// <summary>Adds a correction to the root, on top of the clip's own track.</summary>
        public void AddRootCorrection(Vector3 delta)
        {
            RootCorrection += delta;
        }

        /// <summary>
        /// Replaces the root correction with an absolute value. A clamp repair
        /// must be the full distance back into the room, not an increment on top
        /// of an older one, or the correction compounds frame over frame and the
        /// dancer glides out of the room.
        /// </summary>
        public void SetRootCorrection(Vector3 value)
        {
            RootCorrection = value;
        }

        /// <summary>Resets the teleport snap tracker for this character.</summary>
        public void ResetRootTracking()
        {
            HasPrevRootPos = false;
            PrevRootWorldPos = Vector3.zero;
            HasPrevRawRootPos = false;
            PrevRawRootPos = Vector3.zero;
            OverThresholdFrames = 0;
            RootCorrection = Vector3.zero;
            seamHoldFrames = 0;
            // the jump arc learns its planted stance per clip, so a fresh root
            // tracker also starts a fresh stance and latch
            ClearStance();
        }

        /// <summary>
        /// Frames left where the snap check is suspended because the clip just
        /// switched. The game blends across a motion switch (UseSecondMotion), so
        /// the root jump at the seam is the blend, not locomotion to repair.
        /// </summary>
        private int seamHoldFrames;

        /// <summary>
        /// Suspends the per-frame snap check for a short window after a clip
        /// switch. 30 frames at 60 fps is half a second, the game's own blend
        /// length across a motion switch.
        /// </summary>
        public void HoldRootAcrossSeam()
        {
            seamHoldFrames = 30;
        }

        /// <summary>True while a clip-switch blend is still running.</summary>
        public bool InSeamBlend
        {
            get
            {
                if (seamHoldFrames > 0)
                {
                    seamHoldFrames--;
                    return true;
                }
                return false;
            }
        }

        #region Airborne jump arc

        /// <summary>
        /// The airborne jump-arc subsystem. Concert clips bake real jumps as
        /// vertical root motion; the grounded plant flattens every frame, which
        /// is why clips render flat today. This region reinstates the arcs: it
        /// learns each clip's planted foot height BEFORE playback, latches an
        /// authored two-foot jump while both feet are above that baseline, and
        /// lets the clip's own vertical arc play untouched until the feet come
        /// back down to the stance.
        ///
        /// Anti-hover guards (the 1081 incident: the latch misread a 20-53 s
        /// entrance hold as a jump, producing a 21 s hover plus a snap-down):
        /// 1. AIRTIME CAP - a latched jump whose CHANGED-POSE airtime exceeds
        ///    DANCE_MAX_AIRTIME_SECONDS (default 1.2 s; real jumps air well
        ///    under that) is force-released, and the feet then glide down at
        ///    DANCE_GROUND_DESCENT_STEP per step instead of snapping. The
        ///    clock advances one fixed step per changed pose, never per call,
        ///    because the pose pump also runs on dirty re-renders.
        /// 2. STALL GUARD - a latched pose that stops changing for more than
        ///    DANCE_JUMP_STALL_SECONDS of wall time (default 0.5 s) is
        ///    force-released the same way. An entrance hold moves at 0.000
        ///    m/s; a real jump's clearance changes every sub-step.
        /// 3. ARMED-BY-FLOOR-CONTACT - the latch may only arm while the floor
        ///    contact is FRESH: within DANCE_JUMP_ARM_WINDOW changed poses of
        ///    both feet last reading planted. A takeoff crosses the planted
        ///    band within one or two poses; a sustained slow wire-drop spends
        ///    tens of seconds in between and never arms. A single-frame
        ///    "planted the previous frame" flag cannot work: takeoff crosses
        ///    the dead band between exit and arm clearance, clearing the flag
        ///    before the latch may fire, so a real jump could never arm.
        /// 4. RISE GATE - a clearance rise above DANCE_JUMP_ARM_RISE_MAX
        ///    (0.3 m) between changed poses is a snap or a wire event, not a
        ///    takeoff, and refuses the latch however fresh the contact.
        ///
        /// Arc fidelity: the grounded pin presses the body DOWN through the
        /// dead-band crossing before the latch arms, so freezing there would
        /// truncate the arc (measured offline: ~0.12 m on a 0.45 m jump, feet
        /// sinking below the floor near landing). The arming frame therefore
        /// lifts the wrapper by the clearance already reached (DANCE_JUMP_ARM_
        /// LIFT, default on; 0 restores the pure historical freeze), and the
        /// subsystem owns the arming frame's height so no correction fights
        /// the lift.
        ///
        /// Frozen behaviour: when no jump is latched and no capped descent is
        /// running, StepJumpArc performs a pure state evaluation and returns
        /// false, and SnapToFloor's grounded path runs byte-identically to how
        /// it ran before this region existed. The subsystem never writes X or
        /// Z: horizontal placement (lane lock, formation track, teleport
        /// clamp) is untouched, and the vertical arc composes on top of
        /// whatever X/Z lock the placement mode owns.
        ///
        /// Kill switch: DANCE_JUMP_ARC=0 disables the whole subsystem
        /// (default ON).
        /// </summary>
        private static class JumpArcConfig
        {
            public static readonly bool Enabled = ReadFlag("DANCE_JUMP_ARC", true);
            public static readonly float Clearance =
                ReadNumber("DANCE_JUMP_CLEARANCE", 0.10f, 0.001f, float.MaxValue);
            public static readonly float ExitClearance =
                ReadNumber("DANCE_JUMP_EXIT_CLEARANCE", 0.03f, 0f, float.MaxValue);
            public static readonly int LandingFrames =
                ReadCount("DANCE_JUMP_LANDING_FRAMES", 2);
            public static readonly float MaxAirtime =
                ReadNumber("DANCE_MAX_AIRTIME_SECONDS", 1.2f, 0.05f, float.MaxValue);
            public static readonly float DescentStep =
                ReadNumber("DANCE_GROUND_DESCENT_STEP", 0.05f, 0.001f, float.MaxValue);
            public static readonly float StancePercentile =
                ReadUnit("DANCE_STANCE_PERCENTILE", 0.05f);
            public static readonly float StanceCluster =
                ReadNumber("DANCE_STANCE_CLUSTER", 0.015f, 0.0001f, float.MaxValue);
            /// <summary>
            /// How many changed poses after floor contact the latch is allowed
            /// to arm (armed-by-floor-contact guard). A real jump crosses the
            /// planted-to-high band within one or two sub-steps; a sustained
            /// wire-drop spends tens of seconds in between and never arms.
            /// </summary>
            public static readonly int ArmWindowSteps =
                ReadCount("DANCE_JUMP_ARM_WINDOW", 8);
            /// <summary>
            /// Wall seconds a latched jump may hold its pose without the
            /// clearance changing before the stall guard force-releases it.
            /// The 1081 entrance holds moved at 0.000 m/s; a real jump's
            /// clearance changes every sub-step except a brief apex dwell far
            /// inside this window.
            /// </summary>
            public static readonly float StallSeconds =
                ReadNumber("DANCE_JUMP_STALL_SECONDS", 0.5f, 0.05f, float.MaxValue);
            /// <summary>
            /// Whether the arming frame lifts the body by the clearance
            /// already reached, so the arc plays at full authored amplitude.
            /// Without it the grounded pin presses the body down through the
            /// dead-band crossing and the frozen arc starts a threshold's
            /// depth lower, which truncates the peak and sinks the feet below
            /// the floor near landing (measured offline: ~0.12 m on a 0.45 m
            /// jump). Set 0 for the pure historical freeze behaviour.
            /// </summary>
            public static readonly bool ArmLift = ReadFlag("DANCE_JUMP_ARM_LIFT", true);
            /// <summary>
            /// Largest single-sub-step clearance rise the latch will arm on.
            /// A jump's feet rise at most a few centimetres per sub-step; a
            /// rise above this is an engine snap or a wire event, not a jump,
            /// so the latch refuses it no matter how fresh the contact is.
            /// </summary>
            public static readonly float ArmRiseMax =
                ReadNumber("DANCE_JUMP_ARM_RISE_MAX", 0.3f, 0.01f, float.MaxValue);

            private static bool ReadFlag(string name, bool fallback)
            {
                var raw = Environment.GetEnvironmentVariable(name);
                if (string.IsNullOrEmpty(raw))
                {
                    return fallback;
                }

                return raw.Trim() != "0";
            }

            private static float ReadNumber(string name, float fallback, float min, float max)
            {
                var raw = Environment.GetEnvironmentVariable(name);
                float value;
                if (string.IsNullOrEmpty(raw) || !float.TryParse(raw, out value))
                {
                    return fallback;
                }

                if (value < min || value > max)
                {
                    return fallback;
                }

                return value;
            }

            private static float ReadUnit(string name, float fallback)
            {
                var raw = Environment.GetEnvironmentVariable(name);
                float value;
                if (string.IsNullOrEmpty(raw) || !float.TryParse(raw, out value))
                {
                    return fallback;
                }

                if (value <= 0f || value >= 1f)
                {
                    return fallback;
                }

                return value;
            }

            private static int ReadCount(string name, int fallback)
            {
                var raw = Environment.GetEnvironmentVariable(name);
                int value;
                if (string.IsNullOrEmpty(raw) || !int.TryParse(raw, out value) || value < 1)
                {
                    return fallback;
                }

                return value;
            }
        }

        /// <summary>Planted foot heights for each side, learned from the current clip.</summary>
        private float stanceLeftFootY = float.NaN;
        private float stanceRightFootY = float.NaN;

        /// <summary>
        /// One pose sub-step in seconds. The airtime cap counts in these
        /// units, one per CHANGED pose, never per call: RoutineDriver pumps
        /// ApplyPose once per 60 Hz sub-step AND once per dirty re-render,
        /// and a catch-up frame runs several sub-steps in a row, so a
        /// per-call clock inflates by the render/sub-step ratio of the
        /// capture rig and mis-fires the cap on real jumps.
        /// </summary>
        private const float FixedStepSeconds = 1f / 60f;

        /// <summary>Airtime-latch bookkeeping.</summary>
        private bool airtimeLatched;
        private int landingSteps;
        /// <summary>Sim seconds of the CURRENT latch: one fixed step per
        /// changed pose, immune to re-render inflation.</summary>
        private float jumpAirClock;
        /// <summary>Wall seconds the latched pose has stood STILL. Reset by
        /// any changed pose; advanced by min(Time.deltaTime, one fixed step)
        /// on repeated evaluations, so it reads in near-real seconds at any
        /// pump ratio yet cannot be inflated by catch-up frames. Guards the
        /// 1081 misfire class from the other side: a hold that moves nothing
        /// force-releases itself even though the sim clock alone would say
        /// the latch is young.</summary>
        private float jumpStallClock;
        /// <summary>Changed poses since the feet were last planted. The
        /// latch may only arm while this is inside the arm window, which
        /// rejects sustained slow rises (wire drops) but accepts takeoffs
        /// that cross the planted-to-high band within one or two steps.
        /// </summary>
        private int jumpGroundContactAge = int.MaxValue;
        /// <summary>Minimum foot clearance of the PREVIOUS changed pose, so
        /// the latch can measure the rise of this one. A rise above
        /// ArmRiseMax is a snap or a wire event, not a takeoff, and refuses
        /// the latch no matter how fresh the floor contact is.</summary>
        private float jumpPrevMinClearance = float.NaN;
        /// <summary>Fingerprint of the last evaluated pose. Identical
        /// consecutive evaluations are either redundant re-renders of the
        /// same sim step or a genuinely held pose; neither may advance the
        /// sim clock. Heights are read relative to the rig root, so
        /// grounding corrections and the arming lift cannot fake a change.
        /// </summary>
        private float jumpPrevLeft = float.NaN;
        private float jumpPrevRight = float.NaN;
        private bool jumpDescentActive;

        /// <summary>Frames a jump was latched airborne, over the whole session.</summary>
        public int JumpArcActiveFrames { get; private set; }
        /// <summary>Jumps armed since load, natural or forced.</summary>
        public int JumpArcEvents { get; private set; }
        /// <summary>Jumps cut short by the airtime cap.</summary>
        public int JumpArcForcedReleases { get; private set; }
        /// <summary>Highest two-foot clearance above the planted stance, metres.</summary>
        public float PeakAirHeightM { get; private set; }
        /// <summary>
        /// Largest distance the feet stood from the floor when grounding
        /// resumed after a landing. Small values mean landings are not clipped
        /// by the entry threshold and never snap.
        /// </summary>
        public float LargestLandingSnapM { get; private set; }
        /// <summary>Total sim seconds spent latched airborne, over the whole
        /// session (one fixed step per changed pose). Lifetime stat: survives
        /// clip-change stance resets.</summary>
        public float TotalAirtimeS { get; private set; }

        /// <summary>False only when DANCE_JUMP_ARC=0 switched the subsystem off.</summary>
        public static bool JumpArcEnabled
        {
            get { return JumpArcConfig.Enabled; }
        }

        /// <summary>
        /// Forgets the learned stance and any latch, so a new clip starts its
        /// own. Lifetime statistics survive the reset.
        /// </summary>
        public void ClearStance()
        {
            stanceLeftFootY = float.NaN;
            stanceRightFootY = float.NaN;
            airtimeLatched = false;
            landingSteps = 0;
            jumpAirClock = 0f;
            jumpStallClock = 0f;
            jumpGroundContactAge = int.MaxValue;
            jumpPrevMinClearance = float.NaN;
            jumpPrevLeft = float.NaN;
            jumpPrevRight = float.NaN;
            jumpDescentActive = false;
        }

        /// <summary>
        /// Finds each side's planted foot height by sampling the whole clip
        /// before it plays. Learning from live frames would mistake a clip
        /// that opens in midair for a new floor level. The pose is captured
        /// and restored around the sampling so the on-screen pose does not
        /// flicker through the clip's frames.
        /// </summary>
        public void PrepareStance(AnimationClip clip)
        {
            if (!JumpArcConfig.Enabled || clip == null || Instance == null || clip.length <= 0f)
            {
                return;
            }

            // the new clip starts its own stance: drop the old baseline, latch
            // and guards BEFORE learning, so a half-played jump from the
            // outgoing clip cannot leak across the seam
            ClearStance();

            var pose = CaptureLocalPose(Instance.transform);
            var sampleCount = Mathf.Max(2, Mathf.CeilToInt(clip.length * clip.frameRate) + 1);
            var leftSamples = new List<float>(sampleCount);
            var rightSamples = new List<float>(sampleCount);
            try
            {
                // resolve the foot bones once: the sampling loop must not walk
                // the hierarchy per sample (this runs once per clip change)
                var leftAnkle = FindBone(Instance.transform, "Ankle_offset_L");
                var leftToe = FindBone(Instance.transform, "Toe_offset_L");
                var rightAnkle = FindBone(Instance.transform, "Ankle_offset_R");
                var rightToe = FindBone(Instance.transform, "Toe_offset_R");
                for (var i = 0; i < sampleCount; i++)
                {
                    var time = clip.length * i / (sampleCount - 1);
                    clip.SampleAnimation(Instance, time);
                    // read the root live per sample: foot heights are
                    // RELATIVE to the rig root, so a wrapper that shifts
                    // between samples must not skew the contact distribution
                    var rootY = Instance.transform.position.y;
                    var left = SideFootY(leftAnkle, leftToe, rootY);
                    var right = SideFootY(rightAnkle, rightToe, rootY);
                    if (!float.IsNaN(left))
                    {
                        leftSamples.Add(left);
                    }

                    if (!float.IsNaN(right))
                    {
                        rightSamples.Add(right);
                    }
                }
            }
            finally
            {
                RestoreLocalPose(pose);
            }

            // the latch and guards were cleared before learning; the new clip
            // keeps its freshly measured baselines below
            stanceLeftFootY = PlantedBaseline(leftSamples);
            stanceRightFootY = PlantedBaseline(rightSamples);
        }

        /// <summary>The lower of one side's ankle and toe bone heights, relative to the rig root.</summary>
        private static float SideFootY(Transform ankle, Transform toe, float rootY)
        {
            var lowest = float.NaN;
            if (ankle != null)
            {
                lowest = ankle.position.y - rootY;
            }

            if (toe != null)
            {
                var ty = toe.position.y - rootY;
                if (float.IsNaN(lowest) || ty < lowest)
                {
                    lowest = ty;
                }
            }

            return lowest;
        }

        /// <summary>
        /// Finds the planted foot height from the low end of the clip's contact
        /// distribution. The lowest sustained contact is the floor reference,
        /// while a foot that spends most of the clip raised is not mistaken
        /// for the stance. Short crouches and transient samples do not
        /// dominate the selected percentile.
        /// </summary>
        private static float PlantedBaseline(List<float> samples)
        {
            if (samples == null || samples.Count == 0)
            {
                return float.NaN;
            }

            var sorted = new List<float>(samples);
            sorted.Sort();
            var percentileIndex = Mathf.Clamp(
                Mathf.FloorToInt(JumpArcConfig.StancePercentile * (sorted.Count - 1)),
                0,
                sorted.Count - 1);
            var candidate = sorted[percentileIndex];
            var total = 0f;
            var sampleCount = 0;
            foreach (var sample in samples)
            {
                if (Mathf.Abs(sample - candidate) <= JumpArcConfig.StanceCluster)
                {
                    total += sample;
                    sampleCount++;
                }
            }

            return sampleCount > 0 ? total / sampleCount : candidate;
        }

        /// <summary>
        /// Cached foot bones (ankle L, toe L, ankle R, toe R), resolved once
        /// against the instance's root transform. The per-frame latch reads
        /// these, so the guard branch stays O(1) instead of walking the
        /// hierarchy on every grounding call. A rebuilt instance (different
        /// root transform) invalidates the cache automatically.
        /// </summary>
        private Transform[] jumpFootBones;
        private Transform jumpFootBonesRoot;

        private Transform[] ResolveJumpFootBones()
        {
            if (Instance == null)
            {
                return null;
            }

            var root = Instance.transform;
            // Unity transform equality compares the native object, so a
            // rebuilt instance invalidates the cache even when the managed
            // wrapper address happens to repeat.
            if (jumpFootBones == null || jumpFootBonesRoot != root)
            {
                jumpFootBones = new[]
                {
                    FindBone(root, "Ankle_offset_L"),
                    FindBone(root, "Toe_offset_L"),
                    FindBone(root, "Ankle_offset_R"),
                    FindBone(root, "Toe_offset_R"),
                };
                jumpFootBonesRoot = root;
            }

            return jumpFootBones;
        }

        /// <summary>
        /// Lowest foot height on one side relative to the rig root, so the
        /// value does not change when the body is moved by a grounding
        /// correction. Reads the cached bone transforms: O(1) per side.
        /// </summary>
        public float LocalFootY(bool left)
        {
            var bones = ResolveJumpFootBones();
            if (bones == null)
            {
                return float.NaN;
            }

            var rootY = jumpFootBonesRoot.position.y;
            var lowest = float.NaN;
            for (var i = 0; i < 2; i++)
            {
                var node = bones[left ? i : i + 2];
                if (node == null)
                {
                    continue;
                }

                var y = node.position.y - rootY;
                if (float.IsNaN(lowest) || y < lowest)
                {
                    lowest = y;
                }
            }

            return lowest;
        }

        /// <summary>
        /// Advances the jump-latch state machine for one grounding call and
        /// reports whether the airborne subsystem owns this frame's height.
        /// True means the caller must skip its grounded correction: the clip's
        /// own vertical arc (latched jump) or the capped descent (post
        /// force-release) is playing. False means the caller's original
        /// grounded path runs unchanged.
        ///
        /// CLOCK DISCIPLINE. RoutineDriver pumps ApplyPose once per 60 Hz pose
        /// sub-step AND again on every dirty re-render, and a catch-up frame
        /// runs several sub-steps in a row, so ONE CALL IS NOT ONE SIM STEP.
        /// Two clocks keep the guards honest at any pump ratio:
        /// - the AIRTIME clock advances one fixed step per CHANGED pose.
        ///   Redundant re-renders of the same pose do not advance it, so the
        ///   cap cannot be inflated by the render/sub-step ratio.
        /// - the STALL clock (wall time, clamped to one fixed step per
        ///   repeated evaluation) tracks a latched pose that stops changing.
        ///   It catches the 1081 misfire class from the other side: a held
        ///   entrance freezes the airtime clock, so without this guard the
        ///   cap would never fire and the dancer would hover forever.
        /// Every transition is otherwise a pure function of the current pose
        /// plus latch state.
        /// </summary>
        private bool StepJumpArc(float floorY)
        {
            if (jumpDescentActive && TryJumpArcDescentStep(floorY))
            {
                return true;
            }

            var left = LocalFootY(true);
            var right = LocalFootY(false);
            var haveLeft = !float.IsNaN(left) && !float.IsNaN(stanceLeftFootY);
            var haveRight = !float.IsNaN(right) && !float.IsNaN(stanceRightFootY);
            var leftClearance = haveLeft ? left - stanceLeftFootY : 0f;
            var rightClearance = haveRight ? right - stanceRightFootY : 0f;

            // POSE CHANGE DETECTION. Foot heights read relative to the rig
            // root, so grounding corrections and the arming lift cannot fake
            // a change. Identical consecutive readings are either redundant
            // re-renders of the same sub-step or a genuinely held pose; they
            // must not advance the sim clock or the contact window.
            if (!float.IsNaN(jumpPrevLeft) && !float.IsNaN(jumpPrevRight)
                && left == jumpPrevLeft && right == jumpPrevRight)
            {
                if (airtimeLatched)
                {
                    var repeatClearance = haveLeft && haveRight
                        ? Mathf.Min(leftClearance, rightClearance)
                        : float.MaxValue;
                    if (repeatClearance <= JumpArcConfig.ExitClearance)
                    {
                        // The pose stands still AT THE STANCE: the clip held a
                        // landed frame. Progress the landing countdown on
                        // repeated poses too, or a held planted rest leaves
                        // the latch stuck until the airtime cap force-
                        // releases it -- a forced release on a REAL jump,
                        // seen in the offline simulation.
                        if (CountLandingStep(floorY))
                        {
                            return false;
                        }
                    }
                    else
                    {
                        // Hovering on a still pose: accrue wall seconds
                        // against the stall guard. Clamping deltaTime to one
                        // step keeps a capture-rig hitch from fast-forwarding
                        // the stall clock.
                        jumpStallClock += Mathf.Min(Time.deltaTime, FixedStepSeconds);
                        if (jumpStallClock > JumpArcConfig.StallSeconds)
                        {
                            ForceReleaseJump("stall");
                        }
                    }
                }

                return airtimeLatched || jumpDescentActive;
            }

            jumpPrevLeft = left;
            jumpPrevRight = right;
            var minClearance = Mathf.Min(leftClearance, rightClearance);

            if (!airtimeLatched)
            {
                // armed-by-floor-contact guard. The latch may only arm while
                // the floor contact is FRESH: within ArmWindowSteps changed
                // poses of both feet last reading planted. An offline
                // simulation of the naive "planted the previous frame" form
                // showed why the window beats a single-frame flag: takeoff
                // always crosses the dead zone between exit clearance (0.03)
                // and arm clearance (0.10), and a literal previous-frame flag
                // clears inside that band, so a real jump could NEVER arm.
                // The window survives the crossing yet still rejects the 1081
                // misfire class: a sustained wire-drop or an entrance hold
                // passes through the band over tens of seconds, its contact
                // age far past the window, and never latches. Saturating at
                // int.MaxValue: unchecked C# integer overflow would wrap the
                // counter negative, and the freshness test would then pass
                // spuriously on rigs whose bones never read planted.
                if (jumpGroundContactAge < int.MaxValue)
                {
                    jumpGroundContactAge++;
                }
                var planted = haveLeft && haveRight
                    && leftClearance <= JumpArcConfig.ExitClearance
                    && rightClearance <= JumpArcConfig.ExitClearance;
                if (planted)
                {
                    jumpGroundContactAge = 0;
                }

                var bothHigh = haveLeft && haveRight
                    && leftClearance >= JumpArcConfig.Clearance
                    && rightClearance >= JumpArcConfig.Clearance;
                var freshContact = jumpGroundContactAge <= JumpArcConfig.ArmWindowSteps;

                // rise gate: a snap-class jump from planted to high in one
                // changed pose is an engine correction or a wire event, not a
                // takeoff. A real jump rises centimetres per step.
                var saneRise = float.IsNaN(jumpPrevMinClearance)
                    || minClearance - jumpPrevMinClearance <= JumpArcConfig.ArmRiseMax;
                jumpPrevMinClearance = minClearance;

                if (bothHigh && freshContact && saneRise)
                {
                    ArmJump(floorY, minClearance);
                    // the arming frame is owned here: the subsystem lifts the
                    // body by the clearance already reached so the frozen arc
                    // starts at the amplitude the clip authored (see region
                    // header), and the grounded pin must not fight the lift.
                    return true;
                }

                return false;
            }

            // latched on a CHANGED pose: the clip's own vertical arc plays
            // untouched; the pose moved, so the stall clock is refilled.
            JumpArcActiveFrames++;
            jumpStallClock = 0f;
            if (minClearance > PeakAirHeightM)
            {
                PeakAirHeightM = minClearance;
            }

            jumpAirClock += FixedStepSeconds;
            TotalAirtimeS += FixedStepSeconds;
            if (jumpAirClock > JumpArcConfig.MaxAirtime)
            {
                // airtime cap: no real jump stays airborne this long. force
                // release, then glide the feet down instead of snapping them.
                ForceReleaseJump("airtime cap");
                return jumpDescentActive;
            }

            if (haveLeft && haveRight && minClearance <= JumpArcConfig.ExitClearance
                && CountLandingStep(floorY))
            {
                // the landing frame hands height back to the grounded path
                return false;
            }

            return true;
        }

        /// <summary>
        /// Progresses the landing countdown one step. Returns true once the
        /// countdown completes: the latch is dropped, the landing snap is
        /// recorded, and the caller hands height back to the grounded path.
        /// Called from BOTH the changed-pose path and the repeated-pose path,
        /// because a clip that holds its landed frame still has to complete
        /// the landing; without the repeated path a held planted rest would
        /// leave the latch stuck until the airtime cap force-released it.
        /// </summary>
        private bool CountLandingStep(float floorY)
        {
            landingSteps++;
            if (landingSteps < JumpArcConfig.LandingFrames)
            {
                return false;
            }

            airtimeLatched = false;
            landingSteps = 0;
            jumpAirClock = 0f;
            var landingFootY = LowestFootY();
            if (!float.IsNaN(landingFootY))
            {
                var landingSnap = Mathf.Abs(floorY - landingFootY);
                if (landingSnap > LargestLandingSnapM)
                {
                    LargestLandingSnapM = landingSnap;
                }
            }

            return true;
        }

        /// <summary>
        /// Arms a freshly detected jump. With DANCE_JUMP_ARM_LIFT on (default)
        /// the wrapper is lifted so the lowest foot sits exactly where the
        /// clip intends it: floor + the clearance just reached. Without the
        /// lift the grounded pin's dead-band drag stays baked into the wrapper
        /// and the arc that plays from here starts up to a threshold's depth
        /// lower than authored, which truncates the peak and puts the feet
        /// below the floor near landing (measured offline at ~0.12 m on a
        /// 0.45 m jump). The lift is calibrated from the bones' measured
        /// height, never guessed, and is at most the dead-band drag the pin
        /// accumulated since the last frame the grounded path ran.
        /// </summary>
        private void ArmJump(float floorY, float minClearance)
        {
            airtimeLatched = true;
            landingSteps = 0;
            jumpAirClock = 0f;
            jumpStallClock = 0f;
            JumpArcEvents++;
            if (!JumpArcConfig.ArmLift || Instance == null || minClearance <= 0f)
            {
                return;
            }

            var footWorld = float.NaN;
            var bones = ResolveJumpFootBones();
            if (bones != null)
            {
                for (var i = 0; i < 4; i++)
                {
                    if (bones[i] == null)
                    {
                        continue;
                    }

                    var y = bones[i].position.y;
                    if (float.IsNaN(footWorld) || y < footWorld)
                    {
                        footWorld = y;
                    }
                }
            }

            if (float.IsNaN(footWorld))
            {
                footWorld = LowestFootY();
            }

            if (float.IsNaN(footWorld))
            {
                return;
            }

            var lift = Mathf.Max(0f, floorY + minClearance - footWorld);
            if (lift > 0f)
            {
                var pos = Instance.transform.position;
                Instance.transform.position =
                    new Vector3(pos.x, pos.y + lift, pos.z);
            }
        }

        /// <summary>
        /// Force-releases a latched jump whose guard tripped (airtime cap or
        /// stalled pose): drop the latch, start the capped glide so the feet
        /// come down smoothly, and count the event. Pure bookkeeping plus the
        /// glide hand-off; never snaps.
        /// </summary>
        private void ForceReleaseJump(string reason)
        {
            airtimeLatched = false;
            landingSteps = 0;
            jumpAirClock = 0f;
            jumpStallClock = 0f;
            jumpDescentActive = true;
            // Poison contact freshness until the clip itself plants the feet
            // again: without this, a sustained-high waveform (the misfire
            // class the guards exist for) would satisfy "fresh contact"
            // straight out of the glide and re-latch in an endless
            // cap -> glide -> re-latch loop instead of settling.
            jumpGroundContactAge = int.MaxValue;
            JumpArcForcedReleases++;
            Debug.Log($"[jump-arc] member={bodyBundleName} force-release ({reason}) " +
                      $"totalAirtime={TotalAirtimeS:F2}s jumps={JumpArcEvents}");
        }

        /// <summary>
        /// One step of the capped descent that follows an airtime-cap force
        /// release. Moves the wrapper toward the floor by at most
        /// DANCE_GROUND_DESCENT_STEP per frame, so a mis-detected hold sinks
        /// smoothly instead of snapping down. Returns false, and deactivates,
        /// once the feet are home or the rig cannot be measured.
        /// </summary>
        private bool TryJumpArcDescentStep(float floorY)
        {
            var footY = LowestFootY();
            if (float.IsNaN(footY))
            {
                jumpDescentActive = false;
                return false;
            }

            var dy = floorY - footY;
            if (Mathf.Abs(dy) <= 0.0005f)
            {
                jumpDescentActive = false;
                return false;
            }

            var step = Mathf.Clamp(dy, -JumpArcConfig.DescentStep, JumpArcConfig.DescentStep);
            var height = Instance.transform.position;
            Instance.transform.position = new Vector3(height.x, height.y + step, height.z);
            return true;
        }

        private struct LocalPose
        {
            public Transform transform;
            public Vector3 localPosition;
            public Quaternion localRotation;
            public Vector3 localScale;
        }

        private static List<LocalPose> CaptureLocalPose(Transform root)
        {
            var pose = new List<LocalPose>();
            CaptureLocalPose(root, pose);
            return pose;
        }

        private static void CaptureLocalPose(Transform current, List<LocalPose> pose)
        {
            pose.Add(new LocalPose
            {
                transform = current,
                localPosition = current.localPosition,
                localRotation = current.localRotation,
                localScale = current.localScale
            });

            for (var i = 0; i < current.childCount; i++)
            {
                CaptureLocalPose(current.GetChild(i), pose);
            }
        }

        private static void RestoreLocalPose(List<LocalPose> pose)
        {
            if (pose == null)
            {
                return;
            }

            for (var i = pose.Count - 1; i >= 0; i--)
            {
                var item = pose[i];
                if (item.transform == null)
                {
                    continue;
                }

                item.transform.localPosition = item.localPosition;
                item.transform.localRotation = item.localRotation;
                item.transform.localScale = item.localScale;
            }
        }

        private void OnDestroy()
        {
            if (!JumpArcConfig.Enabled)
            {
                return;
            }

            Debug.Log($"[jump-arc] member={bodyBundleName} frames={JumpArcActiveFrames} " +
                      $"peak={PeakAirHeightM:F3} maxLandSnap={LargestLandingSnapM:F3} " +
                      $"airtime={TotalAirtimeS:F2}s " +
                      $"jumps={JumpArcEvents} forced={JumpArcForcedReleases}");
        }

        #endregion



        /// <summary>The prefab nodes our decoded rig paths map onto.</summary>
        public Dictionary<string, Transform> RealNodes { get; private set; } =
            new Dictionary<string, Transform>();

        /// <summary>The bound nodes in parent first order, for the pose filter.</summary>
        public List<KeyValuePair<string, Transform>> OrderedNodes { get; } = new List<KeyValuePair<string, Transform>>();

        /// <summary>
        /// Instantiates the character prefab from the local game install. Returns false
        /// when the install or the bundle is not present, leaving the lab usable with
        /// the proxy skeleton instead.
        /// </summary>
        public bool Load()
        {
            var metaPath = Path.Combine(dataRoot, "meta");
            if (!File.Exists(metaPath))
            {
                Debug.LogWarning($"[dancelab] game meta database not found at {metaPath}, staying on the proxy rig");
                return false;
            }

            using (var meta = GameMetaReader.MetaDb.Open(metaPath))
            {
                if (meta == null)
                {
                    return false;
                }

                var row = meta.Lookup(bodyBundleName);
                if (row == null && !string.IsNullOrEmpty(bodyBundleName))
                {
                    // the manifest spells some bundles lower-case and the db keeps the
                    // original casing, so fall back to a case-insensitive match
                    row = meta.Lookup(bodyBundleName.ToLowerInvariant());
                }
                if (row == null && !string.IsNullOrEmpty(bodyBundleName))
                {
                    row = meta.Lookup(bodyBundleName.Replace("/bdy", "/Bdy"));
                }
                if (row == null)
                {
                    Debug.LogWarning($"[dancelab] body bundle not in the meta database: {bodyBundleName}");
                    return false;
                }

                // the shader bundle has to be open before any material, otherwise the
                // game's materials resolve to unity's magenta error shader.
                LoadGameShaders(meta);

                // the game's body prefabs reference their materials in other bundles, so
                // those prerequisites must be open before the body loads or every
                // material slot comes back null.
                LoadPrerequisites(meta, row);

                var bundle = GameMetaReader.OpenBundle(row, dataRoot);
                if (bundle == null)
                {
                    return false;
                }

                var prefabName = FindPrefab(bundle);
                if (prefabName == null)
                {
                    Debug.LogWarning("[dancelab] no prefab inside the body bundle");
                    bundle.Unload(false);
                    return false;
                }

                var prefab = bundle.LoadAsset<GameObject>(prefabName);
                if (prefab == null)
                {
                    bundle.Unload(false);
                    return false;
                }

                Instance = Instantiate(prefab);
                // the name must stay as the prefab shipped: legacy clip bindings are
                // rooted at it, and renaming the instance unbinds every curve
                Instance.transform.SetParent(transform, false);
                ForceKnownMaterials(Instance);
                AttachHead(meta, characterId > 0 ? characterId : CharaIdFromBody(bodyBundleName));
                Debug.Log($"[dancelab] loaded character prefab {prefabName}");
            }

            BindRoot = Instance.transform.Find("Position");
            if (BindRoot == null)
            {
                Debug.LogWarning("[dancelab] character prefab has no Position transform");
                return false;
            }

            Animator = Instance.GetComponent<Animation>();
            if (Animator == null)
            {
                Animator = Instance.AddComponent<Animation>();
            }
            Animator.playAutomatically = false;

            IndexBoundNodes(BindRoot);
            ReportSkinStructure();
            CacheLegBoneRests();
            CacheStature();

            // the game prefab faces +Z natively, the same convention the concert
            // formation track assumes, so no compensating spin is applied here
            Instance.transform.rotation = Quaternion.identity;

            foreach (var skinned in Instance.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                skinned.updateWhenOffscreen = true;
                skinned.forceMatrixRecalculationPerRender = true;
            }

            Debug.Log($"[dancelab] character ready, {boundNodes.Count} bind nodes indexed");
            ReportRenderState();
            return true;
        }

        /// <summary>
        /// Reports what the renderers look like before the first frame, so a blank
        /// stage can be traced to a missing shader, a hidden mesh or an empty skin.
        /// </summary>
        private void ReportRenderState()
        {
            foreach (var r in Instance.GetComponentsInChildren<Renderer>(true))
            {
                var smr = r as SkinnedMeshRenderer;
                var desc = $"[dancelab] RS {r.GetType().Name} '{r.name}' enabled={r.enabled}";
                if (smr != null)
                {
                    desc += $" verts={(smr.sharedMesh == null ? -1 : smr.sharedMesh.vertexCount)}";
                    desc += $" vis={smr.isVisible}";
                    desc += $" bounds={smr.localBounds.size}";
                    desc += $" skinOk={(smr.bones == null ? -1 : smr.bones.Length)}";
                }

                var mats = r.sharedMaterials;
                desc += $" mats={mats.Length}";
                foreach (var m in mats)
                {
                    if (m == null)
                    {
                        desc += " NULLMAT";
                        continue;
                    }

                    var sh = m.shader;
                    var shName = sh == null ? "NOSHADER" : sh.name;
                    var col = m.HasProperty("_BaseColor") ? m.GetColor("_BaseColor").ToString()
                        : (m.HasProperty("_Color") ? m.GetColor("_Color").ToString() : "-");
                    var tex = m.HasProperty("_MainTex") ? (m.GetTexture("_MainTex") == null ? "NOTEX" : "TEX") : "-";
                    desc += $" [{m.name}|{shName}|{col}|{tex}]";

                    if (sh != null)
                    {
                        var props = new System.Text.StringBuilder();
                        for (var pi = 0; pi < sh.GetPropertyCount(); pi++)
                        {
                            var pn = sh.GetPropertyName(pi);
                            var pt = sh.GetPropertyType(pi);
                            string pv = "";
                            try
                            {
                                if (pt == UnityEngine.Rendering.ShaderPropertyType.Texture)
                                {
                                    pv = m.GetTexture(pn) == null ? "-" : m.GetTexture(pn).name;
                                }
                            }
                            catch
                            {
                                pv = "?";
                            }

                            props.Append($"{pn}:{pt}:{pv} ");
                        }

                        desc += $" PROPS[{props}]";
                    }
                }

                Debug.Log(desc);
            }
        }

        /// <summary>
        /// Opens the game's shader bundle once, so the character materials resolve to
        /// the game's own shaders instead of unity's magenta error shader.
        /// </summary>
        private static AssetBundle gameShaderBundle;

        private void LoadGameShaders(GameMetaReader.MetaDb meta)
        {
            if (gameShaderBundle != null)
            {
                return;
            }

            var shaderRow = meta.Lookup("shader");
            if (shaderRow == null)
            {
                Debug.LogWarning("[dancelab] shader bundle not in the meta database");
                return;
            }

            gameShaderBundle = GameMetaReader.OpenBundle(shaderRow, dataRoot);
            if (gameShaderBundle == null)
            {
                Debug.LogWarning("[dancelab] shader bundle did not open");
                return;
            }

            Debug.Log($"[dancelab] shader bundle loaded: {gameShaderBundle.GetAllAssetNames().Length} assets");
        }

        /// <summary>Pulls the chara id (e.g. 1001) out of a bdy1001_00-style bundle name.</summary>
        private static int CharaIdFromBody(string bundleName)
        {
            if (string.IsNullOrEmpty(bundleName)) return 0;
            var m = System.Text.RegularExpressions.Regex.Match(bundleName, @"(\d{3,5})");
            return m.Success && int.TryParse(m.Groups[1].Value, out var id) ? id : 0;
        }

        /// <summary>
        /// Merges the character's head prefab (chr{id}_00) onto the body skeleton, the
        /// UV2 stage_loader.attach_head path: remap the head's skinned bones onto the
        /// body's bones by name, reparent survivors, destroy the duplicates.
        /// </summary>
        private void AttachHead(GameMetaReader.MetaDb meta, int charaId)
        {
            if (charaId <= 0 || Instance == null)
            {
                Debug.LogWarning($"[dancelab] no head attach: charaId={charaId} instance={(Instance == null ? "null" : "ok")}");
                return;
            }

            var headName = $"3d/chara/head/chr{charaId}_00/pfb_chr{charaId}_00";
            var row = meta.Lookup(headName) ?? meta.Lookup(headName.ToLowerInvariant());
            if (row == null)
            {
                Debug.LogWarning($"[dancelab] no head bundle row {headName}");
                return;
            }

            if (!string.IsNullOrEmpty(row.prereq))
                LoadPrerequisites(meta, row);

            var bundle = GameMetaReader.OpenBundle(row, dataRoot);
            if (bundle == null)
            {
                Debug.LogWarning($"[dancelab] head bundle did not open: {headName}");
                return;
            }

            var prefabName = FindPrefab(bundle);
            var prefab = prefabName == null ? null : bundle.LoadAsset<GameObject>(prefabName);
            if (prefab == null)
            {
                Debug.LogWarning($"[dancelab] head LoadAsset null: {headName}");
                return;
            }

            var head = Instantiate(prefab);
            int headRenderers = head.GetComponentsInChildren<Renderer>(true).Length;

            var bodyBones = new Dictionary<string, Transform>();
            foreach (var smr in Instance.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                foreach (var b in smr.bones)
                    if (b != null && !bodyBones.ContainsKey(b.name)) bodyBones[b.name] = b;

            var replaced = new List<Transform>();
            int remappedTotal = 0, kept = 0;
            foreach (var skin in head.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (skin.rootBone != null && bodyBones.TryGetValue(skin.rootBone.name, out var newRoot))
                    skin.rootBone = newRoot;
                var remapped = new Transform[skin.bones.Length];
                for (int i = 0; i < remapped.Length; i++)
                {
                    var src = skin.bones[i];
                    if (src != null && bodyBones.TryGetValue(src.name, out var tgt))
                    {
                        remapped[i] = tgt;
                        src.position = tgt.position;
                        while (src.childCount > 0) src.GetChild(0).SetParent(tgt);
                        if (!replaced.Contains(src)) replaced.Add(src);
                        remappedTotal++;
                    }
                    else
                    {
                        remapped[i] = src;
                        if (src != null) kept++;
                    }
                }
                skin.bones = remapped;
            }

            while (head.transform.childCount > 0)
                head.transform.GetChild(0).SetParent(Instance.transform);
            foreach (var dead in replaced)
                if (dead != null) Destroy(dead.gameObject);
            Destroy(head);

            ForceKnownMaterials(Instance);
            Debug.Log($"[dancelab] head merged chr{charaId}_00: {headRenderers} renderers, {remappedTotal} bones remapped, {kept} kept, body skeleton {bodyBones.Count}");
        }

        /// <summary>
        /// Opens the prerequisite bundles a body asset declares, so the material
        /// externals it points at resolve when the body is instantiated.
        /// </summary>
        private void LoadPrerequisites(GameMetaReader.MetaDb meta, GameMetaReader.AssetRow row)
        {
            if (row == null || string.IsNullOrEmpty(row.prereq))
            {
                return;
            }

            var loaded = new HashSet<string>();
            foreach (var name in row.prereq.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                LoadPrerequisiteBundle(meta, name.Trim(), loaded, 0);
            }
        }

        /// <summary>
        /// Opens one prerequisite bundle and the prerequisites it declares in turn,
        /// because a material bundle points at its textures through another level.
        /// </summary>
        private void LoadPrerequisiteBundle(
            GameMetaReader.MetaDb meta, string name, HashSet<string> loaded, int depth)
        {
            if (depth > 4 || string.IsNullOrEmpty(name) || !loaded.Add(name))
            {
                return;
            }

            var prereqRow = meta.Lookup(name) ?? meta.Lookup(name.ToLowerInvariant());
            if (prereqRow == null)
            {
                Debug.LogWarning($"[dancelab] prerequisite bundle missing from the meta database: {name}");
                return;
            }

            var bundle = GameMetaReader.OpenBundle(prereqRow, dataRoot);
            if (bundle == null)
            {
                Debug.LogWarning($"[dancelab] prerequisite bundle did not open: {name}");
                return;
            }

            Debug.Log($"[dancelab] prerequisite bundle loaded: {name}");

            if (!string.IsNullOrEmpty(prereqRow.prereq))
            {
                foreach (var nested in prereqRow.prereq.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    LoadPrerequisiteBundle(meta, nested.Trim(), loaded, depth + 1);
                }
            }
        }

        /// <summary>Tints each cast member by its outfit colour when supplied.</summary>
        public Color outfitTint = Color.white;
        public bool useOutfitTint;

        /// <summary>
        /// Swaps every renderer material on the character for the project material that
        /// provably ships in the standalone player, since the game's toon shaders are
        /// stripped from this build.
        /// </summary>
        private void ForceKnownMaterials(GameObject instance)
        {
            Material fallback = Resources.Load<Material>("boneproxy");
            if (fallback == null)
            {
                Debug.LogWarning("[dancelab] no boneproxy material found in Resources");
                return;
            }

            // the race kit splits the body mesh into hair, skin, torso and hips so
            // the costume can be painted on the real geometry
            var skin = new Material(fallback);
            skin.color = new Color(0.98f, 0.82f, 0.74f);
            var hair = new Material(fallback);
            hair.color = new Color(0.26f, 0.18f, 0.14f);
            var top = new Material(fallback);
            top.color = new Color(0.94f, 0.94f, 0.96f);
            var shorts = new Material(fallback);
            shorts.color = useOutfitTint ? outfitTint : new Color(0.20f, 0.22f, 0.28f);
            var kit = new[] { skin, hair, top, shorts };

            var report = new List<string>();
            var realMaterials = 0;
            foreach (var renderer in instance.GetComponentsInChildren<Renderer>())
            {
                var mats = renderer.sharedMaterials;
                for (var i = 0; i < mats.Length; i++)
                {
                    var original = mats[i];
                    report.Add($"{renderer.gameObject.name}[{i}] {(original == null ? "<null>" : original.name)}");

                    if (original != null)
                    {
                        // the game's own material resolved, so keep its texture and tint
                        // the colour channels the game would have driven from code.
                        realMaterials++;

                        // the game material already carries the costume's texture and
                        // the colour the dress row recorded, so it is left alone
                        continue;
                    }

                    // the slot stayed empty, so fall back to the region's flat colour
                    mats[i] = new Material(fallback);
                }

                renderer.sharedMaterials = mats;
            }

            if (realMaterials == 0)
            {
                // no material survived, so the geometry itself carries the costume
                foreach (var renderer in instance.GetComponentsInChildren<Renderer>())
                {
                    RaceKitBuilder.Apply(renderer, kit);
                }
            }
            else
            {
                Debug.Log($"[dancelab] {realMaterials} game materials resolved on the character");
            }

            var reportPath = System.Environment.GetEnvironmentVariable("DANCE_LOG_MATERIALS");
            if (!string.IsNullOrEmpty(reportPath))
            {
                System.IO.File.AppendAllLines(reportPath, report);
            }
        }

        /// <summary>
        /// Picks the colour for one material, keeping skin and hair natural while the
        /// costume areas carry the character's own separating colour.
        /// </summary>
        private static Color RegionColour(string materialName, Color tint)
        {
            var name = (materialName ?? string.Empty).ToLowerInvariant();
            if (name.Contains("hair"))
            {
                return new Color(0.28f, 0.20f, 0.16f);
            }

            if (name.Contains("skin") || name.Contains("body") ||
                name.Contains("face") || name.Contains("neck"))
            {
                return new Color(0.98f, 0.82f, 0.74f);
            }

            if (name.Contains("eye"))
            {
                return new Color(0.12f, 0.10f, 0.10f);
            }

            return tint;
        }

        /// <summary>
        /// Loads the game's own motion clips for one song part from the local install.
        /// These are the shipped clips, so their curve bindings match the character
        /// prefab exactly.
        /// </summary>
        /// <summary>
        /// Loads every motion clip the install ships for a song part. The gameplay
        /// variants (_ac_b and friends) live inside the base bundle, so the whole
        /// bundle is harvested rather than looked up clip by clip.
        /// </summary>
        public Dictionary<string, AnimationClip> LoadSongClips(IEnumerable<string> clipNames)
        {
            var loaded = new Dictionary<string, AnimationClip>();
            if (!File.Exists(Path.Combine(dataRoot, "meta")))
            {
                return loaded;
            }

            var parts = new HashSet<string>();
            var shorts = new HashSet<string>();
            foreach (var clipName in clipNames)
            {
                // the song part is spelled out inside the clip name, e.g. anm_liv_son1004_1st
                // no hardcoded default: if we can't parse it from the name, skip it
                var songPart = "";
                var parsed = System.Text.RegularExpressions.Regex.Match(clipName, @"son\d+");
                if (parsed.Success)
                {
                    songPart = parsed.Value;
                }
                else
                {
                    Debug.LogWarning($"[dancelab] clip {clipName} has no parseable song part, skipping");
                    continue;
                }

                parts.Add(songPart);
                shorts.Add(clipName.Substring(clipName.LastIndexOf('/') + 1));
            }

            using (var meta = GameMetaReader.MetaDb.Open(Path.Combine(dataRoot, "meta")))
            {
                if (meta == null)
                {
                    return loaded;
                }

                foreach (var songPart in parts)
                {
                    var bases = new HashSet<string>();
                    foreach (var shortName in shorts)
                    {
                        var lowered = shortName.ToLowerInvariant();
                        if (lowered.StartsWith("anm_liv_" + songPart))
                        {
                            bases.Add(lowered);
                        }
                    }

                    foreach (var bundleBase in bases)
                    {
                        var row = meta.Lookup($"3d/motion/live/body/{songPart}/{bundleBase}") ??
                                  meta.Lookup($"3d/motion/live/body/{songPart}/{bundleBase.ToUpperInvariant()}");
                        if (row == null)
                        {
                            continue;
                        }

                        var bundle = GameMetaReader.OpenBundle(row, dataRoot);
                        if (bundle == null)
                        {
                            continue;
                        }

                        foreach (var asset in bundle.GetAllAssetNames())
                        {
                            var clip = bundle.LoadAsset<AnimationClip>(asset);
                            if (clip != null)
                            {
                                loaded[clip.name] = clip;
                            }
                        }
                        bundle.Unload(false);
                    }
                }
            }

            Debug.Log("[dancelab] game motion clips loaded: " + loaded.Count);
            foreach (var kv in loaded)
            {
                Debug.Log("[dancelab] GAMECLIP " + kv.Key + " len=" + kv.Value.length.ToString("F3") + "s frames=" + kv.Value.frameRate);
            }
            return loaded;
        }

        /// <summary>Discovers every concert song part (sonXXXX) that ships motion clips in the local install.</summary>
        public static HashSet<string> DiscoverConcerts(string dataRoot)
        {
            var concerts = new HashSet<string>();
            var metaPath = Path.Combine(dataRoot, "meta");
            if (!File.Exists(metaPath))
            {
                return concerts;
            }

            using (var meta = GameMetaReader.MetaDb.Open(metaPath))
            {
                if (meta == null)
                {
                    return concerts;
                }

                // all live body motion bundles live at 3d/motion/live/body/<songPart>/anm_liv_<songPart>_*
                var names = meta.NamesContaining("anm_liv_son", 5000);
                foreach (var name in names)
                {
                    // extract song part from path: 3d/motion/live/body/son1004/anm_liv_son1004_1st
                    var slash = name.LastIndexOf('/');
                    if (slash < 0 || slash + 1 >= name.Length)
                    {
                        continue;
                    }
                    var part = name.Substring(0, slash);
                    var partSlash = part.LastIndexOf('/');
                    if (partSlash < 0)
                    {
                        continue;
                    }
                    var songPart = part.Substring(partSlash + 1);
                    if (songPart.StartsWith("son"))
                    {
                        concerts.Add(songPart);
                    }
                }
            }

            return concerts;
        }

        /// <summary>Binds one legacy animation clip to the character.</summary>
        public void BindClip(AnimationClip clip)
        {
            if (clip == null || Animator == null)
            {
                return;
            }

            if (!Animator.GetClip(clip.name))
            {
                Animator.AddClip(clip, clip.name);
            }
            boundClips[clip.name] = clip;
        }

        /// <summary>
        /// <summary>Reports what the shipped prefab skins are made of.</summary>
        private void ReportSkinStructure()
        {
            var renderers = Instance.GetComponentsInChildren<Renderer>();
            Debug.Log($"[dancelab] SKININFO renderers={renderers.Length}");
            foreach (var r in renderers)
            {
                var smr = r as SkinnedMeshRenderer;
                if (smr == null)
                {
                    var mf = r.GetComponent<MeshFilter>();
                    Debug.Log($"[dancelab] SKININFO renderer={r.GetType().Name} name={r.gameObject.name} " +
                              $"verts={(mf != null && mf.sharedMesh != null ? mf.sharedMesh.vertexCount : 0)}");
                    continue;
                }

                Debug.Log($"[dancelab] SKININFO skinned name={smr.gameObject.name} bones={smr.bones.Length} " +
                          $"root={(smr.rootBone != null ? smr.rootBone.name : "null")} " +
                          $"verts={(smr.sharedMesh != null ? smr.sharedMesh.vertexCount : 0)}");
                for (var i = 0; i < System.Math.Min(16, smr.bones.Length); i++)
                {
                    var b = smr.bones[i];
                    Debug.Log($"[dancelab] SKININFO   bone[{i}] {(b != null ? b.name : "null")}");
                }
            }
        }

        /// <summary>
        /// Maps our decoded rig paths onto the shipped prefab's nodes by suffix match.
        /// The prefab nests the same bone names under its own bundle root, so the tail
        /// of each path identifies the same joint.
        /// </summary>
        public Dictionary<string, Transform> MapRealNodes(IList<string> ourPaths)
        {
            var mapping = new Dictionary<string, Transform>();
            if (ourPaths == null || BindRoot == null)
            {
                return mapping;
            }

            // only the nodes the skin actually deforms can carry a pose, so build the
            // lookup from the renderer's own bone list rather than the whole hierarchy
            var byTail = new Dictionary<string, Transform>();
            foreach (var renderer in BindRoot.GetComponentsInChildren<SkinnedMeshRenderer>())
            {
                foreach (var bone in renderer.bones)
                {
                    if (bone == null)
                    {
                        continue;
                    }
                    var tail = TailOf(PathWithin(BindRoot, bone));
                    if (!byTail.ContainsKey(tail))
                    {
                        byTail[tail] = bone;
                    }
                }
            }

            foreach (var kv in boundNodes)
            {
                var tail = TailOf(kv.Key);
                if (!byTail.ContainsKey(tail))
                {
                    byTail[tail] = kv.Value;
                }
            }

            foreach (var path in ourPaths)
            {
                var tail = TailOf(path);
                Transform found;
                if (byTail.TryGetValue(tail, out found))
                {
                    mapping[path] = found;
                }
            }

            RealNodes = mapping;
            Debug.Log($"[dancelab] rig paths mapped onto the prefab: {mapping.Count}/{ourPaths.Count}");
            return mapping;
        }

        private static string PathWithin(Transform root, Transform node)
        {
            var parts = new List<string>();
            var cur = node;
            while (cur != null && cur != root)
            {
                parts.Insert(0, cur.name);
                cur = cur.parent;
            }
            return string.Join("/", parts.ToArray());
        }

        private static string TailOf(string path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return "";
            }
            var slash = path.LastIndexOf('/');
            return slash < 0 ? path : path.Substring(slash + 1);
        }

        private Vector3 plantedAnchor;
        private bool planted;
        private Vector3 standBaseline;
        private bool standCaptured;
        private Bounds cachedBounds;
        private Vector3 slotPoint;
        private bool isShown = false;
        private bool hasSlot;

        /// <summary>
        /// True when the motion clip's own root track places this dancer, so her
        /// travel is the concert's staging and must not be taken back.
        /// </summary>
        public bool keepClipTravel;

        /// <summary>
        /// True when the dancer's own walk is kept but measured from where she
        /// started, so the walk-in and walk-out survive while the group stays in
        /// line. The clip's root track is the walk, and the lane mark is where
        /// she began, so the mark plus the travel since the start is her spot.
        /// </summary>
        public bool keepTravelFromStart;

        private Vector3 travelOrigin;
        private bool hasTravelOrigin;

        /// <summary>
        /// Re-anchors the walk when the schedule moves the dancer to another
        /// clip or to another part of the same clip. The new segment's own
        /// opening root value becomes the reference and the walk she has
        /// already made is carried, so the segment's motion is added on top of
        /// the walk. Clearing the origin at a switch throws her back onto her
        /// lane mark.
        /// </summary>
        public void ReanchorTravel(Vector3 segmentHeadRoot, Vector3 travelSoFar)
        {
            if (BindRoot == null)
            {
                return;
            }

            // the walk carries in x and z, so the segment's motion is added on
            // top of the ground she has already covered. the vertical arc is
            // measured from the segment's own head instead, because a jump is
            // per segment and carrying its baseline would sink or lift her.
            travelOrigin = new Vector3(
                segmentHeadRoot.x - travelSoFar.x,
                segmentHeadRoot.y,
                segmentHeadRoot.z - travelSoFar.z);
            hasTravelOrigin = true;
        }

        /// <summary>
        /// Records where the dancer's walk began, so the walk can be measured
        /// from her own starting spot rather than from the concert's stage.
        /// </summary>
        public void CaptureTravelOrigin()
        {
            if (BindRoot == null || hasTravelOrigin)
            {
                return;
            }

            travelOrigin = BindRoot.localPosition;
            hasTravelOrigin = true;
        }

        /// <summary>
        /// Forgets the dancer's walk origin, so the next routine starts a new one.
        /// </summary>
        public void ClearTravelOrigin()
        {
            hasTravelOrigin = false;
            travelOrigin = Vector3.zero;
        }

        /// <summary>
        /// The dancer's own travel since she started, which is the walk the
        /// learner is meant to copy. The root node carries only the travel once
        /// the opening offset has been taken out of it.
        /// </summary>
        public Vector3 TravelFromStart
        {
            get
            {
                if (BindRoot == null || !hasTravelOrigin)
                {
                    return Vector3.zero;
                }
                return BindRoot.localPosition;
            }
        }

        /// <summary>
        /// Takes the dancer's opening root offset out of the skeleton, so the
        /// root node carries only the travel since she started. The clip writes
        /// the root every frame, so the offset is subtracted each time rather
        /// than once.
        /// </summary>
        public void ApplyTravelFromStart()
        {
            if (BindRoot == null || !hasTravelOrigin)
            {
                return;
            }

            BindRoot.localPosition = BindRoot.localPosition - travelOrigin;
        }

        /// <summary>
        /// Pins the animated Position node to one spot. Concert clips bake locomotion
        /// into this node, so for practice we freeze it at its opening value; assigning
        /// the absolute anchor every frame cannot accumulate drift.
        /// </summary>
        public void CancelRootOffset()
        {
            if (BindRoot == null)
            {
                return;
            }

            // when the clip's own root track places this dancer, the root's travel
            // is the concert's staging and must not be frozen at its opening value
            if (keepClipTravel)
            {
                return;
            }

            // when the walk is kept relative to her own starting spot, the root's
            // travel is the dancer's walk and must not be frozen either
            if (keepTravelFromStart)
            {
                return;
            }

            if (!planted)
            {
                plantedAnchor = BindRoot.localPosition;
                planted = true;
            }

            BindRoot.localPosition = plantedAnchor;
        }

        /// <summary>
        /// Keeps the dancer at one spot in the world. The concert's clips bake
        /// locomotion into the skeleton, so this takes back only the travel that
        /// the clip itself carries and leaves the authored stage position in charge.
        /// </summary>
        public void HoldGround()
        {
            // when the clip's own root track places the dancer, its travel is the
            // concert's staging and must survive, so nothing is taken back here
            if (keepClipTravel)
            {
                return;
            }

            var renderer = Instance.GetComponentInChildren<SkinnedMeshRenderer>();
            if (renderer == null)
            {
                return;
            }

            cachedBounds = renderer.bounds;

            // with a fixed slot the body is pulled back onto it every frame, so the
            // clip's baked travel cannot carry her off the line
            if (hasSlot)
            {
                var off = new Vector3(slotPoint.x - cachedBounds.center.x,
                                      0f,
                                      slotPoint.z - cachedBounds.center.z);
                if (off.magnitude > 0.001f)
                {
                    Instance.transform.position += off;
                }
                return;
            }

            if (!standCaptured)
            {
                standBaseline = cachedBounds.center;
                standCaptured = true;
                return;
            }

            var excess = standBaseline - cachedBounds.center;
            // a dance bob or lean is a fraction of a metre; walking is metres, so only
            // the gross travel is undone and the small motion is left alone
            excess.y = 0f;
            if (excess.magnitude < 0.02f)
            {
                return;
            }

            Instance.transform.position += excess;
        }

        /// <summary>The spot this dancer is meant to occupy right now.</summary>
        public Vector3 CurrentSlot
        {
            get { return hasSlot ? slotPoint : Instance.transform.position; }
        }

        /// <summary>
        /// Moves the spot this dancer occupies. The caller sets the dance-room
        /// position from the concert's authored formation track.
        /// </summary>
        public void MoveSlot(Vector3 worldPoint)
        {
            slotPoint = worldPoint;
            hasSlot = true;
        }

        /// <summary>
        /// Where the dancer actually is on the floor right now, which is the
        /// formation spot plus the walk her own clip carries. The camera frames
        /// this, not the bare formation spot, so a dancer who walks is framed
        /// where she is rather than where she started.
        /// </summary>
        public Vector3 WorldSpot
        {
            get
            {
                if (Instance == null)
                {
                    return CurrentSlot;
                }

                var smr = Instance.GetComponentInChildren<SkinnedMeshRenderer>();
                if (smr == null)
                {
                    return CurrentSlot;
                }

                return smr.bounds.center;
            }
        }

        /// <summary>
        /// The world positions of the dancer's rendered feet and body, read from
        /// the bones that are actually drawn: the left and right foot (the lower
        /// of the ankle and toe bone) and the hip, which is her centre. Also the
        /// clip's own raw root travel, which the composition adds on top of the
        /// formation anchor. Logged per frame so a placement defect is measured
        /// on the body that is drawn, not on the anchor that feeds it.
        /// </summary>
        public void MeasureRenderedPose(
            out Vector3 body,
            out Vector3 leftFoot,
            out Vector3 rightFoot,
            out Vector3 clipRoot)
        {
            body = CoreCentre;
            clipRoot = BindRoot != null ? BindRoot.localPosition : Vector3.zero;
            leftFoot = Vector3.zero;
            rightFoot = Vector3.zero;
            if (Instance == null)
            {
                return;
            }

            var lf = LowestFootBone(true);
            var rf = LowestFootBone(false);
            if (lf != null)
            {
                leftFoot = lf.position;
            }
            if (rf != null)
            {
                rightFoot = rf.position;
            }
        }

        /// <summary>
        /// Extra per-frame geometry beyond root/body/feet, logged beside the
        /// positioning row so a POSE-level pop (silhouette moves, root does
        /// not) can be attributed to a writer instead of inferred: the top of
        /// the drawn mesh bounds, which a deep fold lowers without moving the
        /// root, and the instance yaw that PlantFeetAndFacing writes every
        /// frame — a one-frame yaw flicker swings the drawn arms and head
        /// dozens of pixels while the root sits perfectly still.
        /// </summary>
        public void MeasurePoseExtras(out float topBoundsY, out float instanceYawDeg)
        {
            topBoundsY = float.NaN;
            instanceYawDeg = float.NaN;
            if (Instance == null)
            {
                return;
            }

            instanceYawDeg = Instance.transform.rotation.eulerAngles.y;
            var smr = Instance.GetComponentInChildren<SkinnedMeshRenderer>();
            if (smr != null)
            {
                topBoundsY = smr.bounds.max.y;
            }
        }

        /// <summary>
        /// The lower of the ankle and toe bones on one side, in world space, so
        /// the logged foot is the point that actually reaches the floor.
        /// </summary>
        private Transform LowestFootBone(bool left)
        {
            if (Instance == null)
            {
                return null;
            }

            var names = left
                ? new[] { "Ankle_offset_L", "Toe_offset_L" }
                : new[] { "Ankle_offset_R", "Toe_offset_R" };

            Transform lowest = null;
            foreach (var name in names)
            {
                var node = FindBone(Instance.transform, name);
                if (node == null)
                {
                    continue;
                }
                if (lowest == null || node.position.y < lowest.position.y)
                {
                    lowest = node;
                }
            }
            return lowest;
        }

        /// <summary>
        /// Shows or hides this dancer, following the concert's own switch for which
        /// performers are on stage at this moment.
        /// </summary>
        public void SetVisible(bool shown)
        {
            if (Instance == null || shown == isShown)
            {
                return;
            }

            isShown = shown;
            foreach (var r in Instance.GetComponentsInChildren<Renderer>())
            {
                r.enabled = shown;
            }
        }

        /// <summary>
        /// Lowest foot bone in world space, or NaN when the rig has no foot bones.
        /// The offset ankle and toe bones are the ones that reach the floor.
        /// </summary>
        public float LowestFootY()
        {
            var lowest = float.NaN;
            foreach (var name in new[] { "Ankle_offset_L", "Ankle_offset_R",
                                         "Toe_offset_L", "Toe_offset_R" })
            {
                var node = FindBone(Instance != null ? Instance.transform : null, name);
                if (node == null)
                {
                    continue;
                }

                var y = node.position.y;
                if (float.IsNaN(lowest) || y < lowest)
                {
                    lowest = y;
                }
            }

            return lowest;
        }

        /// <summary>
        /// Direction the body faces, taken from the feet. The sole bones point along
        /// the body's forward axis, so their horizontal direction says which way the
        /// dancer looks without guessing an angle.
        /// </summary>
        public Vector3 FootForward()
        {
            var sum = Vector3.zero;
            var pairs = new[]
            {
                new[] { "Ankle_offset_L", "Toe_offset_L" },
                new[] { "Ankle_offset_R", "Toe_offset_R" },
            };

            foreach (var pair in pairs)
            {
                var heel = FindBone(Instance != null ? Instance.transform : null, pair[0]);
                var toe = FindBone(Instance != null ? Instance.transform : null, pair[1]);
                if (heel == null || toe == null)
                {
                    continue;
                }

                var d = toe.position - heel.position;
                d.y = 0f;
                if (d.sqrMagnitude > 0.000001f)
                {
                    sum += d.normalized;
                }
            }

            return sum.sqrMagnitude > 0.000001f ? sum.normalized : Vector3.forward;
        }

        /// <summary>
        /// Puts the lowest foot exactly on the floor line. The correction is
        /// absolute, so repeated frames cannot accumulate drift, and it lets the
        /// baked clip motion play without carrying the body through the floor.
        /// </summary>
        public void PlantFeet(float floorY)
        {
            if (Instance == null)
            {
                return;
            }

            var footY = LowestFootY();
            if (float.IsNaN(footY))
            {
                return;
            }

            var delta = floorY - footY;
            if (Mathf.Abs(delta) < 0.0005f)
            {
                return;
            }

            var world = Instance.transform.position;
            Instance.transform.position =
                new Vector3(world.x, world.y + delta, world.z);
        }

        /// <summary>
        /// Moves the rendered body to one world point and turns it there. The
        /// wrapper object stays at the origin, so the body's own pose cannot pull
        /// it off the mark.
        /// </summary>
        public void SetWorldPose(Vector3 worldPoint, float yaw)
        {
            if (Instance == null)
            {
                return;
            }

            Instance.transform.position = worldPoint;
            Instance.transform.rotation = Quaternion.Euler(0f, yaw, 0f);
        }

        /// <summary>
        /// Snaps the rendered body onto one floor mark, so a clip that bakes
        /// travel into the skeleton cannot carry the performer off her mark. The
        /// correction is measured from the drawn body, then reapplied every frame,
        /// so it cannot accumulate.
        /// </summary>
        public bool SnapToFloorMark(Vector3 mark, float floorY)
        {
            return SnapToFloor(mark, floorY, true);
        }

        /// <summary>
        /// Snaps the rendered body's height onto the floor. the sideways part
        /// is only done where the mark is the dancer's own place; where the
        /// concert has already placed her, moving her sideways would take her
        /// off the concert's own spot.
        /// </summary>
        public bool SnapToFloor(Vector3 mark, float floorY, bool snapSideways)
        {
            if (Instance == null)
            {
                return false;
            }

            var renderer = Instance.GetComponentInChildren<SkinnedMeshRenderer>();
            if (renderer == null)
            {
                return false;
            }

            if (snapSideways)
            {
                var bounds = renderer.bounds;
                var world = Instance.transform.position;
                var dx = mark.x - bounds.center.x;
                var dz = mark.z - bounds.center.z;
                if (Mathf.Abs(dx) > 0.0005f || Mathf.Abs(dz) > 0.0005f)
                {
                    Instance.transform.position =
                        new Vector3(world.x + dx, world.y, world.z + dz);
                }
            }

            var footY = LowestFootY();
            if (float.IsNaN(footY))
            {
                return true;
            }

            // AIRBORNE JUMP ARC - one guard branch, subsystem-internal. When no
            // jump is latched and no capped descent is running, StepJumpArc
            // returns false after a pure state evaluation and NOTHING below it
            // changed: grounded frames execute the original correction block
            // byte-identically. DANCE_JUMP_ARC=0 skips the branch entirely.
            if (JumpArcConfig.Enabled && StepJumpArc(floorY))
            {
                return true;
            }

            var dy = floorY - footY;
            if (Mathf.Abs(dy) > 0.0005f)
            {
                var height = Instance.transform.position;
                Instance.transform.position =
                    new Vector3(height.x, height.y + dy, height.z);
            }

            return true;
        }

        private static Transform FindBone(Transform root, string name)
        {
            if (root == null)
            {
                return null;
            }

            if (root.name == name)
            {
                return root;
            }

            for (var i = 0; i < root.childCount; i++)
            {
                var found = FindBone(root.GetChild(i), name);
                if (found != null)
                {
                    return found;
                }
            }

            return null;
        }

        /// <summary>Pins this dancer to one spot on the room floor.</summary>
        public void SetSlot(Vector3 worldPoint)
        {
            slotPoint = worldPoint;
            hasSlot = true;
        }

        /// <summary>Holds one playable state for a bound clip.</summary>
        public AnimationState StateFor(string clipName)
        {
            if (Animator == null)
            {
                return null;
            }

            var state = Animator[clipName];
            if (state == null && boundClips.ContainsKey(clipName))
            {
                Animator.AddClip(boundClips[clipName], clipName);
                state = Animator[clipName];
            }
            return state;
        }

        /// <summary>
        /// Filters the sampled pose toward a followable target, joint by joint, and puts
        /// the result back on the bones. The filter state is kept across calls so the
        /// smoothing behaves the same in the player and in the offline meter.
        /// </summary>
        public void FilterPose(IList<KeyValuePair<string, Transform>> orderedNodes,
            float omega, float maxStepDegrees, bool snap)
        {
            if (orderedNodes == null)
            {
                return;
            }

            var maxStep = maxStepDegrees * Mathf.Deg2Rad * FixedStep;
            foreach (var entry in orderedNodes)
            {
                var node = entry.Value;
                if (node == null)
                {
                    continue;
                }

                var target = node.localRotation;
                if (!smoothed.TryGetValue(entry.Key, out var current))
                {
                    smoothed[entry.Key] = target;
                    continue;
                }

                var alpha = 1f - Mathf.Exp(-omega * FixedStep);
                var followed = Quaternion.Slerp(current, target, alpha);
                var angle = Quaternion.Angle(current, followed);
                if (!snap && maxStep > 0f && angle > maxStep)
                {
                    followed = Quaternion.Slerp(current, followed, maxStep / angle);
                }

                smoothed[entry.Key] = followed;
                node.localRotation = followed;
            }
        }

        /// <summary>The fixed step the filter runs on.</summary>
        public const float FixedStep = 1f / 60f;

        /// <summary>
        /// Samples the character at one clip time, wearing the pose from the bound
        /// animation state.
        /// </summary>
        public void SampleState(AnimationState state, float time)
        {
            if (state == null || Animator == null)
            {
                return;
            }

            state.enabled = true;
            state.weight = 1f;
            state.time = time;
            Animator.Sample();
            state.enabled = false;
        }

        /// <summary>
        /// Maps the game clip curve paths onto the live prefab nodes, so a clip that was
        /// decoded against the shipped prefab lands on the right transform.
        /// </summary>
        public bool TryResolveNode(string gamePath, out Transform node)
        {
            return boundNodes.TryGetValue(gamePath, out node);
        }

        private void IndexBoundNodes(Transform root)
        {
            boundNodes.Clear();
            OrderedNodes.Clear();
            Walk(root, "Position");
        }

        private void Walk(Transform node, string accumulated)
        {
            var path = node.parent == null ? node.name : accumulated;
            boundNodes[path] = node;
            OrderedNodes.Add(new KeyValuePair<string, Transform>(path, node));
            for (var i = 0; i < node.childCount; i++)
            {
                Walk(node.GetChild(i), path + "/" + node.GetChild(i).name);
            }
        }

        private static string FindPrefab(AssetBundle bundle)
        {
            foreach (var name in bundle.GetAllAssetNames())
            {
                if (name.EndsWith(".prefab"))
                {
                    return name;
                }
            }
            return null;
        }

        #region Live FK world positions

        /// <summary>Rest position of a bone relative to its parent, sampled once from the loaded prefab.</summary>
        private struct BoneRest
        {
            public Transform node;
            public Vector3 localPos;
        }

        /// <summary>
        /// The character's standing height, measured once from the mesh's own
        /// rest-pose box. the live bounds move as the dancer crouches and
        /// jumps, and framing against them made the camera pump.
        /// </summary>
        public float stature { get; private set; }

        /// <summary>
        /// The live body of the dancer, measured from her own bones. the
        /// skinned mesh's box is the whole animation envelope, so it is as
        /// wide as an outstretched arm and it reaches far past the dancer.
        /// the bones are the body itself, so the camera frames what the
        /// dancer actually occupies.
        /// </summary>
        public void MeasureLiveBody(out Vector3 min, out Vector3 max)
        {
            min = Vector3.zero;
            max = Vector3.zero;
            var found = false;

            foreach (var bone in bodyBones)
            {
                if (bone == null)
                {
                    continue;
                }

                var p = bone.position;
                if (!found)
                {
                    min = p;
                    max = p;
                    found = true;
                }
                else
                {
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }
            }

            if (!found)
            {
                min = Vector3.zero;
                max = Vector3.zero;
            }
        }

        /// <summary>
        /// The dancer's core, measured from her own bones. the core is her
        /// head, shoulders, hips and legs, and it leaves the reaching arms
        /// out.
        ///
        /// the camera frames against this instead of the whole body. a dancer
        /// who twirls throws an outstretched hand out past her own centre, and
        /// a shot that framed the hand zoomed and panned every time she
        /// turned. the core holds still through a turn, so the shot holds
        /// still with it.
        /// </summary>
        public void MeasureCoreBody(out Vector3 min, out Vector3 max)
        {
            min = Vector3.zero;
            max = Vector3.zero;
            var found = false;

            foreach (var bone in coreBones)
            {
                if (bone == null)
                {
                    continue;
                }

                var p = bone.position;
                if (!found)
                {
                    min = p;
                    max = p;
                    found = true;
                }
                else
                {
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }
            }

            if (!found)
            {
                min = Vector3.zero;
                max = Vector3.zero;
            }
        }

        /// <summary>
        /// Where the dancer's own centre is, which is her hip. this is the
        /// point the camera frames the cast by, and it does not move when she
        /// reaches or turns.
        /// </summary>
        public Vector3 CoreCentre
        {
            get
            {
                if (hipBone == null)
                {
                    return WorldSpot;
                }

                return hipBone.position;
            }
        }

        /// <summary>
        /// The bones that bound the dancer's body: the head, the shoulders,
        /// the hands and the feet. the hips are inside the body already.
        /// </summary>
        private Transform[] bodyBones;

        /// <summary>
        /// The bones that bound the dancer's core: her head, shoulders, hips
        /// and legs. the arms are left out on purpose.
        /// </summary>
        private Transform[] coreBones;

        /// <summary>The dancer's hip, which is her own centre.</summary>
        private Transform hipBone;

        private void CacheBodyBones()
        {
            hipBone = FindBoneTransform("Hip");
            coreBones = new[]
            {
                FindBoneTransform("Head"),
                FindBoneTransform("Neck"),
                FindBoneTransform("Shoulder_L"),
                FindBoneTransform("Shoulder_R"),
                FindBoneTransform("Hip"),
                FindBoneTransform("Knee_L"),
                FindBoneTransform("Knee_R"),
                FindBoneTransform("Ankle_L"),
                FindBoneTransform("Ankle_R"),
            };
            bodyBones = new[]
            {
                FindBoneTransform("Head"),
                FindBoneTransform("Neck"),
                FindBoneTransform("Shoulder_L"),
                FindBoneTransform("Shoulder_R"),
                FindBoneTransform("Elbow_L"),
                FindBoneTransform("Elbow_R"),
                FindBoneTransform("Wrist_L"),
                FindBoneTransform("Wrist_R"),
                FindBoneTransform("Hip"),
                FindBoneTransform("Knee_L"),
                FindBoneTransform("Knee_R"),
                FindBoneTransform("Ankle_L"),
                FindBoneTransform("Ankle_R"),
            };
        }

        private void CacheStature()
        {
            CacheBodyBones();

            // the mesh's local box is the whole animation envelope, which is
            // much bigger than the body. the skeleton's own rest pose is the
            // stable measure: the head's rest position above the hip, plus the
            // hip's height above the floor, never changes as the dance plays.
            stature = 0f;

            var hip = FindBoneTransform("Hip");
            if (hip != null)
            {
                var headY = BoneHeightAbove(hip, "Head");
                var hipY = hip.localPosition.y;
                var headAboveHip = headY;
                if (headAboveHip > 0.1f)
                {
                    // the hip's own height is the standing leg length, and the
                    // head sits above it by the length of the torso and neck.
                    // a little is added for the head's own height.
                    stature = hipY + headAboveHip + 0.22f;
                }
            }

            if (stature <= 0.1f)
            {
                var tallest = 0f;
                foreach (var skinned in Instance.GetComponentsInChildren<SkinnedMeshRenderer>())
                {
                    var local = skinned.localBounds.size.y;
                    if (local > 0.01f)
                    {
                        tallest = Mathf.Max(tallest, local);
                    }
                }

                stature = tallest;
            }

            Debug.Log($"[dancelab] STATURE {bodyBundleName}={stature:F3}");
        }

        private Transform FindBoneTransform(string name)
        {
            foreach (var t in Instance.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == name)
                {
                    return t;
                }
            }

            return null;
        }

        private float BoneHeightAbove(Transform root, string name)
        {
            // the head's height above the hip is the sum of the rest offsets
            // along the bone chain, which is the torso's length
            var target = FindBoneTransform(name);
            if (target == null)
            {
                return 0f;
            }

            var total = 0f;
            var node = target;
            while (node != null && node != root)
            {
                total += node.localPosition.y;
                node = node.parent;
            }

            return node == root ? total : 0f;
        }

        private BoneRest? hipRest;
        private BoneRest? thighLRest;
        private BoneRest? kneeLRest;
        private BoneRest? ankleLRest;
        private BoneRest? thighRRest;
        private BoneRest? kneeRRest;
        private BoneRest? ankleRRest;

        private bool legFkReady;

        /// <summary>Caches leg bone rest positions from the loaded prefab so FK can be computed at runtime.</summary>
        public void CacheLegBoneRests()
        {
            if (BindRoot == null || Instance == null)
            {
                legFkReady = false;
                return;
            }

            hipRest = FindBoneRest(BindRoot, "Hip");
            thighLRest = FindBoneRest(BindRoot, "Thigh_L");
            kneeLRest = FindBoneRest(BindRoot, "Knee_L");
            ankleLRest = FindBoneRest(BindRoot, "Ankle_L");
            thighRRest = FindBoneRest(BindRoot, "Thigh_R");
            kneeRRest = FindBoneRest(BindRoot, "Knee_R");
            ankleRRest = FindBoneRest(BindRoot, "Ankle_R");

            legFkReady = hipRest.HasValue && thighLRest.HasValue && kneeLRest.HasValue &&
                         ankleLRest.HasValue && thighRRest.HasValue && kneeRRest.HasValue &&
                         ankleRRest.HasValue;

            if (!legFkReady)
            {
                Debug.LogWarning("[dancelab] leg FK bones not all found on prefab; foot world positions unavailable");
            }
        }

        private static BoneRest? FindBoneRest(Transform root, string name)
        {
            foreach (var t in root.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == name)
                {
                    return new BoneRest { node = t, localPos = t.localPosition };
                }
            }
            return null;
        }

        /// <summary>Left foot world position computed from live leg bone rotations via forward kinematics.</summary>
        public Vector3 LeftFootWorldPos()
        {
            if (!legFkReady || hipRest == null || thighLRest == null || kneeLRest == null || ankleLRest == null || BindRoot == null)
            {
                return Vector3.zero;
            }
            return FkFoot(BindRoot.position, BindRoot.rotation,
                          hipRest.Value.node.rotation, thighLRest.Value.node.rotation,
                          kneeLRest.Value.node.rotation, ankleLRest.Value.node.rotation,
                          hipRest.Value.localPos, thighLRest.Value.localPos,
                          kneeLRest.Value.localPos, ankleLRest.Value.localPos);
        }

        /// <summary>Right foot world position computed from live leg bone rotations via forward kinematics.</summary>
        public Vector3 RightFootWorldPos()
        {
            if (!legFkReady || hipRest == null || thighRRest == null || kneeRRest == null || ankleRRest == null || BindRoot == null)
            {
                return Vector3.zero;
            }
            return FkFoot(BindRoot.position, BindRoot.rotation,
                          hipRest.Value.node.rotation, thighRRest.Value.node.rotation,
                          kneeRRest.Value.node.rotation, ankleRRest.Value.node.rotation,
                          hipRest.Value.localPos, thighRRest.Value.localPos,
                          kneeRRest.Value.localPos, ankleRRest.Value.localPos);
        }

        /// <summary>Hip world position computed from root + hip rest offset rotated by current hip rotation.</summary>
        public Vector3 HipWorldPos()
        {
            if (!legFkReady || hipRest == null || BindRoot == null)
            {
                return Vector3.zero;
            }
            var hipWorld = BindRoot.position + BindRoot.rotation * hipRest.Value.localPos;
            return hipWorld;
        }

        private static Vector3 FkFoot(Vector3 rootPos, Quaternion rootRot,
                                      Quaternion hipRot, Quaternion thighRot, Quaternion kneeRot, Quaternion ankleRot,
                                      Vector3 hipLocal, Vector3 thighLocal, Vector3 kneeLocal, Vector3 ankleLocal)
        {
            var hipWorld = rootPos + rootRot * hipLocal;
            var thighWorld = hipWorld + hipRot * thighLocal;
            var kneeWorld = thighWorld + thighRot * kneeLocal;
            var ankleWorld = kneeWorld + kneeRot * ankleLocal;
            return ankleWorld;
        }

        #endregion
    }
}
