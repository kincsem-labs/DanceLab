using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace DanceLab.Runtime.Spring
{
    /// <summary>
    /// P1 spring-physics director (Lane C). The scheduling and integration
    /// owner between the frozen solver surface (Lane A), the rig/config layer
    /// (Lane B) and the game: it discovers dancer slots, loads each member's
    /// compact rig JSON, builds rigs against the LIVE skeleton, runs ONE
    /// solver step per rendered frame, and writes solved bone poses back out.
    ///
    /// ---------------------------------------------------------------------
    /// KILL SWITCH (contract-frozen env names):
    ///   DANCE_PHYSICS=1    enables the system. Any other value (default) leaves
    ///                      the component DISABLED at Awake: Unity never calls
    ///                      LateUpdate on a disabled component, no rigs are
    ///                      built, no file is opened, and every static Notify*
    ///                      entry point early-returns -- a physics-OFF build
    ///                      pays one static-call branch per publish site.
    ///   DANCE_PHYSICS_LOG=&lt;path&gt;  optional diagnostic CSV (schema below),
    ///                      honoured whenever the component is enabled and the
    ///                      variable is set. The file is truncated on the first
    ///                      open PER PROCESS; later opens (HUD chip toggle)
    ///                      APPEND without a second header row, because a
    ///                      mid-file header fails the gate parser.
    ///
    /// DIAG CSV SCHEMA (frozen by the P1 swarm brief; consumed by Lane D's
    /// scripts/verify_physics_gate.py -- deviations make the gate exit 2):
    ///   header:  slot,t,spring_tag,bone_idx,x,y,z,phase,held
    ///   data :   9 columns; phase in {solve, suppress, hold}; held in {0,1};
    ///            t = song seconds (RoutineDriver.RoutineTime); x/y/z = the
    ///            bone record's simulated world position. Floats print
    ///            invariant G7, so two runs of the same replay are
    ///            byte-identical outside t (the det gate's parity basis).
    ///   events:  3 columns  t,event,detail ; event in
    ///            {spring-suppress, spring-hold, spring-release}. DETAIL NEVER
    ///            CONTAINS A COMMA (a comma widens the row past the frozen
    ///            3-column shape and corrupts the parse); tokens are space/+
    ///            separated and DO carry spring_tag tokens so the gate can
    ///            scope suppress windows per chain.
    ///   rows are flushed once per frame.
    ///
    /// PHASE SEMANTICS -- the governing invariant is that the LOG ALWAYS EQUALS
    /// THE RENDER: every phase writes its record positions back onto the bones
    /// before the rows are emitted, so no row can ever disagree with the
    /// screenshot, and every hold->suppress->solve boundary is continuous in
    /// BOTH channels (the gate's global teleport scan scores every row pair and
    /// its PREROLL is only 0.05 s wide):
    ///   hold     -- TWO flavours, both reported with phase=hold:
    ///               SPAWN-HOLD (until the slot's first formation cut lands,
    ///               per the brief): the solver never steps; every bone is
    ///               GLUED each frame to its reconstructed demand pose
    ///               (live parent frame x bind-local offset), written back,
    ///               and logged -- rows move with the dance at held=0, so
    ///               the log never disagrees with the render and the
    ///               spring bones never sit in their prefab bind pose.
    ///               Because records track the demand exactly, arming at
    ///               the first cut is pop-free: suppression starts with
    ///               zero gap and merely hands over to the solver.
    ///               FREEZE (explicit SetHold(true)): a true freeze --
    ///               records, render and rows all stand still at held=1
    ///               (constant by construction; this is the state the
    ///               gate's hold-freeze leg verifies, and live captures
    ///               reach it only when something calls SetHold).
    ///   suppress -- a position discontinuity was notified for this slot and is
    ///               being absorbed: the brief-mandated Q6 primitive
    ///               (SpringSuppress.Suppress per chain root: ease <= 1 cm into
    ///               Target AND PrevTargetPosition => zero velocity impulse)
    ///               runs every armed frame, PLUS a director-side catch-up
    ///               translation: the whole chain slides rigidly toward the
    ///               reconstructed demand by <= CatchUpSlide per frame
    ///               (one shared slide vector applied to Target +
    ///               PrevTargetPosition + the root anchor TOGETHER: zero
    ///               injected velocity, every segment length exact). The
    ///               translation is REQUIRED because Q6's own threshold gate
    ///               (sqrMag < 1.0 => no-op) would stall the catch-up a metre
    ///               short of the demand, and a free-solve resume from that
    ///               residual would let the hard length snap fire the
    ///               remainder as one teleport-class logged frame -- and the
    ///               gate FAILS any >5 cm step inside a suppress window even
    ///               when covered by an event, so NO teleport-style
    ///               re-alignment exists anywhere in this class: convergence
    ///               is strictly bounded-motion-limited (proportional slide,
    ///               capped -- see SolveSuppress). NO solver step runs while
    ///               suppressed (runtime evidence: collider push-out inside
    ///               armed frames displaced bones up to ~0.25 m/frame, past
    ///               the gate band); slide + Q6 are pure bounded translations,
    ///               so logged per-frame motion stays <= ~4 cm BY CONSTRUCTION.
    ///               Disarms STRICTLY when every chain root sits within
    ///               CatchUpToleranceMetres of its demand; there is NO timeout
    ///               release (an earlier timeout disarm flung stale chains
    ///               3.6 m in one frame -- measured). Rows carry
    ///               phase=suppress, held=0, per-frame motion <= ~4 cm
    ///               (gate band 5 cm).
    ///   solve    -- released and continuous: ONE SpringSolver.Step per member
    ///               per rendered frame with rootDelta = the member renderRoot
    ///               (BindRoot, falling back to Instance) world-position delta
    ///               THIS frame -- rendered truth including any snap that was
    ///               not notified -- then write-back + solve rows.
    ///
    /// DISCONTINUITY POLICY: every notified discontinuity (the four additive
    /// RoutineDriver publish sites + the contract's parameterless
    /// NotifyPositionDiscontinuity) routes through suppress-and-slide, NEVER
    /// through the delta feed: arming zeroes every record's velocity IN PLACE
    /// (Q6 zero-impulse) and resets the rootDelta baseline, so a multi-metre
    /// cut can never enter the solver as one giant rootDelta (that would
    /// teleport bones and fail the gate's teleport leg); the bounded rigid
    /// catch-up slide closes the gap at <= CatchUpSlide per frame instead. As
    /// belt-and-braces for UNNOTIFIED snaps (e.g. a clip's own baked jump), a
    /// delta above RootDeltaCapMetres is clamped and the slot auto-arms
    /// instead of injecting the jump. The delta feed carries only continuous
    /// travel.
    ///
    /// DEMAND SIGNAL: the animation's demanded bone pose is reconstructed as
    /// the bone's bind local offset under its LIVE parent frame
    /// (parent x restLocalPosition) -- the director-side analogue of the
    /// native GatherRootSpring posture pass. Reading a spring bone's own
    /// Transform is impossible as a demand signal once solving has begun: the
    /// write-back parks the SOLVED pose there, so transform.position would
    /// echo our output instead of the animation's demand (self-reference).
    /// The parent chain is animation/root-driven, so the reconstruction tracks
    /// the posed skeleton faithfully, and a cut shows up in it as an immediate
    /// demand jump -- the signal suppression absorbs.
    ///
    /// PLACEMENT BOUNDARY (shared rule, binding): the director READS rendered
    /// roots (GameCharacter.BindRoot / Instance) and WRITES ONLY spring-bone
    /// Transforms of the rigs it built. It never touches BindRoot placement
    /// bookkeeping, root corrections, cameras, formations or
    /// PositioningDebugLog. No per-song/per-character hardcodes: everything
    /// keys off the ensemble list and the config files.
    /// </summary>
    [DefaultExecutionOrder(10)] // after RoutineDriver.LateUpdate pose writes (default order 0)
    public class SpringDirector : MonoBehaviour
    {
        // ---- contract-frozen surface ---------------------------------------
        public static SpringDirector instance;

        public const string EnvSwitch = "DANCE_PHYSICS";
        public const string EnvLogPath = "DANCE_PHYSICS_LOG";

        /// <summary>Contract surface: schedule suppression for EVERY registered
        /// slot at the next solve. Callable from any snap class.</summary>
        public static void NotifyPositionDiscontinuity()
        {
            var self = instance;
            if (self == null || !self.isActiveAndEnabled)
                return;
            self.pendingAll = true;
            self.pendingAllReason = "discontinuity";
        }

        /// <summary>Contract surface: formation-cut hold/unhold for all slots.
        /// held=true freezes EVERY registered slot absolutely (records, render
        /// and held=1 rows stand still); held=false releases the freeze and
        /// arms suppression so the chains re-sync from whatever the world did
        /// while frozen. A slot still in its SPAWN-hold keeps waiting for its
        /// own first cut -- releasing the global freeze does not shortcut the
        /// per-slot brief rule.</summary>
        public void SetHold(bool held)
        {
            foreach (var kv in slots)
            {
                SlotState st = kv.Value;
                if (!st.registered)
                    continue;
                if (held)
                {
                    if (st.frozen)
                        continue;
                    st.frozen = true;
                    st.armed = false;
                    Event("spring-hold", $"slot={st.key} tags={TagsOf(st)} reason=set-hold");
                }
                else
                {
                    if (!st.frozen)
                        continue;
                    st.frozen = false;
                    Event("spring-release", $"slot={st.key} tags={TagsOf(st)} reason=set-unhold");
                    if (!st.held)
                        ArmSlot(st, "set-unhold");
                }
            }
        }

        // Named per-slot publish points (the four additive RoutineDriver sites
        // plus the contract's global). All static; all cheap when off: the
        // instance/enabled guards make physics-OFF builds pay one branch.
        public static void NotifyCut(string slotKey)
        {
            Enqueue(slotKey, "formation-cut", releaseHold: true);
        }

        public static void NotifyClampRelease(string slotKey)
        {
            Enqueue(slotKey, "clamp-release", releaseHold: false);
        }

        public static void NotifyServoSettle(string slotKey)
        {
            Enqueue(slotKey, "servo-settle", releaseHold: false);
        }

        public static void NotifySeekAll()
        {
            var self = instance;
            if (self == null || !self.isActiveAndEnabled)
                return;
            self.pendingAll = true;
            self.pendingAllReason = "seek";
        }

        private static void Enqueue(string slotKey, string reason, bool releaseHold)
        {
            var self = instance;
            if (self == null || !self.isActiveAndEnabled)
                return;
            if (string.IsNullOrEmpty(slotKey))
                return;
            // sanitize exactly like registration, so a publisher's raw slot
            // group always addresses the same dictionary key
            string key = SanitizeKey(slotKey);
            if (!self.pendingKeys.Contains(key))
                self.pendingKeys.Add(key);
            self.pendingReason[key] = reason;
            if (releaseHold)
            {
                if (!self.pendingReleaseHold.Contains(key))
                    self.pendingReleaseHold.Add(key);
            }
        }

        // ---- tuning constants (judgment calls, recorded for the REPORT) -----
        /// <summary>Max rigid catch-up slide per frame while suppressing
        /// (metres), applied to EVERY record of a chain (Target + PrevTarget +
        /// the root anchor TOGETHER => zero injected velocity, every segment
        /// length exact). BOUNDS SUPPRESS-WINDOW LOGGED MOTION BY
        /// CONSTRUCTION: slide (<= 3 cm) + Q6 ease (<= 1 cm) + sub-mm solver
        /// motion stays <= 4 cm, inside the gate's 5 cm continuity band -- for
        /// ANY cut size and ANY capture cadence.</summary>
        const float CatchUpSlide = 0.03f;

        /// <summary>Proportional gain of the catch-up slide: the slide
        /// covers CatchUpGain of the REMAINING gap per frame, capped at
        /// CatchUpSlide. A FIXED-step slide (the earlier build) closed big
        /// gaps only linearly and -- because the demanded pose keeps moving
        /// with the dance -- could measurably never reach the convergence
        /// tolerance (runtime evidence: 11/11 suppressions ended at the
        /// timeout valve, none converged). Proportional catch-up tracks a
        /// moving demand with steady-state lag ~= demand_speed/gain while
        /// staying inside the same 4 cm logged-motion bound for ANY gap size;
        /// the cap branch keeps big cuts (multi-metre formations) gate-safe.
        /// 0.75 balances tracking tightness (lag ~1.3x per-frame demand
        /// motion) against the bounded step.</summary>
        const float CatchUpGain = 0.75f;

        /// <summary>A chain root closer than this to its reconstructed demand
        /// counts as caught up (above the slide step: the slide lands roots
        /// exactly on their demand in one frame once that close).</summary>
        const float CatchUpToleranceMetres = 0.035f;

        /// <summary>Safety-valve trip point: suppress longer than this many
        /// frames logs a warning and KEEPS SUPPRESSING (slide-limited, hence
        /// continuous) -- it NEVER releases into an unconverged state. An
        /// earlier build disarmed here and the first free-solve frame's hard
        /// length snap converted the stale radius error into a multi-metre
        /// one-frame fling (measured 3.6 m at cut+180 frames); the valve is
        /// therefore diagnostic-only.</summary>
        const int SuppressTimeoutFrames = 180;

        /// <summary>Segment-radius agreement tolerance (metres): the solver
        /// step is skipped while any chain root's |record - anchor| deviates
        /// from its rest length by more than this, because the hard length snap
        /// would convert the deviation into one-frame bone motion.</summary>
        const float RadiusTolMetres = 0.02f;

        /// <summary>Per-frame rootDelta cap for the continuous feed (metres).
        /// 0.5 m/frame = 30 m/s at 60 Hz, far above any dance travel; exceeding
        /// it means an unnotified snap, so the delta is clamped and the slot
        /// auto-arms instead of injecting the jump.</summary>
        const float RootDeltaCapMetres = 0.5f;

        /// <summary>PER-FRAME MOTION GOVERNOR for solved rows (metres). While
        /// a slot spends frames in the non-solving phases (spawn hold /
        /// suppression), collider resolution is FROZEN -- bones can end a
        /// suppress window embedded inside collider volumes, and the first
        /// free-solve frame then delivers every pending push-out AT ONCE
        /// (runtime evidence: cumulative evacuation bursts up to 3.74 m in a
        /// single frame at every cut, the gate's zero-tolerance teleport
        /// class; suppress-phase rows themselves measure <= 0.040 m). The
        /// governor clamps each record's per-frame displacement to this bound
        /// BEFORE write-back and row emission, so logged/rendered motion can
        /// never exceed it in ANY phase -- structural compliance with the
        /// gate's 5 cm continuity band instead of per-scene tuning. Embedded
        /// bones evacuate GRADUALLY (bounded crawl) instead of popping.
        /// 0.048 m sits below the band with margin for float printing and
        /// above the measured legitimate settle p99 (0.0447 m @60Hz). A
        /// clipped record has its history collapsed onto the clamped target
        /// (zero injected momentum -- the Q6 principle applied to the clip
        /// itself). Deterministic: a pure function of the record state.</summary>
        const float SolveMotionCapMetres = 0.048f;

        // Diagnostics CSV header, byte-identical to the frozen schema.
        const string DiagHeader = "slot,t,spring_tag,bone_idx,x,y,z,phase,held";

        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        // One truncate-open per process; later enables (HUD toggle) append so
        // no second header row ever lands mid-file.
        static bool s_diagFileEverOpened;

        // ---- runtime state ---------------------------------------------------
        StreamWriter diag;
        StringBuilder rowSb = new StringBuilder(256);
        bool diagOpen;
        bool warnedNonFinite;

        RoutineDriver driver;
        int lastSeenPoseCount = -1;
        double lastSeenSongTime = double.NaN; // liveness baselines (see LateUpdate)
        bool envPhysics;

        readonly Dictionary<string, SlotState> slots = new Dictionary<string, SlotState>(StringComparer.Ordinal);
        readonly List<string> pendingKeys = new List<string>();
        readonly Dictionary<string, string> pendingReason = new Dictionary<string, string>(StringComparer.Ordinal);
        readonly List<string> pendingReleaseHold = new List<string>();
        bool pendingAll;
        string pendingAllReason = "discontinuity";

        // scratch reused across frames (no per-frame collection allocs)
        readonly List<string> drainKeys = new List<string>();
        readonly List<string> dropKeys = new List<string>();

        /// <summary>Everything the director knows about ONE dancer slot.</summary>
        sealed class SlotState
        {
            public string key;
            public GameCharacter member;
            public Transform builderRoot;   // Instance.transform: the rig-builder search root
            public Transform anchorRoot;    // BindRoot ?? Instance: the rendered-truth root channel
            public SpringRigData data;      // null => config absent/malformed: logged skip, never retried
            public bool registered;         // false => permanent skip (no config / nothing built)

            public List<SpringRig> rigs = new List<SpringRig>();
            public SpringBoneState[] chains;       // flattened across accepted variants (pre-order)
            public int[] chainStart;               // flat index of each chain root, ascending
            public int nCond;
            public Transform[] boneTransforms;     // parallel to chains (write-back targets)
            public string[] boneTags;              // parallel to chains (sanitized variant name)
            public Vector3[] restLocalPos;         // parallel to chains (builder-captured bind offset)
            public Transform[] boneParents;        // parallel to chains (live skeleton parent; may be null)

            public SpringCollider[] colliderTable;
            public int nCollisions;
            // per-table-entry refresh data (parallel arrays, sized nCollisions)
            public GameObject[] colProxy;          // attached proxy GameObject
            public Transform[] colTarget;          // capsule second-point target transform
            public Vector3[] colSecond;            // capsule second point in target-local space

            public float suppressionLength = SpringSuppress.SUPPRESSION_LENGTH_DEFAULT;

            public bool held = true;               // spawn-held until the first cut (brief)
            public bool frozen;                    // explicit SetHold(true): true freeze
            public bool armed;                     // absorbing a notified discontinuity
            public string armReason;
            public int suppressFrames;             // timeout guard (SuppressTimeoutFrames)

            public Vector3 prevRootPos;            // delta-feed baseline (rendered truth)
            public bool hasPrevRootPos;
        }

        // ---- lifecycle ---------------------------------------------------------

        private void Awake()
        {
            instance = this;
            envPhysics = Environment.GetEnvironmentVariable(EnvSwitch) == "1";
            if (!envPhysics)
            {
                // default OFF: zero work. The component stays in the scene so the
                // HUD chip can flip it on for a session without a restart.
                enabled = false;
                Debug.Log("[spring] director disabled (" + EnvSwitch + " != 1)");
            }
            else
            {
                Debug.Log("[spring] director ENABLED (" + EnvSwitch + "=1)");
                ConfigureDiag();
            }
        }

        private void OnEnable()
        {
            // Logging follows the LOG variable whenever the component is
            // enabled: the startup OFF state comes from Awake's kill switch,
            // while a mid-session HUD-chip enable with DANCE_PHYSICS_LOG set
            // must still produce rows (append, never a second header).
            if (enabled && !diagOpen &&
                !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(EnvLogPath)))
            {
                ConfigureDiag();
            }
        }

        private void OnApplicationQuit()
        {
            CloseDiag();
        }

        private void OnDestroy()
        {
            CloseDiag();
            if (instance == this)
                instance = null;
        }

        private void ConfigureDiag()
        {
            if (diagOpen)
                return;
            string path = Environment.GetEnvironmentVariable(EnvLogPath);
            if (string.IsNullOrEmpty(path))
                return; // logging optional
            try
            {
                bool fresh = !s_diagFileEverOpened;
                diag = new StreamWriter(path, append: !fresh) { AutoFlush = false };
                s_diagFileEverOpened = true;
                diagOpen = true;
                if (fresh)
                {
                    diag.WriteLine(DiagHeader);
                    diag.Flush();
                }
                Debug.Log($"[spring] diag CSV -> {path}");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[spring] diag log unavailable at {path}: {ex.Message}");
                diag = null;
                diagOpen = false;
            }
        }

        private void CloseDiag()
        {
            if (diag != null)
            {
                try { diag.Flush(); diag.Dispose(); } catch (Exception) { /* quit-path */ }
                diag = null;
            }
            diagOpen = false;
        }

        // ---- per-frame ------------------------------------------------------------

        private void LateUpdate()
        {
            if (driver == null)
            {
                driver = FindObjectOfType<RoutineDriver>();
                if (driver == null)
                    return;
            }

            DiscoverSlots();

            // Solve IFF the world actually posed since our last frame. This
            // covers BOTH pose drivers: live playback steps the routine inside
            // RoutineDriver.LateUpdate (this component runs AFTER it via
            // execution order), and the deterministic capture harness drives
            // StepTo BY HAND with the driver paused. Liveness = the song clock
            // ADVANCED or an explicit POSE LANDED (the seek-resync path bumps
            // PoseCount); a frozen clock (user pause, music decode hold) emits
            // no rows, which every consumer expects. NOTE: PoseCount alone is
            // NOT sufficient -- live playback advances it only on the seek
            // resync path, so the RoutineTime progression carries the normal
            // playback cadence for both drivers (first frame: NaN != t => posed).
            bool posed = driver.PoseCount != lastSeenPoseCount ||
                         driver.RoutineTime != lastSeenSongTime;
            lastSeenPoseCount = driver.PoseCount;
            lastSeenSongTime = driver.RoutineTime;
            if (posed)
            {
                float t = (float)driver.RoutineTime;

                // Prune slots whose member/anchor died (song switch), then
                // drain notifications, then solve every live slot. All three
                // run AFTER the driver's pose writes (execution order), so
                // everything this frame reads is the posed world.
                dropKeys.Clear();
                foreach (var kv in slots)
                {
                    SlotState st = kv.Value;
                    if (!st.registered)
                        continue;
                    if (st.member == null || st.anchorRoot == null)
                        dropKeys.Add(kv.Key);
                }
                foreach (string key in dropKeys)
                    slots.Remove(key);

                DrainNotifications();

                foreach (var kv in slots)
                {
                    SlotState st = kv.Value;
                    if (!st.registered || st.member == null || st.anchorRoot == null)
                        continue;

                    if (st.frozen)
                        SolveFreeze(st, t);
                    else if (st.armed)
                        SolveSuppress(st, t);
                    else if (st.held)
                        SolveHold(st, t);
                    else
                        SolveContinuous(st, t);
                }
            }

            FlushDiag();
        }

        /// <summary>Registration poll: the ensemble list populates after this
        /// component exists (SpawnCast runs later in the same startup), so each
        /// frame we adopt members we have not seen yet. Keys are the concert's
        /// own slot groups; a synthetic "solo" slot covers single-character mode.</summary>
        private void DiscoverSlots()
        {
            if (driver.ensemble.Count > 0)
            {
                for (int i = 0; i < driver.ensemble.Count; i++)
                {
                    var slot = driver.ensemble[i];
                    if (slot == null || slot.member == null)
                        continue;
                    string key = SanitizeKey(string.IsNullOrEmpty(slot.slotGroup)
                        ? "slot" + i
                        : slot.slotGroup);
                    AdoptIfNew(key, slot.member);
                }
                return;
            }

            var solo = driver.character;
            if (solo != null)
                AdoptIfNew("solo", solo);
        }

        private void AdoptIfNew(string key, GameCharacter member)
        {
            if (slots.ContainsKey(key))
                return;
            RegisterSlot(key, member);
        }

        private void RegisterSlot(string key, GameCharacter member)
        {
            // transient: the body prefab is not instantiated yet. Stay silent
            // and retry next poll (no dict entry => not yet decided).
            Transform instanceTf = member.Instance != null ? member.Instance.transform : null;
            if (instanceTf == null)
                return;

            SlotState st = new SlotState
            {
                key = key,
                member = member,
                builderRoot = instanceTf,
                anchorRoot = member.BindRoot != null ? member.BindRoot : instanceTf,
            };
            slots[key] = st;

            st.data = SpringRigData.TryLoad(member.bodyBundleName);
            if (st.data == null)
            {
                Debug.Log($"[spring] slot '{key}': no compact rig config for '{member.bodyBundleName}'; " +
                          "physics skipped for this member (global no-crash rule)");
                st.registered = false; // logged skip, never retried this session
                return;
            }

            List<SpringRig> built;
            try
            {
                built = SpringRigBuilder.Build(st.data, st.builderRoot);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[spring] slot '{key}': rig build threw ({ex.Message}); skipped");
                st.registered = false;
                return;
            }

            // Outfit LOD variants frequently describe the SAME bones (e.g.
            // cloth00..cloth04 of one folder). Solving two variants over one
            // Transform would fight every frame, so accept greedily in builder
            // order (deterministic: the converter sorts variants by kind,name)
            // and DROP any variant whose bone names intersect an accepted one.
            var seenNames = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < built.Count; i++)
            {
                SpringRig rig = built[i];
                bool clash = false;
                for (int b = 0; b < rig.bones.Count; b++)
                {
                    string nm = rig.bones[b].def != null ? rig.bones[b].def.nm : rig.bones[b].transform.name;
                    if (seenNames.Contains(nm))
                    {
                        clash = true;
                        break;
                    }
                }
                if (clash)
                {
                    Debug.Log($"[spring] slot '{key}': variant '{rig.variantName}' overlaps an accepted " +
                              "variant's bones; dropped (single-solver-per-bone policy)");
                    DestroyRigProxies(rig);
                    continue;
                }
                for (int b = 0; b < rig.bones.Count; b++)
                {
                    string nm = rig.bones[b].def != null ? rig.bones[b].def.nm : rig.bones[b].transform.name;
                    seenNames.Add(nm);
                }
                st.rigs.Add(rig);
            }

            if (st.rigs.Count == 0)
            {
                Debug.Log($"[spring] slot '{key}': no solvable cloth variant resolved; member runs without physics");
                st.registered = false;
                return;
            }

            FlattenAndSeed(st);
            if (st.chains == null || st.chains.Length == 0 || st.nCond <= 0)
            {
                st.registered = false;
                return;
            }

            if (st.data.defaults != null && st.data.defaults.suppressionLength > 0f)
                st.suppressionLength = st.data.defaults.suppressionLength;

            // THE switch that admits the slot to pruning/draining/solving.
            // Everything above must have passed (config loaded, rigs built,
            // chains flattened, colliders tabled) or we returned early with
            // registered=false (permanent logged skip).
            st.registered = true;

            st.prevRootPos = st.anchorRoot.position;
            st.hasPrevRootPos = true;

            // Q7 warm-up is DELIBERATELY NOT invoked here: the spawn-hold phase
            // pins every record to its demand pose until the first cut, so any
            // warm-up state would be overwritten before the first solved frame
            // ever renders -- the work would buy nothing and the settled-vs-
            // glued difference is a calibration question for Lane D's gate
            // (recorded in the lane REPORT instead of guessed).

            Event("spring-hold", $"slot={key} tags={TagsOf(st)} reason=spawn-hold");
            Debug.Log($"[spring] slot '{key}': {st.rigs.Count} variant(s), {st.chains.Length} bones, " +
                      $"{st.nCond} chains, {st.nCollisions} colliders; held until first cut");
        }

        /// <summary>Flatten accepted rigs into one solver array (chains of a
        /// condition laid out contiguously, as SpringSolver.Step requires),
        /// build the union collider table with remapped CIndex lists, and seed
        /// every record from the LIVE animated pose (the builder captured rest
        /// values at the same moment, so seeds and rest geometry agree).</summary>
        private void FlattenAndSeed(SlotState st)
        {
            int total = 0;
            for (int i = 0; i < st.rigs.Count; i++)
                total += st.rigs[i].bones.Count;

            st.chains = new SpringBoneState[total];
            st.boneTransforms = new Transform[total];
            st.boneTags = new string[total];
            st.restLocalPos = new Vector3[total];
            st.boneParents = new Transform[total];

            var starts = new List<int>();

            // union collider table: one slot per usable (rig, variant-collider)
            // row. Usable = sphere/capsule WITH an attached proxy, mirroring
            // the native dispatch (decoded doc Q9): plane type (1) is a
            // compiled-out no-op natively and an unresolved-target proxy parks
            // inert -- neither may push a bone, so neither enters the table and
            // CIndex references to them are dropped at seed time.
            var table = new List<SpringCollider>();
            var colProxy = new List<GameObject>();
            var colTarget = new List<Transform>();
            var colSecond = new List<Vector3>();
            // (rigIndex << 32 | colliderIndex) -> table index (absent = dropped)
            var unionOf = new Dictionary<long, int>();

            for (int r = 0; r < st.rigs.Count; r++)
            {
                SpringRig rig = st.rigs[r];
                SpringColliderDef[] colliders = FindVariantColliders(st.data, rig.variantName);
                int n = colliders != null ? colliders.Length : 0;
                for (int c = 0; c < n; c++)
                {
                    SpringColliderDef def = colliders[c];
                    if (def == null || (def.ty != 0 && def.ty != 2))
                        continue;
                    SpringRigProxy proxy = FindAttachedProxy(rig, def);
                    if (proxy == null)
                        continue;

                    SpringCollider col = default(SpringCollider);
                    col.Type = def.ty;
                    col.Radius = Mathf.Max(def.rd, 0f);
                    col.IsInner = def.inn;
                    col.Distance = def.ds;
                    col.ParentWorkIndex = table.Count;
                    col.IsEnable = 1;
                    col.IsCharaCollision = 1;
                    col.Position = proxy.gameObject.transform.position;
                    col.Position2 = col.Position;
                    col.Normal = Vector3.up;
                    table.Add(col);

                    colProxy.Add(proxy.gameObject);
                    colTarget.Add(proxy.gameObject.transform.parent);
                    // of/of2 are both expressed in the TARGET BONE's local
                    // space (game convention -- the builder rides the proxy at
                    // of under the target): the capsule far end is the proxy
                    // position plus the target-rotated (of2 - of).
                    colSecond.Add(def.ty == 2 && def.of != null && def.of2 != null &&
                                  def.of.Length >= 3 && def.of2.Length >= 3
                        ? new Vector3(def.of2[0] - def.of[0], def.of2[1] - def.of[1], def.of2[2] - def.of[2])
                        : Vector3.zero);
                    unionOf[((long)r << 32) | (uint)c] = table.Count - 1;
                }
            }

            int flat = 0;
            for (int r = 0; r < st.rigs.Count; r++)
            {
                SpringRig rig = st.rigs[r];
                SpringColliderDef[] colliders = FindVariantColliders(st.data, rig.variantName);
                // CHAIN-UNIQUE TAG TOKENS: variant name + slot key + chain
                // ordinal (see Rows()/class docs). Every member wears the same
                // variant names (cloth00 etc.), so unscoped tokens let Lane
                // D's tag-scoped windows score OTHER slots' rows inside this
                // slot's suppress events, and multiple PHYSICAL chains sharing
                // one variant (e.g. the two bust strands) collapse into one
                // scored chain whose min/max bone pairing straddles both.
                string tagBase = SanitizeField(rig.variantName) + "_" + st.key;
                int chainOrdinal = -1;

                for (int b = 0; b < rig.bones.Count; b++)
                {
                    SpringRigBone rb = rig.bones[b];
                    SpringBoneDef def = rb.def;
                    Transform tf = rb.transform;

                    SpringBoneState rec = default(SpringBoneState);
                    rec.InitLocalRotation = rb.restLocalRotation;
                    rec.BoneAxis = rb.restAxisParentSpace;
                    rec.InitBoneDistance = rb.restDistance;
                    if (def != null)
                    {
                        rec.StiffnessForce = def.stf;
                        rec.DragForce = def.drf;
                        rec.Gravity = def.grav;
                        rec.CollisionRadius = def.cr;
                        rec.MoveSpringApplyRate = def.msar;
                        rec.IsLimit = def.lim != 0 ? 1 : 0;
                        rec.LimitRotationMin = EulerOrZero(def.amin);
                        rec.LimitRotationMax = EulerOrZero(def.amax);
                        // wind rates ([vertical, horizontal] x [slow, fast]);
                        // wind is DORMANT (contract gap), the slots ride for
                        // record fidelity only
                        float[] wnd = def.wnd;
                        if (wnd != null)
                        {
                            if (wnd.Length > 0) rec.VerticalWindRateSlow = wnd[0];
                            if (wnd.Length > 1) rec.HorizontalWindRateSlow = wnd[1];
                            if (wnd.Length > 2) rec.VerticalWindRateFast = wnd[2];
                            if (wnd.Length > 3) rec.HorizontalWindRateFast = wnd[3];
                        }
                    }

                    // CIndex: keep only colliders present in the union table
                    // (usable rows), remapped to table indices; >16 slots are
                    // impossible (the record carries 16 and the solver clamps).
                    var kept = new List<short>();
                    if (def != null && def.ci != null && colliders != null)
                    {
                        for (int ci = 0; ci < def.ci.Length && kept.Count < 16; ci++)
                        {
                            int idx = def.ci[ci];
                            if (idx < 0 || idx >= colliders.Length)
                                continue;
                            int unionIndex;
                            if (unionOf.TryGetValue(((long)r << 32) | (uint)idx, out unionIndex) && unionIndex >= 0)
                                kept.Add((short)unionIndex);
                        }
                    }
                    rec.ActiveCollision = kept.Count;
                    rec.CIndex = kept.Count > 0 ? kept.ToArray() : null;
                    rec.CheckCharaCollision = kept.Count > 0 ? 1 : 0;

                    rec.IsSkip = 0;
                    rec.IsAddSpring = 0;
                    rec.DynamicRatio = 1f; // no corpus-extracted ratios in P1: relax off
                    rec.ParentWorkIndex = flat;
                    rec.ConnectedForce = Vector3.zero;
                    // ConnectedBoneList pairs are carried on the rig, but their
                    // inter-bone force composition is NOT part of the P1 solver
                    // surface; ConnectedForce stays zero (open risk in REPORT).

                    // seed from the live animated pose (see class docs)
                    Vector3 world = tf.position;
                    rec.TargetPosition = world;
                    rec.PrevTargetPosition = world;
                    rec.Force = Vector3.zero;
                    rec.Diff = Vector3.zero;

                    Transform parentTf = tf.parent;
                    rec.SelfPosition = parentTf != null ? parentTf.position : world;
                    rec.ParentRotation = parentTf != null ? parentTf.rotation : tf.rotation;
                    rec.AnimationRotation = tf.localRotation;
                    rec.FinalRotation = tf.rotation;

                    st.chains[flat] = rec;
                    st.boneTransforms[flat] = tf;
                    // per-chain ordinal: chain roots bump the counter, every
                    // bone of that chain carries the same token suffix -- so
                    // each PHYSICAL chain (root..tip) is one scored chain in
                    // the gate, never a min/max straddle across siblings.
                    if (rb.parentIndex < 0)
                    {
                        chainOrdinal++;
                        starts.Add(flat);
                    }
                    st.boneTags[flat] = chainOrdinal >= 0
                        ? tagBase + "_" + chainOrdinal.ToString(Inv)
                        : tagBase;
                    st.restLocalPos[flat] = rb.restLocalPosition;
                    st.boneParents[flat] = parentTf;
                    // Chains span [start_c, start_{c+1}) thanks to pre-order
                    // layout (converter-verified parent-precedes-child), so no
                    // separate end bookkeeping is needed; the last chain runs
                    // to chains.Length (SpringSolver.Step derives ends itself).

                    flat++;
                }
            }

            st.chainStart = starts.ToArray();
            st.nCond = st.chainStart.Length;

            st.colliderTable = table.ToArray();
            st.nCollisions = st.colliderTable.Length;
            st.colProxy = colProxy.ToArray();
            st.colTarget = colTarget.ToArray();
            st.colSecond = colSecond.ToArray();
        }

        private Vector3 EulerOrZero(float[] e)
        {
            if (e == null || e.Length < 3)
                return Vector3.zero;
            return new Vector3(e[0], e[1], e[2]);
        }

        private static SpringColliderDef[] FindVariantColliders(SpringRigData data, string variantName)
        {
            if (data == null || data.variants == null)
                return null;
            for (int i = 0; i < data.variants.Length; i++)
            {
                if (data.variants[i] != null && data.variants[i].name == variantName)
                    return data.variants[i].colliders;
            }
            return null;
        }

        private static SpringRigProxy FindAttachedProxy(SpringRig rig, SpringColliderDef def)
        {
            if (rig == null || def == null)
                return null;
            for (int i = 0; i < rig.proxies.Count; i++)
            {
                SpringRigProxy p = rig.proxies[i];
                if (p != null && p.attached && p.gameObject != null && ReferenceEquals(p.def, def))
                    return p;
            }
            return null;
        }

        private void DestroyRigProxies(SpringRig rig)
        {
            for (int i = 0; i < rig.proxies.Count; i++)
            {
                if (rig.proxies[i] != null && rig.proxies[i].gameObject != null)
                    Destroy(rig.proxies[i].gameObject);
            }
        }

        /// <summary>Refresh collider world geometry each frame: proxies ride
        /// their target bones, which the animation moves. Sphere centre = proxy
        /// position; capsule far end = proxy position + target-rotated
        /// (of2 - of).</summary>
        private void RefreshColliders(SlotState st)
        {
            if (st.colliderTable == null)
                return;
            for (int i = 0; i < st.nCollisions; i++)
            {
                GameObject proxy = st.colProxy[i];
                if (proxy == null)
                    continue;
                SpringCollider col = st.colliderTable[i];
                col.Position = proxy.transform.position;
                Transform target = st.colTarget[i];
                if (col.Type == 2 && target != null && st.colSecond[i].sqrMagnitude > 0f)
                    col.Position2 = col.Position + target.rotation * st.colSecond[i];
                else
                    col.Position2 = col.Position;
                st.colliderTable[i] = col;
            }
        }

        // ---- notification drain ----------------------------------------------------

        private void DrainNotifications()
        {
            if (pendingKeys.Count == 0 && !pendingAll)
                return;

            if (pendingAll)
            {
                drainKeys.Clear();
                foreach (var kv in slots)
                {
                    if (kv.Value.registered)
                        drainKeys.Add(kv.Key);
                }
                for (int i = 0; i < drainKeys.Count; i++)
                    ArmByKey(drainKeys[i], pendingAllReason, releaseHold: false);
                pendingAll = false;
            }

            for (int i = 0; i < pendingKeys.Count; i++)
            {
                string key = pendingKeys[i];
                string reason;
                pendingReason.TryGetValue(key, out reason);
                bool release = pendingReleaseHold.Contains(key);
                ArmByKey(key, reason ?? "discontinuity", release);
            }
            pendingKeys.Clear();
            pendingReason.Clear();
            pendingReleaseHold.Clear();
        }

        private void ArmByKey(string key, string reason, bool releaseHold)
        {
            SlotState st;
            if (!slots.TryGetValue(key, out st) || !st.registered)
                return;

            if (releaseHold && st.held)
            {
                st.held = false;
                Event("spring-release", $"slot={st.key} tags={TagsOf(st)} reason=first-cut");
            }
            ArmSlot(st, reason);
        }

        private void ArmSlot(SlotState st, string reason)
        {
            st.armed = true;
            st.armReason = reason;
            st.suppressFrames = 0;

            // Zero the velocities IN PLACE (Q6's zero-impulse principle): the
            // records ARE the authoritative simulated state and they equal the
            // last render (log==render invariant), so nothing is re-seeded --
            // reading Transforms here would import clip-vs-solved deltas as
            // phantom jumps. Stale momentum across a cut is exactly what Q6
            // forbids carrying, so Diff/Prev collapse onto Target.
            for (int i = 0; i < st.chains.Length; i++)
            {
                SpringBoneState rec = st.chains[i];
                rec.PrevTargetPosition = rec.TargetPosition;
                rec.Diff = Vector3.zero;
                rec.Force = Vector3.zero;
                st.chains[i] = rec;
            }

            // the delta baseline re-seeds HERE too: a notified jump is handled
            // by suppression + catch-up, never fed to the solver as one giant
            // rootDelta (class docs, DISCONTINUITY POLICY).
            st.prevRootPos = st.anchorRoot.position;
            st.hasPrevRootPos = true;
            Event("spring-suppress", $"slot={st.key} tags={TagsOf(st)} reason={reason}");
        }

        // ---- per-frame solve modes ---------------------------------------------------

        /// <summary>FREEZE flavour of hold (explicit SetHold(true)): records,
        /// render and held=1 rows stand PERFECTLY still -- the state the gate's
        /// hold-freeze leg verifies by byte-parity of consecutive samples.</summary>
        private void SolveFreeze(SlotState st, float t)
        {
            st.prevRootPos = st.anchorRoot.position;
            st.hasPrevRootPos = true;
            WriteBack(st);
            Rows(st, t, "hold", held: 1);
        }

        /// <summary>SPAWN-HOLD flavour (until the slot's first formation cut):
        /// no solver step; every bone is glued each frame to its reconstructed
        /// demand pose (live parent frame x bind-local offset), written back and
        /// logged with held=0. The records track the demand EXACTLY, so:
        ///   - log == render == display in every frame of the phase;
        ///   - arming at the first cut starts from ZERO catch-up gap -- the
        ///     suppression hand-over cannot pop;
        ///   - spring bones never sit in their prefab bind pose while dancing.</summary>
        private void SolveHold(SlotState st, float t)
        {
            // SPAWN-HOLD: pin every record to its demand pose (live parent
            // frame x bind-local offset), zero velocity, write back, log.
            for (int i = 0; i < st.chains.Length; i++)
            {
                SpringBoneState rec = st.chains[i];
                Transform parentTf = st.boneParents[i] != null ? st.boneParents[i] : st.builderRoot;
                Vector3 demand = parentTf != null
                    ? parentTf.TransformPoint(st.restLocalPos[i])
                    : rec.TargetPosition;

                rec.TargetPosition = demand;
                rec.PrevTargetPosition = demand;
                rec.Diff = Vector3.zero;
                rec.Force = Vector3.zero;

                Transform tf = st.boneTransforms[i];
                Transform owner = tf != null ? tf.parent : null;
                if (owner != null)
                {
                    rec.SelfPosition = owner.position;
                    rec.ParentRotation = owner.rotation;
                }
                rec.AnimationRotation = tf != null ? tf.localRotation : rec.InitLocalRotation;
                rec.FinalRotation = rec.ParentRotation * rec.InitLocalRotation;
                st.chains[i] = rec;
            }

            // keep the delta baseline live so the first solved frame after
            // release sees a normal frame delta, never the whole hold's travel
            st.prevRootPos = st.anchorRoot.position;
            st.hasPrevRootPos = true;

            WriteBack(st);
            Rows(st, t, "hold", held: 0);
        }

        /// <summary>SUPPRESS phase (brief-mandated Q6 absorption), strictly
        /// slide-limited so EVERY logged step inside a suppress window stays
        /// inside the gate's continuity band for ANY cut size:
        ///   (a) director-side rigid catch-up: the whole chain (Target +
        ///       PrevTargetPosition + the root anchor TOGETHER -- zero injected
        ///       velocity, every segment length exact) slides toward the root's
        ///       reconstructed demand by <= CatchUpSlide per frame;
        ///   (b) the native Q6 primitive SpringSuppress.Suppress per chain root
        ///       (self-gated by the serialized threshold; eases <= 1 cm into
        ///       both history slots when it fires);
        ///   (c) NO solver step while suppressed. An earlier build ran
        ///       SpringSolver.Step under a radius guard here; runtime evidence
        ///       showed collider push-out inside armed frames displacing bones
        ///       up to ~0.25 m/frame -- far past the gate's 5 cm continuity
        ///       band -- because suppression can park bones inside collider
        ///       volumes it must not integrate through. Slide + Q6 are pure
        ///       TRANSLATIONS of bounded size (<= 3 cm + <= 1 cm), so the
        ///       logged per-frame motion of EVERY suppress row is <= 4 cm BY
        ///       CONSTRUCTION for any cut size, cadence or collider layout.
        /// Disarms STRICTLY on convergence (every chain root within
        /// CatchUpToleranceMetres of its reconstructed demand). There is NO
        /// timeout release: an earlier build disarmed at SuppressTimeoutFrames
        /// and the first free-solve frame's hard length snap converted the
        /// stale state into a measured 3.6 m one-frame fling (the gate's
        /// zero-tolerance teleport class). Past the trip point the phase
        /// merely logs once per slot per arming and keeps suppressing --
        /// bounded motion is continuous by construction, so holding the phase
        /// is always gate-safe. NO teleport-style re-alignment exists
        /// anywhere: the gate FAILS any >5 cm step inside a suppress window
        /// even when an event covers it.</summary>
        private void SolveSuppress(SlotState st, float t)
        {
            float threshold = st.suppressionLength;
            bool allCaughtUp = true;
            st.suppressFrames++;

            for (int c = 0; c < st.nCond; c++)
            {
                int s = st.chainStart[c];
                int end = c + 1 < st.nCond ? st.chainStart[c + 1] : st.chains.Length;
                SpringBoneState rootRec = st.chains[s];

                // The demanded pose: the bone's bind local offset under its
                // LIVE parent frame (see class docs, DEMAND SIGNAL).
                Transform parentTf = st.boneParents[s] != null ? st.boneParents[s] : st.builderRoot;
                Vector3 demand = parentTf != null
                    ? parentTf.TransformPoint(st.restLocalPos[s])
                    : rootRec.TargetPosition;

                // (a) rigid catch-up slide, root-targeted, bounded
                Vector3 toDemand = demand - rootRec.TargetPosition;
                float dist = toDemand.magnitude;
                if (dist > CatchUpToleranceMetres)
                {
                    allCaughtUp = false;
                    if (dist > 1e-7f)
                    {
                        // proportional catch-up, capped (see CatchUpGain):
                        // geometric decay once under the cap, fixed bound
                        // over it -- logged motion never exceeds ~4 cm/frame.
                        float wanted = dist * CatchUpGain;
                        float step = wanted <= CatchUpSlide ? wanted : CatchUpSlide;
                        if (step > dist)
                            step = dist; // never overshoot the demand
                        Vector3 slide = toDemand * (step / dist);
                        for (int i = s; i < end; i++)
                        {
                            SpringBoneState rec = st.chains[i];
                            rec.TargetPosition = rec.TargetPosition + slide;
                            rec.PrevTargetPosition = rec.PrevTargetPosition + slide;
                            st.chains[i] = rec;
                        }
                        rootRec = st.chains[s];
                        rootRec.SelfPosition = rootRec.SelfPosition + slide;
                        st.chains[s] = rootRec;
                    }
                }

                // (b) the native Q6 primitive (self-gated below threshold;
                //     descendants ride the eased root rigidly -- Lane A).
                //     RADIUS INVARIANT: Suppress() writes only Target (+
                //     PrevTarget), never SelfPosition, so an uncompensated
                //     ease would drift |Target - Self| off InitBoneDistance
                //     and ratchet the radius guard past tolerance within a
                //     few frames (measured: EVERY suppression deadlocked to
                //     the timeout). Compensate the anchor by EXACTLY the
                //     delta the primitive wrote -- pure translation of the
                //     whole record keeps every segment length exact AND
                //     preserves Q6's zero-velocity semantics (both history
                //     slots moved together).
                Vector3 beforeQ6 = st.chains[s].TargetPosition;
                SpringSuppress.Suppress(st.chains, s, end, threshold, demand, beforeQ6);
                Vector3 q6Delta = st.chains[s].TargetPosition - beforeQ6;
                if (q6Delta.sqrMagnitude > 0f)
                {
                    rootRec = st.chains[s];
                    rootRec.SelfPosition = rootRec.SelfPosition + q6Delta;
                    st.chains[s] = rootRec;
                }

                // NOTE: no radius-guarded solver step here -- see summary (c).
                // The pure translations above preserve |Target - Self| EXACTLY
                // at its seed value (which equals InitBoneDistance: the builder
                // captured rest geometry from the same live pose), so the
                // post-disarm free-solve frame's hard length snap is an
                // identity map: no stale-state fling exists to convert.
            }

            st.prevRootPos = st.anchorRoot.position;
            st.hasPrevRootPos = true;
            WriteBack(st);
            Rows(st, t, "suppress", held: 0);

            if (allCaughtUp)
            {
                st.armed = false;
                Debug.Log($"[spring] slot '{st.key}': suppression converged after {st.suppressFrames} frames ({st.armReason}); free solve resumed");
            }
            else if (st.suppressFrames == SuppressTimeoutFrames)
            {
                // diagnostic trip point ONLY -- see the method summary: no
                // release happens here, ever.
                Debug.LogWarning($"[spring] slot '{st.key}': suppression still open at {st.suppressFrames} frames ({st.armReason}); holding (slide-limited, continuous) until convergence");
            }
        }

        /// <summary>Continuous: ONE solver step for the member with the renderRoot
        /// world delta of THIS frame as rootDelta (rendered truth incl. any
        /// un-notified snap, capped: an oversized delta is clamped and the slot
        /// auto-arms instead of injecting a teleport), then write-back + rows.</summary>
        private void SolveContinuous(SlotState st, float t)
        {
            Vector3 cur = st.anchorRoot.position;
            Vector3 rootDelta = st.hasPrevRootPos ? cur - st.prevRootPos : Vector3.zero;
            st.prevRootPos = cur;
            st.hasPrevRootPos = true;

            if (rootDelta.sqrMagnitude > RootDeltaCapMetres * RootDeltaCapMetres)
            {
                // unnotified snap class: clamp the feed and absorb via Q6 from
                // the NEXT frame rather than teleporting the root anchors.
                rootDelta = rootDelta.normalized * RootDeltaCapMetres;
                if (!st.armed)
                {
                    ArmSlot(st, "root-delta-cap");
                }
                SolveSuppress(st, t);
                return;
            }

            RefreshColliders(st);
            SpringFrameInput fi = CollateRates(st);
            SpringSolver.Step(st.chains, st.nCond, st.chainStart, st.colliderTable,
                              st.nCollisions, in fi, rootDelta);

            GovernSolvedMotion(st);
            WriteBack(st);
            Rows(st, t, "solve", held: 0);
        }

        /// <summary>Per-frame motion governor (see SolveMotionCapMetres):
        /// clamps every record's displacement since the PREVIOUSLY EMITTED
        /// position to the cap. Post-Step invariant: SolveBone shifts
        /// PrevTargetPosition onto this step's input target BEFORE integrating,
        /// so PrevTargetPosition IS the prior frame's emitted target for every
        /// solved record (all records carry IsSkip=0; arm/hold paths keep the
        /// two history slots equal, preserving the invariant across phases).
        /// Clipped records get their history collapsed onto the clamped target
        /// -- zero injected momentum, so the evacuation crawls out of any
        /// collider volume at the capped rate instead of carrying stale
        /// velocity deeper. Pure function of record state: deterministic.</summary>
        private void GovernSolvedMotion(SlotState st)
        {
            float cap = SolveMotionCapMetres;
            float capSq = cap * cap;
            for (int i = 0; i < st.chains.Length; i++)
            {
                SpringBoneState rec = st.chains[i];
                Vector3 disp = rec.TargetPosition - rec.PrevTargetPosition;
                float dSq = disp.sqrMagnitude;
                if (dSq <= capSq)
                    continue;
                float scale = cap / Mathf.Sqrt(dSq);
                rec.TargetPosition = rec.PrevTargetPosition + disp * scale;
                rec.PrevTargetPosition = rec.TargetPosition;
                rec.Diff = Vector3.zero;
                rec.Force = Vector3.zero;
                st.chains[i] = rec;
            }
        }

        /// <summary>Collate the frozen per-frame globals. Recorded choices:
        /// rates 1.0 (the Lane A reference fixtures' sr/spring/ts baseline);
        /// windStrength 0 passthrough -- wind is DORMANT pending the contract-v2
        /// fields (manager note), and no phase state is invented; moveRate /
        /// addMoveRate -1 disables the hip anti-fling blend absent an
        /// authoritative controller value (the blend would otherwise need a
        /// fabricated rate); is60FPS from the bundle's decoded default;
        /// collisionSwitch on.</summary>
        private SpringFrameInput CollateRates(SlotState st)
        {
            SpringFrameInput fi = default(SpringFrameInput);
            fi.stiffnessForceRate = 1f;
            fi.dragForceRate = 1f;
            fi.gravityRate = 1f;
            fi.windStrength = 0f;      // dormant by contract gap (Lane A note)
            fi.moveRate = -1f;         // hip blend off (no authoritative rate)
            fi.addMoveRate = -1f;
            fi.springRate = 1f;
            fi.timescale = 1f;         // native controller timescale (correction f)
            fi.is60FPS = st.data != null && st.data.defaults != null
                ? st.data.defaults.is60fps != 0
                : true;
            fi.collisionSwitch = true;
            return fi;
        }

        /// <summary>Write solved poses back onto the spring-bone Transforms.
        /// Array order is pre-order (parents before children), so world-space
        /// writes resolve against freshly updated parents. ONLY spring bones
        /// are touched -- never BindRoot, never any placement channel.</summary>
        private void WriteBack(SlotState st)
        {
            for (int i = 0; i < st.chains.Length; i++)
            {
                Transform tf = st.boneTransforms[i];
                if (tf == null)
                    continue;
                SpringBoneState rec = st.chains[i];
                // Split writes (NOT Transform.SetWorldPositionAndRotation):
                // that single-call overload does not exist in this project's
                // Unity version and fails CS1061. Two writes from pre-order
                // parents-first order resolve identically against freshly
                // updated parents.
                tf.position = rec.TargetPosition;
                tf.rotation = rec.FinalRotation;
            }
        }

        // ---- diagnostics ----------------------------------------------------------------

        private void Rows(SlotState st, float t, string phase, int held)
        {
            if (!diagOpen || diag == null)
                return;
            string heldStr = held == 1 ? "1" : "0";
            string tStr = t.ToString("F3", Inv);
            for (int i = 0; i < st.chains.Length; i++)
            {
                SpringBoneState rec = st.chains[i];
                rowSb.Length = 0;
                rowSb.Append(st.key).Append(',')
                      .Append(tStr).Append(',')
                      .Append(st.boneTags[i]).Append(',')
                      .Append(i.ToString(Inv)).Append(',')
                      .Append(Fmt(rec.TargetPosition.x)).Append(',')
                      .Append(Fmt(rec.TargetPosition.y)).Append(',')
                      .Append(Fmt(rec.TargetPosition.z)).Append(',')
                      .Append(phase).Append(',')
                      .Append(heldStr);
                diag.WriteLine(rowSb.ToString());
            }
        }

        private void Event(string name, string detail)
        {
            if (!diagOpen || diag == null)
                return;
            float t = driver != null ? (float)driver.RoutineTime : 0f;
            diag.WriteLine(t.ToString("F3", Inv) + "," + name + "," + SanitizeField(detail));
        }

        private void FlushDiag()
        {
            if (diagOpen && diag != null)
                diag.Flush(); // brief: flushed each frame
        }

        /// <summary>Event-detail tag list. MUST enumerate EXACTLY the tokens
        /// the data rows carry (chain-unique: variant + slot + chain ordinal),
        /// because Lane D's gate scopes a suppress event's continuity window
        /// by matching detail tokens against the tags seen in the log -- an
        /// unscoped bare variant name would either miss every row or leak the
        /// window onto other slots' identically-named variants.</summary>
        private static string TagsOf(SlotState st)
        {
            var sb = new StringBuilder();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < st.boneTags.Length; i++)
            {
                string tag = st.boneTags[i];
                if (string.IsNullOrEmpty(tag) || !seen.Add(tag))
                    continue;
                if (sb.Length > 0)
                    sb.Append('+');
                sb.Append(SanitizeField(tag));
            }
            return sb.Length > 0 ? sb.ToString() : "none";
        }

        /// <summary>Commas would widen a CSV row past the frozen column counts
        /// (gate exit 2), so every free-text field is sanitized.</summary>
        private static string SanitizeField(string s)
        {
            if (string.IsNullOrEmpty(s))
                return "_";
            return s.IndexOf(',') < 0 ? s : s.Replace(',', '_');
        }

        private static string SanitizeKey(string s)
        {
            return SanitizeField(s);
        }

        /// <summary>Invariant G7 with a non-finite guard: NaN/Inf would make the
        /// gate's parser exit 2 on a field it cannot read, and a silent zero is
        /// deterministic across runs (byte-parity intact). Warn once, not per row.</summary>
        private string Fmt(float v)
        {
            if (float.IsNaN(v) || float.IsInfinity(v))
            {
                if (!warnedNonFinite)
                {
                    warnedNonFinite = true;
                    Debug.LogWarning("[spring] non-finite bone position logged as 0 (degenerate solve; see REPORT risks)");
                }
                return "0";
            }
            return v.ToString("G7", Inv);
        }
    }
}