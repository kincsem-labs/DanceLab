using System;
using System.Collections.Generic;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>One scheduled playback segment of a routine.</summary>
    [Serializable]
    public struct MotionSegment
    {
        public string clip;
        public int start;
        public int length;
        public int head;
        public float speed;
        public bool loop;
        public bool useSecondMotion;
    }

    /// <summary>A playable routine assembled from scheduled segments.</summary>
    [Serializable]
    public class Routine
    {
        public string id;
        public float timelineHz = 60f;
        public List<MotionSegment> segments = new List<MotionSegment>();

        /// <summary>Resource holding the ensemble cast for this routine, if any.</summary>
        public string castResource;

        /// <summary>Resource holding the concert's authored stage placement track.</summary>
        public string formationResource;
    }

    /// <summary>
    /// Drives legacy animation clips according to the shipped timeline.
    ///
    /// The timeline advances at 60 Hz while the motion clips store 30 Hz keys, so the
    /// mapping is clip_time = head_frame / 60 played at the clip's own 30 fps rate.
    /// Sampling happens on proxy hierarchies that mirror the rig, because legacy clips
    /// bind by transform path and SampleAnimation only writes paths that exist.
    /// </summary>
    public sealed class RoutineDriver : MonoBehaviour
    {
        public enum PlayStyle
        {
            Official,
            Humanized,
        }

        /// <summary>
        /// Who decides where a performer stands. The concert's own track moves them
        /// around the stage, which is what the dance practice room uses; the static
        /// slot keeps everybody on their own mark.
        /// </summary>
        public enum PlacementMode
        {
            StaticSlot,
            AuthoredTrack,

            /// <summary>
            /// Fixed lanes across the room, one per member, keeping the concert's
            /// left to right order. Nobody follows the authored stage track, so no
            /// member crosses the room or walks through the others.
            /// </summary>
            FixedLane,

            /// <summary>
            /// The motion clip's own root track places the performer, so a run-in,
            /// a walk across the stage and a move around another dancer all happen
            /// as the concert recorded them. Only a baked teleport is corrected, and
            /// only back inside the dance room.
            /// </summary>
            ClipRoot,
        }

        public const double TimelineHz = 60.0;

        /// <summary>Fixed playback step, so playback and the offline metric agree exactly.</summary>
        public const double FixedStep = 1.0 / 60.0;

        [Header("Routine")]
        public Routine routine;
        public PlayStyle style = PlayStyle.Official;

        /// <summary>
        /// Whether the concert's authored stage track moves the performers or they
        /// hold their own marks.
        /// </summary>
        public PlacementMode placementMode = PlacementMode.FixedLane;

        /// <summary>
        /// Starts an authored (dynamic) rehearsal with all members lined up on
        /// the practice room's even row — owner's settled opening rule: the
        /// cast STARTS evenly lined up left-to-right, then simply does its
        /// choreography from there. Raw position only; poses and clips are
        /// untouched. Set DANCE_EVEN_OPENING=0 to get the concert's own
        /// scattered authored opening back.
        /// </summary>
        public bool evenOpeningLineup = true;

        /// <summary>Lateral spacing between lanes, in metres.</summary>
        public float laneSpacing = 2.2f;

        /// <summary>Depth of the back lanes, in metres.</summary>
        public float laneBackDepth = 2.0f;

        /// <summary>Height of the practice floor, in metres.</summary>
        public float floorHeight = 0f;

        [Header("Transport")]
        public bool mirror;
        public bool paused;

        /// <summary>
        /// Holds the routine clock at its current time until the music bank has
        /// finished decoding, so the first dance step lands on the first audio
        /// sample instead of running ahead of a bank that is still loading.
        /// </summary>
        public bool holdForMusic;
        [Range(0.1f, 2f)] public float rate = 1f;
        public float seekSeconds;

        /// <summary>Follow bandwidth of the damped stage, in radians per second.</summary>
        public float followOmega = 26f;

        [Header("Humanized tuning")]
        [Tooltip("Seconds spent interpolating a joint across an authored seam.")]
        public float seamBlend = 0.18f;
        [Tooltip("Degrees per second cap used to soften rotational jerks in humanized mode.")]
        public float jerkLimit = 900f;
        [Tooltip("Smoothing applied to every joint in humanized mode, in seconds.")]
        public float jointDamping = 0.045f;

        [Header("Teleport clamp")]
        [Tooltip("Root delta per keyframe above this is treated as an engine-side teleport snap and clamped to the dance room bounds.")]
        public float teleportClampThreshold = 0.5f;

        [Tooltip("Consecutive oversized root frames after which the demand counts as the clip's own travel and the hold releases, so a fast sample rate cannot latch the clamp onto one spot forever. A real snap is a one-frame event.")]
        public int sustainedDemandReleaseFrames = 4;

        [Header("Rendered-frame continuity")]
        [Tooltip("Largest horizontal move allowed between consecutive RENDERED frames (the delivered capture cadence). The teleport clamp judges every 60 Hz sub-step individually; an exemption window can swallow a whole burst of small steps that bundle into a visible one-frame hop (measured on 1050: raw root +0.56/-0.70 m in one 15 fps frame while host and correction stayed frozen). This guard measures the delivered cadence directly and sticks anyone above it.")]
        public float renderedFrameMaxStep = 0.5f;

        [Tooltip("Rendered frames a member may stay over the cap before the demand counts as choreography travel and the hold releases, mirroring sustainedDemandReleaseFrames. A real one-frame jump is a single-frame event.")]
        public int renderedHoldReleaseFrames = 4;

        [Header("Placement anchor")]
        [Tooltip("Largest frame-local formation change the anchor follows. Anything bigger is a concert relocation and the dancer holds her place.")]
        public float anchorMaxDrift = 0.05f;

        private AnimationClip[] clips;
        private GameObject proxyA;
        private GameObject proxyB;
        private Transform[] rig;
        private Transform[] bonesA;
        private Transform[] bonesB;
        private string[] paths;

        private double routineTime;
        private bool dirty = true;

        private bool snapNext;

        private readonly Dictionary<string, Vector3> rootOffsets =
            new Dictionary<string, Vector3>();

        private readonly Dictionary<string, Transform> rootProbes =
            new Dictionary<string, Transform>();

        private GameObject rootProbeHost;

        private const string RootBone = "Position";

        /// <summary>Dance room bounds, read from the window size at runtime.</summary>
        private Vector3 danceRoomMin;
        private Vector3 danceRoomMax;
        private bool danceRoomBoundsDirty = true;

        /// <summary>
        /// The camera whose visible world span defines the room. The room is as wide
        /// as the window shows and half as deep, so a wider window gives a wider
        /// room and the dancers never leave the frame.
        /// </summary>
        public Camera roomCamera;

        /// <summary>The world point the room is measured around.</summary>
        public Vector3 roomFocus = Vector3.zero;

        /// <summary>
        /// Points the room at the camera that frames the stage, so the room's size
        /// follows the window size. Called whenever the camera moves or the window
        /// changes size.
        /// </summary>
        public void SetRoomCamera(Camera cam, Vector3 focus)
        {
            roomCamera = cam;
            roomFocus = focus;
            danceRoomBoundsDirty = true;
        }

        private void UpdateDanceRoomBounds()
        {
            if (!danceRoomBoundsDirty)
            {
                return;
            }

            // the room is the practice room's own measured size, centred on the
            // point the cast starts at. it is a physical space, not the camera's
            // frustum: clamping a dancer to the frustum instead would squash
            // the concert's own formation into whatever the lens happens to
            // cover, which is the opposite of what the room is for.
            var halfWidth = roomHalfWidth;
            var halfDepth = roomHalfDepth;

            // the clamp always runs. the concert's own camera track used to
            // switch it off, but that track no longer frames anything: the
            // camera is ours, so the room is the only boundary the cast has.
            danceRoomMin = new Vector3(roomFocus.x - halfWidth, -Mathf.Infinity, roomFocus.z - halfDepth);
            danceRoomMax = new Vector3(roomFocus.x + halfWidth, Mathf.Infinity, roomFocus.z + halfDepth);
            danceRoomBoundsDirty = false;

            Debug.Log($"[dancelab] ROOM halfWidth={halfWidth:F3} halfDepth={halfDepth:F3} " +
                      $"focus=({roomFocus.x:F3},{roomFocus.z:F3}) window={Screen.width}x{Screen.height}");
        }

        /// <summary>The dance room's world-space floor bounds, for the room overlay.</summary>
        public void GetRoomBounds(out Vector3 min, out Vector3 max)
        {
            UpdateDanceRoomBounds();
            min = danceRoomMin;
            max = danceRoomMax;
        }

        /// <summary>
        /// Half the room's width and depth, in metres. The size comes from the
        /// room-fit analysis: 18 m fits 99.7% of the dancers' authored x
        /// positions and 87.7% of their z positions, while the previous
        /// 15 m by 7.5 m room fitted only 66.7%.
        /// </summary>
        public float roomHalfWidth = 18f;
        public float roomHalfDepth = 18f;

        /// <summary>
        /// The finite floor extents the room overlay draws. The room is the
        /// practice room's own measured size, centred on the point the camera
        /// frames. This is separate from the placement clamp, which is unbounded
        /// when the concert's own camera track frames the dancers.
        /// </summary>
        public void GetFramedRoomBounds(out Vector3 min, out Vector3 max)
        {
            min = new Vector3(roomFocus.x - roomHalfWidth, 0f, roomFocus.z - roomHalfDepth);
            max = new Vector3(roomFocus.x + roomHalfWidth, 0f, roomFocus.z + roomHalfDepth);
        }

        private Vector3 ClampToDanceRoom(Vector3 pos)
        {
            UpdateDanceRoomBounds();
            return new Vector3(
                Mathf.Clamp(pos.x, danceRoomMin.x, danceRoomMax.x),
                pos.y,
                Mathf.Clamp(pos.z, danceRoomMin.z, danceRoomMax.z));
        }

        /// <summary>
        /// Keeps a performer's root inside the room without touching the concert's
        /// own staging. The clip drives the root as a local offset from the
        /// performer's base, so the offset is what gets measured against the room
        /// and the base is what gets moved when the offset has to be cut back.
        /// </summary>
        private Vector3 ClampMemberToRoom(GameCharacter member, Vector3 worldPos)
        {
            if (member?.BindRoot == null)
            {
                return worldPos;
            }

            UpdateDanceRoomBounds();

            // the clamp is against the room's world bounds, not a local offset
            // around the performer's base: the base can sit anywhere, so a
            // per-base room lets her drift off screen while standing in "her"
            // room
            var held = new Vector3(
                Mathf.Clamp(worldPos.x, danceRoomMin.x, danceRoomMax.x),
                worldPos.y,
                Mathf.Clamp(worldPos.z, danceRoomMin.z, danceRoomMax.z));

            // the room is a physical space, so holding a dancer inside it is
            // the whole job. there is no viewport clamp: the practice cameras
            // frame the dancers themselves, so pulling a dancer to the screen
            // edge would squash the concert's own formation into whatever the
            // lens happens to cover.
            return held;
        }

        /// <summary>
        /// The stage track's move on this frame and the one before it, so the
        /// clip's own travel can be measured without the concert's staging in it.
        /// </summary>
        private struct StageOffset
        {
            public Vector3 Previous;
            public Vector3 Current;
            public bool IsSet;
        }

        private struct BoneState
        {
            public Quaternion Rotation;
            public Vector3 Position;
            public bool HasPosition;
            public bool HasScale;
        }

        public double RoutineTime => routineTime;

        /// <summary>
        /// True once a pose has been written, so the room can be anchored to the
        /// cast's opening position instead of the cast's spawn marks.
        /// </summary>
        public bool HasAppliedPose => lastAppliedRoutineTime >= 0.0;

        /// <summary>
        /// How many poses have been written. The room anchors on the first pose
        /// of the final placement mode, because the startup pose is written in
        /// the default lane layout before the requested mode is applied.
        /// </summary>
        public int PoseCount { get; private set; }

        /// <summary>
        /// Works out the shift that puts the concert's opening arrangement at
        /// the room's own centre. The arrangement comes from the concert's own
        /// formation track, so the rule holds for every concert without one
        /// number per concert.
        ///
        /// the shift is measured from the formation alone, because the clip's
        /// own travel is the concert's staging and it moves with the formation
        /// as the song plays.
        /// </summary>
        public void ComputeRoomCentringOffset()
        {
            openingArrangementCentre = Vector3.zero;
            if (placementMode != PlacementMode.AuthoredTrack || formation == null)
            {
                return;
            }

            // with the even-opening experiment on, the cast opens on the
            // room's own lane line, which LayoutLanes already centres, so
            // the arrangement must NOT be re-centred around itself: the
            // room stays put and the line stands in its middle.
            if (evenOpeningLineup)
            {
                return;
            }

            // the room's own marks are where a dancer stands when the concert
            // has not placed her yet, so they have to exist before the opening
            // arrangement is measured
            if (!ensemble.Exists(slot => slot.hasLaneMark))
            {
                LayoutLanes();
            }

            var places = new List<Vector3>();
            foreach (var slot in ensemble)
            {
                if (slot.member?.Instance == null || string.IsNullOrEmpty(slot.slotGroup))
                {
                    continue;
                }

                Vector3 pos;
                float rotY;
                bool visible;
                if (!formation.Evaluate(slot.slotGroup, 0f, out pos, out rotY, out visible))
                {
                    continue;
                }

                if (!visible)
                {
                    // a hidden key's position is often the game's shared
                    // off-stage marker, so it does not describe a place. the
                    // dancer stands on the room's own mark until the concert
                    // puts her somewhere, and that mark is measured from the
                    // arrangement the visible dancers make.
                    continue;
                }

                places.Add(new Vector3(pos.x, 0f, pos.z));
            }

            if (places.Count == 0)
            {
                return;
            }

            var sum = Vector3.zero;
            for (var i = 0; i < places.Count; i++)
            {
                sum += places[i];
            }

            openingArrangementCentre = sum / places.Count;
            Debug.Log($"[dancelab] ROOM_SHIFT centre=({openingArrangementCentre.x:F3},{openingArrangementCentre.z:F3}) " +
                      $"from {places.Count} places");
        }

        /// <summary>
        /// The cast's opening arrangement, centred on the point the room is
        /// anchored to. The opening positions are the composed world spots the
        /// cast actually stands at when the song starts, so the room's centre
        /// and the cast's centre are the same point.
        /// </summary>
        public Vector3 OpeningFormationCentre()
        {
            var places = new List<Vector3>();
            CollectOpeningPlaces(places);
            if (places.Count == 0)
            {
                return Vector3.zero;
            }

            var sum = Vector3.zero;
            for (var i = 0; i < places.Count; i++)
            {
                sum += places[i];
            }

            return sum / places.Count;
        }

        /// <summary>
        /// Each member's opening spot, measured where she actually stands when
        /// the song opens. The room anchors on these, so the cast starts
        /// centred in the room and then performs its formation inside it.
        ///
        /// the host transform carries the composed world spot: the authored
        /// formation offset plus the travel her own clip made. reading the
        /// formation offset alone misses the clip's travel, which is where a
        /// concert's opening arrangement really sits.
        /// </summary>
        public void CollectOpeningPlaces(List<Vector3> places)
        {
            if (places == null)
            {
                return;
            }

            places.Clear();
            foreach (var slot in ensemble)
            {
                if (slot.member?.Instance == null)
                {
                    continue;
                }

                // the opening spot is the concert's own authored place for this
                // dancer, which is where the cast starts before it forms up
                var spot = slot.member.CurrentSlot;
                places.Add(new Vector3(spot.x, 0f, spot.z));
            }
        }

        /// <summary>
        /// The tallest rendered body in the cast, in metres. The dynamic camera
        /// solves its distance from this, so the framing target is a fraction of
        /// a body rather than a guessed pull-back.
        /// </summary>
        public float CastBodyHeight()
        {
            var tallest = 0f;
            foreach (var slot in ensemble)
            {
                if (slot.member?.Instance == null)
                {
                    continue;
                }

                var smr = slot.member.Instance.GetComponentInChildren<SkinnedMeshRenderer>();
                if (smr == null)
                {
                    continue;
                }

                tallest = Mathf.Max(tallest, smr.bounds.size.y);
            }

            return tallest;
        }

        /// <summary>
        /// The middle dancer's height, which is the height the camera frames
        /// against. the tallest dancer is a poor yardstick: framing to her
        /// makes everyone else smaller than the target fraction.
        /// </summary>
        public float CastMedianBodyHeight()
        {
            // the whole cast, not just the performers in the shot. the set in
            // the shot changes as the concert brings people in and out, and a
            // median over a changing set jumps, which moved the camera.
            var heights = new List<float>();
            foreach (var slot in ensemble)
            {
                if (slot.member?.Instance == null)
                {
                    continue;
                }

                // the character's standing height is measured once at load,
                // so it does not move when the dancer crouches or jumps
                heights.Add(slot.member.stature);
            }

            heights.RemoveAll(h => h <= 0.01f);
            if (heights.Count == 0)
            {
                return CastBodyHeight();
            }

            heights.Sort();
            return heights[heights.Count / 2];
        }

        /// <summary>The baked rig this driver writes into.</summary>
        public Transform[] Rig => rig;

        /// <summary>A real game character driven from the same computed pose, when present.</summary>
        public GameCharacter character;

        /// <summary>Members of an ensemble cast, each on its own motion clip.</summary>
        public readonly List<EnsembleSlot> ensemble = new List<EnsembleSlot>();

        /// <summary>The concert's authored stage placement track, when the routine has one.</summary>
        public readonly FormationPlayer formation = new FormationPlayer();

        /// <summary>The concert's authored camera track, when the worksheet carried one.</summary>
        public CameraTrack cameraTrack;

        // the stage's base height in the game's world, taken from the camera
        // track's tracked character so dancers and camera share one floor
        public float stageHeightOffset;

        // the point the cast's opening arrangement sits at, which is where the
        // room's own centre goes. it comes from the arrangement the concert
        // authored, so no concert needs its own number.
        public Vector3 openingArrangementCentre = Vector3.zero;

        /// <summary>
        /// The groups whose cuts have already been logged, so the log stays a
        /// record of the concert's cuts rather than a per-frame repeat.
        /// </summary>
        private readonly HashSet<string> loggedCutGroups = new HashSet<string>();

        /// <summary>
        /// The widest lane-and-walk extent the cast has reached in this routine,
        /// so the lined-up view holds the whole rehearsal without pumping.
        /// </summary>
        private Vector3 framingMin;

        private Vector3 framingMax;

        /// <summary>One ensemble member: the character plus the clip its slot plays.</summary>
        [Serializable]
        public sealed class EnsembleSlot
        {
            public GameCharacter member;
            public string clipName;

            /// <summary>The concert's own slot group for this member, which fixes its place on stage.</summary>
            public string slotGroup;

            /// <summary>Whether the concert hides this member at the current moment.</summary>
            public bool visible = true;

            /// <summary>
            /// Whether the concert has this performer in its shot right now.
            /// The practice room keeps everyone visible, but a performer the
            /// concert has walked off camera does not set the camera's framing.
            /// </summary>
            public bool concertVisible = true;


            /// <summary>
            /// Where she stands. It seeds from her opening authored place and only
            /// absorbs a small frame-local drift, so a concert relocation cannot
            /// throw her across the floor; the clip's own root carries her walk.
            /// </summary>
            public Vector3 lastShown;
            public bool hasLastShown;

            /// <summary>
            /// Even-row opening bake bookkeeping (DANCE_EVEN_OPENING).
            /// -1 = armed, not yet baked; &gt;0 = protection window remaining;
            /// 0 = baked and released, never runs again. The bake folds the
            /// clip's baked-in opening offset into ONE standing root correction
            /// measured a single time; the pipeline re-adds that constant on
            /// top of every future clip sample, so the body walks her
            /// choreography starting FROM the row. The window that follows
            /// re-asserts the stored held spot (a CONSTANT — nothing is
            /// re-measured, so no feedback loop can form) to protect the
            /// landing from the feet-and-facing plant. Measured defect this
            /// replaces (1081 v4 servo): a per-frame RE-MEASURING servo wrote
            /// the correction over and over; for the two widest openings
            /// (left2 err 5.7 m, right2 err 6.5 m) the correction and the clip
            /// root fed each other in a period-2 loop, and its 10-pose budget
            /// ran out at exactly t=0.6 s, collapsing into 5.94 m / 7.04 m
            /// one-frame teleports that latched for the rest of the song. The
            /// accepted reference behaves the same way as this bake: one
            /// constant correction standing unchanged for the whole song.
            /// </summary>
            public int evenRowWindow = -1;

            /// <summary>
            /// The bind-root world spot the one-shot bake translated onto (the
            /// constant the protection window re-asserts). Written once at
            /// bake time; never re-measured.
            /// </summary>
            public Vector3 evenRowHeld;

            /// <summary>
            /// The composed root world position the member occupied right before a
            /// CONTINUOUS clip switch. The incoming clip's root track opens at its
            /// own value, which is a different place, so without a carry the body
            /// would jump by exactly that difference in one frame. The anchor is
            /// turned into a correction on the new clip's first sample so the body
            /// continues from where it stood. A seek, scrub or wrap leaves it unset:
            /// those land mid-schedule and the walk is re-derived instead.
            /// </summary>
            public Vector3 seamAnchor;
            public bool hasSeamAnchor;

            /// <summary>
            /// Frames remaining in which the composed root is PINNED to
            /// seamAnchor. A continuous clip switch opens the new clip's root
            /// track somewhere else; left unchecked the teleport clamp reads
            /// that opening as a snap and holds twice with opposite
            /// corrections (measured: every excursion on 1081 carries a
            /// paired-hold signature), which the viewer reads as the body
            /// flickering out and back. Pinning the standing place for the
            /// switch window keeps the body exactly where it was — position
            /// changes only ever happen as persistent snaps at concert cuts —
            /// while the new clip's travel carries her from that spot onward.
            /// </summary>
            public int seamHoldFrames;

            /// <summary>
            /// The scheduled segments this member dances, in timeline order. A concert
            /// may switch a performer's clip several times, so the schedule is per member
            /// rather than shared by the whole cast.
            /// </summary>
            public List<MotionSegment> segments = new List<MotionSegment>();

            /// <summary>The clip this member is currently dancing, for change logging.</summary>
            public string activeClip;

            /// <summary>The fallback clip this member is currently dancing, if any.</summary>
            public AnimationClip activeFallbackClip;

            /// <summary>The scheduled segment this member is currently dancing.</summary>
            public int activeSegmentHead = int.MinValue;
            public int activeSegmentStart = int.MinValue;

            /// <summary>
            /// How far this member's own clips carry her from where she started,
            /// measured from the clips' own root tracks. The practice line uses
            /// this to keep the dancers from walking into each other.
            /// </summary>
            public Vector3 travelMin;
            public Vector3 travelMax;
            public bool hasTravel;

            /// <summary>
            /// Whether the concert's own switch may take this member off stage. The
            /// practice room keeps everybody on screen and treats the authored switch
            /// as a hint only.
            /// </summary>
            public bool allowHide;

            /// <summary>
            /// The stage spot this slot's formation track gave when it was first
            /// read. The formation track is in the concert's own stage space, so
            /// the room's own base is subtracted from it.
            /// </summary>
            public Vector3 formationBase;
            public bool hasFormationBase;

            /// <summary>The host's world position when the stage track was first read.</summary>
            public Vector3 formationSpawn;

            /// <summary>
            /// The stage track's move on this frame. The concert's own staging is
            /// not a snap, so it is taken back out before the clip's travel is
            /// measured against the snap threshold.
            /// </summary>
            public Vector3 formationOffset;
            public bool hasFormationOffset;

            /// <summary>This member's lane mark on the practice floor.</summary>
            public Vector3 laneMark;

            /// <summary>True once the lane mark has been laid out.</summary>
            public bool hasLaneMark;

            /// <summary>Yaw the member keeps while dancing in her lane.</summary>
            public float laneYaw;

            /// <summary>True once the lane yaw has been solved from the feet.</summary>
            public bool laneYawSolved;

            /// <summary>
            /// Rendered-frame continuity bookkeeping. The teleport clamp judges
            /// every 60 Hz sub-step individually; an exemption window (seam
            /// blend, clip switch) can swallow a whole burst, and the bundled
            /// RENDERED frame then still shows a one-frame hop the viewer sees
            /// as a jump (measured on 1050: raw root +0.56 / -0.70 m in one
            /// 15 fps frame, host and correction frozen, vertical flat). These
            /// fields judge the delivered cadence directly, on the rendered
            /// body channel, after every placement writer has landed.
            /// </summary>
            public Vector2 rfBase;
            public bool hasRfBase;
            public int rfStreak;
            /// <summary>Set when the concert's own held-key cut lands this frame: sanctioned relocation.</summary>
            public bool rfCutFrame;
            public bool rfLastVisible = true;

                        /// <summary>Finds the segment that covers the given routine time.</summary>
            public MotionSegment SegmentAt(double time, float hz, out double clipTime)
            {
                clipTime = 0.0;
                if (segments == null || segments.Count == 0)
                {
                    return default(MotionSegment);
                }

                var index = 0;
                for (var i = segments.Count - 1; i >= 0; i--)
                {
                    if (time >= segments[i].start / hz)
                    {
                        index = i;
                        break;
                    }
                }

                var seg = segments[index];
                var into = time - seg.start / hz;
                clipTime = seg.head / hz + into * seg.speed;
                return seg;
            }
        }
        public float Duration
        {
            get
            {
                if (routine == null || routine.segments.Count == 0)
                {
                    return 0f;
                }
                var last = routine.segments[routine.segments.Count - 1];
                return (float)((last.start + last.length) / (double)routine.timelineHz);
            }
        }

        public void Configure(Routine rt, AnimationClip[] clipTable, Transform rigRoot, string[] rigPaths)
        {
            routine = rt;
            clips = clipTable;
            paths = rigPaths;

            // reset teleport snap tracking for every ensemble member when a new
            // routine starts, so the first frame is not flagged as a teleport
            foreach (var slot in ensemble)
            {
                if (slot.member != null)
                {
                    slot.member.ResetRootTracking();
                }
            }

            // the cut log is a per-routine record, so it starts fresh with the
            // new routine rather than carrying the previous concert's cuts
            loggedCutGroups.Clear();

            // the framing extent is per routine, so a new concert starts from
            // its own lane again
            framingMin = Vector3.zero;
            framingMax = Vector3.zero;

            // each routine starts a new walk for every dancer, so the travel is
            // measured from this routine's own opening spot
            foreach (var slot in ensemble)
            {
                // the lane marks belong to the routine that laid them out, so a
                // new routine starts without them
                slot.hasLaneMark = false;
                slot.laneMark = Vector3.zero;

                if (slot.member == null)
                {
                    continue;
                }
                slot.member.keepTravelFromStart = false;
                slot.member.keepClipTravel = false;
                slot.member.ClearTravelOrigin();
                // a new routine starts a new walk, so the first scheduled
                // segment re-anchors it instead of carrying the previous one
                slot.activeClip = null;
                slot.activeFallbackClip = null;
                slot.activeSegmentHead = int.MinValue;
                slot.activeSegmentStart = int.MinValue;
                // a fresh routine has no clip-switch carry across its start
                slot.hasSeamAnchor = false;
                slot.seamAnchor = Vector3.zero;

                // the rendered-frame continuity guard judges this routine's own
                // cadence, so it starts unseeded: the first pose seeds the base
                slot.hasRfBase = false;
                slot.rfBase = Vector2.zero;
                slot.rfStreak = 0;
                slot.rfCutFrame = false;
                slot.rfLastVisible = true;

                // the even-row bake is per routine: -1 arms it for the first
                // pose of the new concert so each song bakes onto its own row
                slot.evenRowWindow = -1;
            }

            if (proxyA != null)
            {
                Dispose(proxyA);
            }
            if (proxyB != null)
            {
                Dispose(proxyB);
            }

            proxyA = new GameObject("ProxyA");
            proxyB = new GameObject("ProxyB");

            rig = new Transform[paths.Length];
            bonesA = new Transform[paths.Length];
            bonesB = new Transform[paths.Length];

            for (var i = 0; i < paths.Length; i++)
            {
                rig[i] = RigFactory.CreateChain(transform, paths[i]);
                bonesA[i] = RigFactory.CreateChain(proxyA.transform, paths[i]);
                bonesB[i] = RigFactory.CreateChain(proxyB.transform, paths[i]);
            }

            routineTime = 0.0;
            dirty = true;
        }

        private float accumulator;

        /// <summary>
        /// The routine time the last pose was applied at. A step that lands
        /// far from it is a seek or a scrub rather than playback, so the walk
        /// is re-derived instead of carried across a gap.
        /// </summary>
        private double lastAppliedRoutineTime = -1.0;

        private void LateUpdate()
        {
            if (!paused && !holdForMusic && routine != null && routine.segments.Count > 0)
            {
                accumulator += (float)(Time.deltaTime * rate);
                var stepped = false;
                while (accumulator >= FixedStep)
                {
                    accumulator -= (float)FixedStep;
                    StepTo(routineTime + FixedStep);
                    stepped = true;
                }
                if (LabChromaFeature.instance != null)
                    LabChromaFeature.instance.songTime = (float)routineTime;
                if (LabPostfxFeature.instance != null)
                    LabPostfxFeature.instance.songTime = (float)routineTime;
                if (!stepped)
                {
                    dirty = true;
                }
            }
            else if (dirty)
            {
                ApplyPose();
            }
        }

        /// <summary>
        /// Advances the routine by one fixed step. The offline meter uses the same call, so
        /// the measured numbers describe exactly what the player shows.
        /// </summary>
        public void StepTo(double seconds)
        {
            var duration = Duration;
            var t = seconds;
            if (duration > 0f)
            {
                t = Mathf.Repeat((float)Math.Max(0.0, t), duration);
            }
            else
            {
                t = Math.Max(0.0, t);
            }

            if (Math.Abs(t - routineTime) > 0.5)
            {
                snapNext = true;
            }

            routineTime = t;
            dirty = true;
            ApplyPose();
            var chroma = LabChromaFeature.instance;
            if (chroma != null) chroma.songTime = (float)t;
            var postfx = LabPostfxFeature.instance;
            if (postfx != null) postfx.songTime = (float)t;
        }

        public void Seek(double seconds)
        {
            var duration = Duration;
            if (duration > 0f)
            {
                routineTime = Mathf.Repeat((float)Math.Max(0.0, seconds), duration);
            }
            else
            {
                routineTime = Math.Max(0.0, seconds);
            }

            // a seek is a discontinuity even when the time step is small: the
            // walk is re-derived instead of carried, the stale pins and snap
            // trackers are cleared, and the held anchors re-seed from the
            // formation track at the landing time. Without this the scrub
            // honours none of the positions the system had already computed
            // (owner subgoal N6).
            seekResyncPending = true;
            ResyncPlacementState("seek", reseedAnchors: true);

            // the humanized filter's smoothing state also predates the seek:
            // a stale joint-angle memory drags the limbs back into the old
            // pose after a scrub, so the filter takes the sampled pose at once
            // exactly as StepTo does for a gap larger than half a second
            if (Math.Abs(routineTime - lastAppliedRoutineTime) > 0.5)
            {
                snapNext = true;
            }

            dirty = true;
            ApplyPose();

            // the effects ride the routine clock, so a scrub moves them with
            // it exactly as a step does (StepTo publishes the same two)
            var chroma = LabChromaFeature.instance;
            if (chroma != null) chroma.songTime = (float)routineTime;
            var postfx = LabPostfxFeature.instance;
            if (postfx != null) postfx.songTime = (float)routineTime;

            // additive publish only (Lane C P1): a seek re-derives every walk --
            // a discontinuity for all slots at once; spring chains absorb it.
            DanceLab.Runtime.Spring.SpringDirector.NotifySeekAll();
        }

        /// <summary>
        /// Set by Seek() and consumed by the next pose: the walk is
        /// discontinuous no matter how small the time step looks, so a slow
        /// scrub cannot sneak through the half-second continuity window and
        /// carry a stale walk across a gap that was never played.
        /// </summary>
        private bool seekResyncPending;

        /// <summary>
        /// Clears every residual state channel that a placement-mode flip or a
        /// seek would otherwise carry across the discontinuity, so the NEXT
        /// pose computes the cast's positions from the routine data at the
        /// current time ALONE. Owner subgoals N2/N6/N12: pressing the lanes
        /// toggle any number of times lands on exactly the same placement
        /// state, and seeking reproduces the placement the system calculates
        /// at that timestamp instead of honouring stale anchors, pins, streak
        /// counters or corrections from before the discontinuity.
        ///
        /// What is deliberately NOT touched: the standing root correction. It
        /// carries the even-row opening bake (one constant written once at
        /// song start) and any genuine snap repair, and the accepted
        /// reference ships it standing unchanged for the whole song. Wiping
        /// it on a toggle would drop the cast off the row mid-song. Nor is
        /// the walk origin: it is captured once per routine and the lane
        /// stance is lane mark plus the clip's own walk since then, which is
        /// a function of the clip track alone and therefore identical across
        /// any number of presses within a session.
        /// </summary>
        /// <param name="reason">Logged verbatim in the [seek-resync] stat line.</param>
        /// <param name="reseedAnchors">
        /// True for a SEEK: the held anchors re-seed from the concert's
        /// formation track AT THE LANDING TIME, which is the placement the
        /// system computes there (N6). False for a MODE FLIP: re-seeding on a
        /// flip would manufacture an unsanctioned relocation wherever the
        /// formation moved more than the anchor drift budget, and the flip
        /// itself is not a concert cut signal — the anchors survive the flip
        /// untouched so toggling changes nothing but the tracking channels.
        /// </param>
        public void ResyncPlacementState(string reason, bool reseedAnchors = false)
        {
            // Nothing has been posed yet (boot, including a DANCE_START seek
            // before the first frame): every channel this method touches still
            // holds its startup default, and clearing the held anchors or
            // consuming the even-row bake here would only PREEMPT the first
            // pose's own seeding — the settled even-row opening rides exactly
            // that first pose. Log-and-return keeps the stat line honest
            // without altering startup behaviour by a single frame.
            if (lastAppliedRoutineTime < 0.0)
            {
                Debug.Log($"[seek-resync] reason={reason} t={routineTime:F3} " +
                          $"mode={placementMode} members=0 unposed");
                return;
            }

            var members = 0;
            foreach (var slot in ensemble)
            {
                var member = slot?.member;
                if (member == null)
                {
                    continue;
                }

                // keep the standing correction (the even-row bake constant and
                // any genuine snap repair ride on it for the whole song), then
                // clear the snap tracker: previous composed/raw roots, the
                // sustained-demand streak, the root-tracking epoch AND the
                // member's own clip-switch seam-blend counter, which
                // ResetRootTracking zeroes. Without this the first pose in
                // the new mode reads the mode change as an engine snap and
                // ROOT_HOLD pins her at the pre-flip spot with a fresh
                // correction — the shove the toggle spam accumulated.
                var keptCorrection = member.RootCorrection;
                member.ResetRootTracking();
                member.SetRootCorrection(keptCorrection);

                // the clip-switch pin: a seek or a flip re-derives the walk,
                // so nothing may pin the body to a spot from before it
                slot.hasSeamAnchor = false;
                slot.seamAnchor = Vector3.zero;
                slot.seamHoldFrames = 0;

                // the rendered-frame continuity guard judges consecutive
                // frames of ONE mode/timeline; a flip or a seek breaks that
                // pair, so the base re-seeds instead of sticking her at the
                // stale base for the release window
                slot.hasRfBase = false;
                slot.rfBase = Vector2.zero;
                slot.rfStreak = 0;

                // the stage-track cache belongs to the frame that measured it
                slot.hasFormationOffset = false;
                slot.formationOffset = Vector3.zero;

                // A seek re-seeds the held anchor from the concert's OWN
                // formation value at the landing time, so the next pose
                // stands her on the position the placement rule computes
                // THERE — a pure function of (timestamp, formation track),
                // never of playback history. An anchor left from a stale era
                // instead encodes WHEN she was last posed, which is exactly
                // the history dependence a scrub exposes (N6).
                //
                // Conditional on purpose: when the formation track carries no
                // usable key at this timestamp there is no computed position
                // to honour, and clearing the anchor would drop her onto the
                // spawn mark or the even-row seed — a second, uncomputed
                // relocation. The existing anchor is the only non-destructive
                // value left, so that slot keeps its history (documented
                // exception; the placement rule's own fallback philosophy).
                //
                // A MODE FLIP passes reseeding=false: a flip is not a concert
                // cut signal, and re-seeding there would teleport her to
                // wherever the formation sits now instead of holding her
                // place — an unsanctioned relocation the flip did not earn.
                // Idempotency across presses needs no anchor churn: the
                // standing correction is a written-once constant and the
                // anchor evolves only by bounded frame-local drift in
                // AuthoredTrack, identically for any press count.
                if (reseedAnchors
                    && !string.IsNullOrEmpty(slot.slotGroup)
                    && formation != null
                    && formation.Evaluate(slot.slotGroup, (float)routineTime,
                        out var seedPos, out _, out var seedVisible)
                    && seedVisible)
                {
                    slot.lastShown = new Vector3(seedPos.x, 0f, seedPos.z);
                    slot.hasLastShown = true;
                }

                // The even-row bake is deliberately NOT touched: its
                // correction is a constant written once at bake time and
                // never re-measured (see EvenOpeningRebase), so it is
                // already idempotent across any number of flips or seeks,
                // and consuming or re-arming it here would change the
                // settled opening behaviour instead of repairing the
                // discontinuity channels above.

                members++;
            }

            Debug.Log($"[seek-resync] reason={reason} t={routineTime:F3} " +
                      $"mode={placementMode} members={members}");
        }

        /// <summary>
        /// Per-slot PREDICTED world positions straight from the CURRENT
        /// placement mode's own rule outputs, so the verification hook
        /// compares like with like in either mode:
        /// - AuthoredTrack: scheduled clip root at the given time plus the
        ///   concert's formation track, clamped to the room (the measured
        ///   composition rule).
        /// - FixedLane: the lane mark plus the member's own walk since the
        ///   start (TravelFromStart), which is exactly the spot the lane
        ///   plant targets.
        /// Verification-hook support for the seek probe: the manager diffs
        /// these against the rendered coords logged after the seek settles to
        /// prove the seek honours the positions the system calculates at that
        /// timestamp. Not called on any default execution path.
        /// </summary>
        public List<string> PredictedSlotPositions(float time)
        {
            var rows = new List<string>();
            if (routine == null || ensemble.Count == 0)
            {
                return rows;
            }

            foreach (var slot in ensemble)
            {
                if (slot?.member == null)
                {
                    continue;
                }

                // Every component the rendered spot composes from, so the
                // manager can diff rendered-vs-ANCHORED-vs-predicted any way
                // it wants:
                // - anchored: the held anchor right after the resync re-seeded
                //   it from the formation track at this timestamp (the ANCHORED
                //   part of the brief); it is a pure function of (t, formation)
                //   here, never of playback history.
                // - predicted: the placement rule's own composition output.
                // - corr: the standing root correction riding on top in both
                //   modes (the even-row opening bake constant, or a genuine
                //   snap repair). predicted + corr is what the body reproduces;
                //   without it the manager's diff would flag the ship-shape
                //   constant as an error.
                var corr = slot.member.RootCorrection;
                string text;
                var anchored = slot.hasLastShown
                    ? $"{slot.lastShown.x:F3},{slot.lastShown.z:F3}"
                    : "none";
                var headTag = $"[anchored={anchored}][corr={corr.x:F4},{corr.z:F4}]";
                if (placementMode == PlacementMode.FixedLane && slot.hasLaneMark)
                {
                    // the lane rule's own output: mark plus the walk the clip
                    // carries from the start, on the room's floor line
                    var mark = slot.laneMark + slot.member.TravelFromStart;
                    var laneClamped = ClampToDanceRoom(new Vector3(mark.x, 0f, mark.z));
                    text = $"{slot.slotGroup ?? "?"}=({laneClamped.x:F4},{laneClamped.z:F4}){headTag}";
                }
                else
                {
                    var segment = slot.SegmentAt(time, routine.timelineHz, out var clipTime);
                    var clipIndex = IndexOfClip(segment.clip);
                    if (clipIndex < 0 || clips == null || clipIndex >= clips.Length || clips[clipIndex] == null)
                    {
                        continue;
                    }

                    var clipRoot = SampleRootPositionCached(
                        clips[clipIndex], (float)clipTime, segment.loop);
                    var world = new Vector3(clipRoot.x, 0f, clipRoot.z);

                    if (!string.IsNullOrEmpty(slot.slotGroup)
                        && formation.Evaluate(slot.slotGroup, time, out var formPos, out _, out var visible)
                        && visible)
                    {
                        world = new Vector3(clipRoot.x + formPos.x, 0f, clipRoot.z + formPos.z);
                    }

                    var clamped = ClampToDanceRoom(world);
                    text = $"{slot.slotGroup ?? "?"}=({clamped.x:F4},{clamped.z:F4}){headTag}";
                }

                rows.Add(text);
            }

            return rows;
        }

        /// <summary>Resolves which scheduled segment covers the current routine time.</summary>
        private int SegmentIndexAt(double t)
        {
            var segs = routine.segments;
            for (var i = segs.Count - 1; i >= 0; i--)
            {
                if (t >= segs[i].start / routine.timelineHz)
                {
                    return i;
                }
            }
            return 0;
        }

        /// <summary>Maps routine time into the owning segment's clip-local time.</summary>
        public static double ClipTime(Routine rt, MotionSegment seg, double routineTime)
        {
            var segStart = seg.start / rt.timelineHz;
            var into = routineTime - segStart;
            return seg.head / rt.timelineHz + into * seg.speed;
        }

        /// <summary>
        /// The game's placement rule, measured against the camera track's
        /// charaPos ground truth on the failing concerts: a dancer's world
        /// position is the clip's root curve anchored on the last camera
        /// look-at key that carries a charaPos, plus that key's own root
        /// position. Segment switches do not reset the anchor; the anchor key
        /// is whatever the camera track last published.
        /// </summary>
        public Vector3? AnchoredWorldPosition(int frame, EnsembleSlot slot)
        {
            if (cameraTrack == null || slot == null || slot.segments.Count == 0)
            {
                return null;
            }
            if (!cameraTrack.LatestAnchor(frame, out var anchor))
            {
                return null;
            }
            var seg = slot.SegmentAt(routineTime, routine.timelineHz, out var clipTime);
            var sci = IndexOfClip(seg.clip);
            if (sci < 0 || clips == null || clips[sci] == null)
            {
                return null;
            }
            var clip = clips[sci];

            // the clip root at the current frame and at the anchor key's own
            // frame, both read in the anchor's segment when the schedule allows,
            // so a segment switch does not jump the composed position
            var anchorSeg = slot.SegmentAt(anchor.frame / routine.timelineHz, routine.timelineHz, out var anchorClipTime);
            var aci = IndexOfClip(anchorSeg.clip);
            var anchorClip = aci >= 0 && clips != null && clips[aci] != null ? clips[aci] : clip;
            var anchorClipTimeValue = aci >= 0 ? anchorClipTime : clipTime;
            var anchorRoot = SampleRootPosition(anchorClip, (float)anchorClipTimeValue, null, anchorSeg.loop);
            var root = SampleRootPosition(clip, (float)clipTime, null, seg.loop);
            return anchor.charaPos + (root - anchorRoot);
        }

        /// <summary>
        /// The clip-local time to sample at. The game's own sequencer sets
        /// WrapMode.Clamp and only repeats the clip when the worksheet key's loop
        /// flag is set, so a non-looping segment holds its last pose when the
        /// scheduled clip time runs past the clip's own end. Repeating there
        /// would snap the dancer from the clip's last position back to its first.
        /// </summary>
        private static float ClipSampleTime(AnimationClip clip, float clipTime, bool loop)
        {
            var t = Mathf.Max(0f, clipTime);
            return loop ? Mathf.Repeat(t, clip.length) : Mathf.Clamp(t, 0f, clip.length);
        }

        /// <summary>
        /// Reads the clip's root Position curve at a clip-local time. The probe
        /// carries a Position child, because the clip's curves are bound to that
        /// transform path and a probe without it samples nothing.
        /// </summary>
        private static Vector3 SampleRootPosition(AnimationClip clip, float clipTime, Transform probeRoot = null, bool loop = false)
        {
            var own = probeRoot == null;
            var go = own ? new GameObject("RootProbe") : null;
            var root = probeRoot;
            if (own)
            {
                root = new GameObject("Position").transform;
                root.SetParent(go.transform, false);
            }

            try
            {
                clip.SampleAnimation(own ? go : probeRoot.parent.gameObject,
                                     ClipSampleTime(clip, clipTime, loop));
                return root.localPosition;
            }
            finally
            {
                if (own)
                {
                    Destroy(go);
                }
            }
        }

        /// <summary>
        /// Reads a clip's root with one reusable probe per clip, so the camera
        /// can predict the future cast every frame without allocating a probe
        /// for every performer and every sample.
        /// </summary>
        private Vector3 SampleRootPositionCached(AnimationClip clip, float clipTime, bool loop)
        {
            if (clip == null)
            {
                return Vector3.zero;
            }

            if (!rootProbes.TryGetValue(clip.name, out var probe))
            {
                if (rootProbeHost == null)
                {
                    rootProbeHost = new GameObject("RootProbeHost");
                }

                var host = new GameObject(clip.name);
                host.transform.SetParent(rootProbeHost.transform, false);
                probe = new GameObject(RootBone).transform;
                probe.SetParent(host.transform, false);
                rootProbes[clip.name] = probe;
            }

            clip.SampleAnimation(probe.parent.gameObject, ClipSampleTime(clip, clipTime, loop));
            return probe.localPosition;
        }

        private void OnDestroy()
        {
            if (rootProbeHost != null)
            {
                Destroy(rootProbeHost);
                rootProbeHost = null;
            }
        }

        /// <summary>
        /// How far the clip's own root track travels, measured from the clip's
        /// opening root value. This is the dancer's walk, so it is read from the
        /// clip and not from a guessed distance. The sweep is limited to the
        /// clip times the segment actually plays, because a clip carries more
        /// walk than the concert ever reaches. The value at the end of the
        /// sweep is returned as well, because the next segment's walk is
        /// carried on top of it.
        /// </summary>
        private static void MeasureClipTravel(AnimationClip clip, out Vector3 min, out Vector3 max,
                                              out Vector3 end, float fromTime, float toTime)
        {
            min = Vector3.zero;
            max = Vector3.zero;
            end = Vector3.zero;
            if (clip == null || clip.length <= 0f)
            {
                return;
            }

            var start = Mathf.Clamp(Mathf.Min(fromTime, toTime), 0f, clip.length);
            var endTime = Mathf.Clamp(Mathf.Max(fromTime, toTime), 0f, clip.length);
            if (endTime - start < 0.001f)
            {
                endTime = Mathf.Min(start + 0.001f, clip.length);
            }

            // one probe is reused for the whole sweep, because creating a
            // GameObject per sample is slow on a two minute clip
            var go = new GameObject("RootProbe");
            try
            {
                var probeRoot = new GameObject("Position").transform;
                probeRoot.SetParent(go.transform, false);

                var origin = SampleRootPosition(clip, start, probeRoot);
                var any = false;
                // the walk is smooth, so a quarter second of clip time is enough
                // to find its extent without sampling every frame
                var step = 0.25f;
                for (var t = start; t <= endTime + 0.001f; t += step)
                {
                    var p = SampleRootPosition(clip, Mathf.Min(t, endTime), probeRoot) - origin;
                    if (!any)
                    {
                        min = p;
                        max = p;
                        any = true;
                        continue;
                    }

                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }

                end = SampleRootPosition(clip, endTime, probeRoot) - origin;
            }
            finally
            {
                Destroy(go);
            }
        }

        /// <summary>
        /// A discontinuity in the concert's own staging that the camera may cut
        /// on. the concert asked for it: a formation key it marked as a hold, a
        /// performer it took out of its shot or put into it, or a switch to a
        /// different motion. ordinary dance movement is not one of these.
        /// </summary>
        public bool PoseHasFormationCut { get; private set; }

        /// <summary>
        /// Why the concert's staging cut on this pose: a held formation key, a
        /// performer entering or leaving the concert's shot, or a switch to a
        /// different motion. it names the concert's own data, never a
        /// distance of our own.
        ///
        /// more than one cause can land on the same pose, so every cause is
        /// kept and the reasons are joined. the first cause to land is the
        /// one that led, so it is first in the list.
        /// </summary>
        public string PoseCutReason { get; private set; } = string.Empty;

        private readonly List<string> poseCutReasons = new List<string>();

        /// <summary>
        /// Records that the concert's staging cut on this pose, and why. a
        /// reason already recorded for this pose is not recorded twice.
        /// </summary>
        private void NoteFormationCut(string reason)
        {
            if (!poseCutReasons.Contains(reason))
            {
                poseCutReasons.Add(reason);
            }

            PoseHasFormationCut = true;
            PoseCutReason = string.Join("+", poseCutReasons);
        }

        /// <summary>
        /// Takes the cut, so the camera acts on it once. the reason stays
        /// readable after the take, so the camera can log what it acted on.
        /// </summary>
        public void ConsumeFormationCut()
        {
            PoseHasFormationCut = false;
        }

        /// <summary>
        /// True when a performer changed place in one frame. This is the only
        /// discontinuity the camera is allowed to cut on. Ordinary movement
        /// never sets it.
        /// </summary>
        public bool PoseHasPerformerTeleport { get; private set; }

        /// <summary>
        /// Records a performer's one-frame place change. The camera cuts on
        /// this because a cut hides the change; smoothing across it would show
        /// the performer teleporting through the shot.
        /// </summary>
        private void NotePerformerTeleport()
        {
            PoseHasPerformerTeleport = true;
        }

        /// <summary>
        /// Takes the performer discontinuity, so the camera cuts on it once.
        /// </summary>
        public void ConsumePerformerTeleport()
        {
            PoseHasPerformerTeleport = false;
        }

        public void ApplyPose()
        {
            if (routine == null || routine.segments.Count == 0 || rig == null)
            {
                return;
            }

            poseHeldThisFrame.Clear();
            PoseHasFormationCut = false;
            PoseHasPerformerTeleport = false;
            PoseCutReason = string.Empty;
            poseCutReasons.Clear();

            // the rendered-frame continuity guard judges sanctioned relocations
            // per frame, so the cut flag starts cleared on every pose
            foreach (var s in ensemble)
            {
                s.rfCutFrame = false;
            }

            // an ensemble cast splits the single timeline across its own clips
            if (ensemble.Count > 0)
            {
                foreach (var slot in ensemble)
                {
                    if (slot.member == null)
                    {
                        continue;
                    }

                    var ci = IndexOfClip(slot.clipName);
                    if (ci < 0 || clips[ci] == null)
                    {
                        continue;
                    }

                    // the concert's own data says whether this performer changed
                    // place in one frame. that is the cut the camera may cut
                    // on, and it is read from the formation track's own
                    // interpolation type rather than from a distance threshold.
                    //
                    // it is read BEFORE the clip is sampled, because the clip
                    // writes the root and the formation's own place is what
                    // the concert cut on.
                    if (FormationCutLandsNow(slot))
                    {
                        NoteFormationCut("held-key");
                        // the concert's own held key is a sanctioned one-frame
                        // relocation, so the rendered-frame continuity guard
                        // lets this frame through instead of pinning her
                        slot.rfCutFrame = true;
                        if (DanceLab.Runtime.Spring.SpringDirector.instance != null) DanceLab.Runtime.Spring.SpringDirector.NotifyCut(slot.slotGroup);
                    }

                    LogFormationCuts(slot);

                    if (placementMode == PlacementMode.ClipRoot)
                    {
                        // the worksheet's stage track is the concert's own staging:
                        // it sets the slot's home and the clip's root track is the
                        // travel on top. sampling the clip after the formation
                        // offset lets the snap check see the clip's own move
                        slot.member.keepClipTravel = true;
                        PoseMemberFromSchedule(slot, clips, ci);
                        ApplyFormationOffset(slot);
                        ClampMemberToRoomLive(slot);
                        continue;
                    }

                    if (placementMode == PlacementMode.AuthoredTrack)
                    {
                        // the composition rule is the dancer's world spot is
                        // the clip's own root plus the concert's formation, so
                        // the clip's root track has to stay alive and the
                        // formation is the slot it rides on
                        slot.member.keepClipTravel = true;
                        PlaceOnAuthoredSpot(slot, (float)routineTime);
                        PoseMemberFromSchedule(slot, clips, ci);
                        EvenOpeningRebase(slot);
                        continue;
                    }
                    if (placementMode == PlacementMode.FixedLane)
                    {
                        // the dancer's own walk is kept, measured from where she
                        // started, so the walk-in and walk-out survive the line
                        slot.member.keepTravelFromStart = true;
                    }
                    else
                    {
                        PlaceOnAuthoredSpot(slot, (float)routineTime);
                    }

                    // every member dances her own schedule, because a concert may
                    // switch one performer's clip while the others keep dancing
                    PoseMemberFromSchedule(slot, clips, ci);

                    if (placementMode == PlacementMode.FixedLane)
                    {
                        // the walk origin is captured once the first pose has been
                        // written, so the travel is measured from her opening spot
                        slot.member.CaptureTravelOrigin();
                        // the clip's opening root offset is taken out of the
                        // skeleton, so the root node carries only the travel
                        // since she started and the lane mark can be where she
                        // began
                        slot.member.ApplyTravelFromStart();
                        PlaceInLane(slot);
                    }
                }

                // the feet are planted in every placement mode. the concert
                // clips carry their own height on the root node, so without
                // the plant the performers float above the floor, which puts
                // them at the top of the frame and crops them.
                PlantFeetAndFacing();

                // the feet-and-facing plant runs after every member's pose and
                // rewrites the wrapper rotation and the floor snap, which moves
                // each child root node in world space: measured on 1081, a held
                // dancer sat up to 0.87 m AWAY from the spot the clamp had just
                // written by the end of the same frame, and the next frame's
                // clip sample pulled her back — the one-frame out-and-back
                // excursion the owner kept rejecting. The held spot is therefore
                // re-asserted as the LAST writer: x/z from the held place, y
                // kept from the plant so the feet stay grounded. A held dancer's
                // rendered body is now exactly where she stands, every frame.
                foreach (var kv in poseHeldThisFrame)
                {
                    var hm = kv.Key;
                    if (hm?.BindRoot == null)
                    {
                        continue;
                    }
                    var hp = hm.BindRoot.position;
                    var hdx = kv.Value.x - hp.x;
                    var hdz = kv.Value.z - hp.z;
                    if (hdx * hdx + hdz * hdz > 1e-8f)
                    {
                        Debug.Log($"[dancelab] POSTPLANT t={routineTime:F4} member={hm.bodyBundleName} " +
                                  $"was=({hp.x:F3},{hp.z:F3}) reasserted=({kv.Value.x:F3},{kv.Value.z:F3})");
                        hm.BindRoot.position = new Vector3(kv.Value.x, hp.y, kv.Value.z);
                    }
                }

                // performers stay separated in BOTH placement modes: the lane's
                // own marks can stack two dancers, and the concert's authored
                // tracks cross (two groups share the same spot mid-song). the
                // separation only nudges bodies apart horizontally and skips
                // anyone the concert has taken off-stage, so it enforces the
                // non-overlap rule without rewriting the staging.
                LogHeldStages("posed");
                RelaxOverlaps();
                LogHeldStages("separated");

                // RENDERED-FRAME CONTINUITY GUARD. The teleport clamp judges
                // every sampling step individually, and its exemption windows
                // (clip-switch seam blend, sustained-demand release, held-key
                // cuts) can swallow a whole burst of steps. A clip with a baked
                // locomotion artifact then delivers a one-frame horizontal hop
                // at the CAPTURE cadence that nobody ever judged: measured on
                // 1050, right1/right2 stepped 0.56 / 0.70 m in ONE 15 fps
                // frame while host and correction stayed frozen and vertical
                // did not move — the owner-visible "very obvious jump". This
                // guard judges the delivered cadence directly, on the rendered
                // body channel, after every placement writer has landed, and
                // sticks anyone over the cap with the same standing-correction
                // idiom as the clamp hold. Global by construction: it knows no
                // song, no slot, no timestamp.
                GuardRenderedFrameContinuity();

                // one row per slot after every placement write has landed, so a
                // teleport in the picture maps to the channel that wrote it
                if (PositioningDebugLog.Enabled)
                {
                    foreach (var slot in ensemble)
                    {
                        if (slot.member == null)
                        {
                            continue;
                        }

                        var host = slot.member.transform.position;
                        var world = slot.member.WorldSpot;
                        var corr = slot.member.RootCorrection;
                        Vector3 body, footL, footR, clipRoot;
                        slot.member.MeasureRenderedPose(out body, out footL, out footR, out clipRoot);
                        float topY, instYaw;
                        slot.member.MeasurePoseExtras(out topY, out instYaw);
                        PositioningDebugLog.Row(
                            routineTime,
                            slot.slotGroup,
                            slot.hasLastShown ? slot.lastShown : (Vector3?)null,
                            slot.visible,
                            slot.concertVisible,
                            host,
                            world,
                            new Vector2(corr.x, corr.z),
                            body,
                            footL,
                            footR,
                            clipRoot,
                            topY,
                            instYaw);
                    }
                }

                lastAppliedRoutineTime = routineTime;
                PoseCount++;
                dirty = false;
                // the resync marked ONE pose: every slot above read the same
                // discontinuity verdict, and the NEXT pose is ordinary
                // playback continuing from the landing time
                seekResyncPending = false;
                return;
            }

            var idx = SegmentIndexAt(routineTime);
            var seg = routine.segments[idx];

            var clipIdx = IndexOfClip(seg.clip);
            if (clipIdx < 0 || clips == null || clips[clipIdx] == null)
            {
                return;
            }

            var clip = clips[clipIdx];
            var clipTime = ClipTime(routine, seg, routineTime);

            if (character != null && character.Animator != null)
            {
                ApplyPoseOnCharacter(clip, seg, (float)clipTime);
                // same one-pose consumption as the ensemble path below
                seekResyncPending = false;
                return;
            }

            SampleInto(clip, clipTime, proxyA, seg.loop);
            ApplyRootOffset(clip, proxyA);

            var blend = style == PlayStyle.Humanized ? TryBlendAcrossSeam(idx, clipTime) : -1f;

            for (var i = 0; i < rig.Length; i++)
            {
                var target = rig[i];
                var src = bonesA[i];
                if (target == null || src == null)
                {
                    continue;
                }

                var rot = src.localRotation;
                var pos = src.localPosition;

                if (blend >= 0f && bonesB[i] != null)
                {
                    var other = bonesB[i];
                    rot = Quaternion.Slerp(other.localRotation, rot, blend);
                    pos = Vector3.Lerp(other.localPosition, pos, blend);
                }

                if (style == PlayStyle.Humanized)
                {
                    rot = Humanize(target.localRotation, rot);
                }

                target.localRotation = mirror ? Mirror(rot) : rot;
                target.localPosition = mirror
                    ? new Vector3(-pos.x, pos.y, pos.z)
                    : pos;
            }

            CopyToCharacter();

            dirty = false;
            // same one-pose consumption as the ensemble path above
            seekResyncPending = false;
        }

        /// <summary>
        /// Retired: the synthetic copy path drifted the stage root. UmaLive's own
        /// Animation-component sampling is used instead.
        /// </summary>
        private void ApplyPoseThroughRig(AnimationClip clip, float clipTime)
        {
            SampleInto(clip, clipTime, proxyA);
            ApplyRootOffset(clip, proxyA);

            if (Mathf.FloorToInt(Time.time) != lastCopyLogSecond)
            {
                lastCopyLogSecond = Mathf.FloorToInt(Time.time);
                var srcHip = FindInDepth(proxyA.transform, "Hip");
                var realHip = FindInDepth(character.Instance.transform, "Hip");
                var srcElbow = FindInDepth(proxyA.transform, "Elbow_L");
                var realElbow = FindInDepth(character.Instance.transform, "Elbow_L");
                if (srcHip != null && realHip != null)
                {
                    var sr = srcHip.localRotation.eulerAngles;
                    var rr = realHip.localRotation.eulerAngles;
                    Debug.Log($"[dancelab] COPYCHECK Hip src=({sr.x:F1},{sr.y:F1},{sr.z:F1}) " +
                              $"real=({rr.x:F1},{rr.y:F1},{rr.z:F1}) " +
                              $"mapped={character.RealNodes.ContainsKey("Position/Hip")}");
                }
                if (srcElbow != null && realElbow != null)
                {
                    var sr = srcElbow.localRotation.eulerAngles;
                    var rr = realElbow.localRotation.eulerAngles;
                    Debug.Log($"[dancelab] COPYCHECK ElbowL src=({sr.x:F1},{sr.y:F1},{sr.z:F1}) " +
                              $"real=({rr.x:F1},{rr.y:F1},{rr.z:F1})");
                }
            }

            for (var i = 0; i < bonesA.Length && i < paths.Length; i++)
            {
                var src = bonesA[i];
                Transform real;
                if (src == null ||
                    !character.RealNodes.TryGetValue(paths[i], out real) || real == null)
                {
                    continue;
                }

                real.localRotation = src.localRotation;
                real.localPosition = src.localPosition;
            }

            if (style == PlayStyle.Humanized)
            {
                character.FilterPose(character.OrderedNodes, followOmega, jerkLimit, snapNext);
                if (snapNext)
                {
                    snapNext = false;
                }
            }

            // mirror lives in the frame flip only; scaling the model again stacks a second mirror
            character.Instance.transform.localScale = Vector3.one;
        }

        /// <summary>
        /// Plays the clip on the real character's own legacy Animation component, which
        /// weighs Unity's own interpolation over the shipped skin rig.
        /// </summary>
        private void ApplyPoseOnCharacter(AnimationClip clip, MotionSegment seg, float clipTime)
        {
            var animator = character.Animator;
            if (animator == null || clip == null)
            {
                return;
            }

            // exactly the uma-live path: enable the clip state, set its time, sample.
            if (!animator.GetClip(clip.name))
            {
                animator.AddClip(clip, clip.name);
            }

            var state = animator[clip.name];
            if (state == null)
            {
                if (!warnedStates.Add(clip.name))
                {
                    warnedStates.Add(clip.name);
                    Debug.LogWarning($"[dancelab] no animation state for clip '{clip.name}'");
                }
                return;
            }

            // the game's own sequencer clamps the animation and repeats only when
            // the worksheet key asks for it, so the state wraps the same way
            animator.wrapMode = WrapMode.Clamp;
            state.wrapMode = seg.loop ? WrapMode.Loop : WrapMode.Clamp;
            state.enabled = true;
            state.weight = 1f;
            state.time = ClipSampleTime(clip, clipTime, seg.loop);
            animator.Sample();
            state.enabled = false;

            // the clip bakes stage locomotion into the Position node and sometimes into
            // the skeleton itself, so plant her immediately after the sample, before
            // anything observes the pose
            character.CancelRootOffset();
            character.HoldGround();

            if (Mathf.FloorToInt(Time.time) != lastLoggedSecond)
            {
                lastLoggedSecond = Mathf.FloorToInt(Time.time);
                var wp = character.Instance.transform.position;
                var rp = character.Instance.transform.localPosition;
                Debug.Log($"[dancelab] ROOTPOS t={routineTime:F2} world=({wp.x:F3},{wp.y:F3},{wp.z:F3}) local=({rp.x:F3},{rp.y:F3},{rp.z:F3})");
                if (character.BindRoot != null)
                {
                    var bp = character.BindRoot.localPosition;
                    var bw = character.BindRoot.position;
                    Debug.Log($"[dancelab] POSNODE t={routineTime:F2} local=({bp.x:F3},{bp.y:F3},{bp.z:F3}) world=({bw.x:F3},{bw.y:F3},{bw.z:F3})");
                }
                var smr = character.Instance.GetComponentInChildren<SkinnedMeshRenderer>();
                if (smr != null)
                {
                    var bb = smr.bounds;
                    Debug.Log($"[dancelab] CHARBOX t={routineTime:F2} center=({bb.center.x:F3},{bb.center.y:F3},{bb.center.z:F3}) size=({bb.size.x:F3},{bb.size.y:F3},{bb.size.z:F3}) inst=({character.Instance.transform.position.x:F3},{character.Instance.transform.position.y:F3},{character.Instance.transform.position.z:F3})");
                }
                var hipNode = FindInDepth(character.Instance.transform, "Hip");
                var elbowNode = FindInDepth(character.Instance.transform, "Elbow_L");
                if (hipNode != null && elbowNode != null)
                {
                    var eh = hipNode.localRotation.eulerAngles;
                    var ee = elbowNode.localRotation.eulerAngles;
                    Debug.Log($"[dancelab] BONECHECK t={Time.time:F2} clip={clip.name} ct={clipTime:F3} " +
                              $"Hip=({eh.x:F1},{eh.y:F1},{eh.z:F1}) ElbowL=({ee.x:F1},{ee.y:F1},{ee.z:F1}) " +
                              $"hipLocalPos=({hipNode.localPosition.x:F3},{hipNode.localPosition.y:F3},{hipNode.localPosition.z:F3})");
                }
            }

            if (style == PlayStyle.Humanized)
            {
                character.FilterPose(character.OrderedNodes, followOmega, jerkLimit, snapNext);
                if (snapNext)
                {
                    snapNext = false;
                }
            }

            character.Instance.transform.localScale = Vector3.one;
        }

        private readonly HashSet<string> warnedStates = new HashSet<string>();
        private int lastLoggedSecond = -1;
        private int lastCopyLogSecond = -1;

        private static Transform FindInDepth(Transform root, string name)
        {
            if (root.name == name)
            {
                return root;
            }
            for (var i = 0; i < root.childCount; i++)
            {
                var found = FindInDepth(root.GetChild(i), name);
                if (found != null)
                {
                    return found;
                }
            }
            return null;
        }

        /// <summary>
        /// Gives every member one lane mark on the practice floor and keeps her on
        /// it. The five marks sit on one line across the room, in the concert's own
        /// left to right order, so every dancer reads separately on screen instead
        /// of stacking up behind each other.
        /// </summary>
        private void LayoutLanes()
        {
            // the lane order is the concert's own, encoded in the slot group
            // names: left2, left1, center, right1, right2
            var order = new List<EnsembleSlot>();
            foreach (var slot in ensemble)
            {
                if (slot.member != null)
                {
                    order.Add(slot);
                }
            }

            order.Sort((a, b) => laneIndex(a.slotGroup).CompareTo(laneIndex(b.slotGroup)));

            // the spacing is the practice room's lane spacing, one step per
            // lane. the walk rides on top of the mark, so the dancer's own
            // walk-in and walk-out still happen and the line stays the room's
            // line.
            foreach (var slot in order)
            {
                MeasureSlotTravel(slot);

                var x = laneSpacing * laneIndex(slot.slotGroup);
                slot.laneMark = new Vector3(x, floorHeight, 0f);
                slot.hasLaneMark = true;
            }

            // the line is centred on the room, so the practice view is the same
            // whichever concert is loaded
            if (order.Count > 0)
            {
                var first = order[0].laneMark.x;
                var last = order[order.Count - 1].laneMark.x;
                var shift = -(first + last) * 0.5f;
                foreach (var slot in order)
                {
                    slot.laneMark = new Vector3(slot.laneMark.x + shift, floorHeight, 0f);
                }
            }
        }

        /// <summary>
        /// Reads how far this member's own clips carry her from where she
        /// started. The clip's root track is the walk, so it is read from the
        /// clip and not from a guessed distance.
        /// </summary>
        private void MeasureSlotTravel(EnsembleSlot slot)
        {
            slot.hasTravel = false;
            slot.travelMin = Vector3.zero;
            slot.travelMax = Vector3.zero;

            var any = false;
            // the walk carries across a seam, so the envelope is the chained
            // one: each segment's own motion rides on top of the ground the
            // previous segments have already covered. the vertical arc stays
            // per segment, because a jump's baseline is its own head.
            var carry = Vector3.zero;
            foreach (var seg in slot.segments)
            {
                var ci = IndexOfClip(seg.clip);
                if (ci < 0 || clips == null || ci >= clips.Length || clips[ci] == null)
                {
                    continue;
                }

                // clip time runs from the segment's head to its head plus the
                // segment's own length, advanced by the segment's speed
                var hz = routine != null ? routine.timelineHz : 60f;
                var speed = seg.speed <= 0f ? 1f : seg.speed;
                var from = seg.head / hz;
                var to = from + seg.length / hz * speed;
                MeasureClipTravel(clips[ci], out var min, out var max, out var end, from, to);
                var minCarried = new Vector3(min.x + carry.x, min.y, min.z + carry.z);
                var maxCarried = new Vector3(max.x + carry.x, max.y, max.z + carry.z);
                if (!any)
                {
                    slot.travelMin = minCarried;
                    slot.travelMax = maxCarried;
                    any = true;
                }
                else
                {
                    slot.travelMin = Vector3.Min(slot.travelMin, minCarried);
                    slot.travelMax = Vector3.Max(slot.travelMax, maxCarried);
                }

                carry = new Vector3(carry.x + end.x, 0f, carry.z + end.z);
            }

            slot.hasTravel = any;
        }

        /// <summary>
        /// Where a lane sits on the practice line, counted from the left. The
        /// order is the concert's own, encoded in the slot group names: left2,
        /// left1, center, right1, right2. Every mark is on the same depth line,
        /// because a staggered row puts the back dancers behind the front ones
        /// and a learner cannot see who is who.
        /// </summary>
        private static int laneIndex(string slotGroup)
        {
            switch (slotGroup)
            {
                case "left2": return -2;
                case "left1": return -1;
                case "center": return 0;
                case "right1": return 1;
                case "right2": return 2;
                default: return 0;
            }
        }

        /// <summary>
        /// Where each member stands right now, lane mark plus the walk she has
        /// made since she started. The lined-up camera frames these, so a dancer
        /// doing her walk-in stays inside the shot without the camera following
        /// her around.
        /// </summary>
        public void CollectLivePlaces(List<Vector3> places)
        {
            if (places == null)
            {
                return;
            }

            places.Clear();
            foreach (var slot in ensemble)
            {
                if (slot.member?.Instance == null)
                {
                    continue;
                }

                // the room renders the whole cast on every frame, so the whole
                // cast sets the shot. the concert's own shot list only picks
                // who the official film was showing, and following it here
                // zoomed the lens onto a subset while the rest of the rendered
                // cast drifted out of the frame.
                var inLane = placementMode == PlacementMode.FixedLane && slot.hasLaneMark;
                var place = inLane
                    ? slot.laneMark + slot.member.TravelFromStart
                    : slot.member.CoreCentre;
                places.Add(place);
            }

            if (places.Count == 0)
            {
                places.Add(Vector3.zero);
            }
        }

        /// <summary>
        /// The lane marks the cast stands on. The lined-up view is fixed and
        /// frames the line, so the marks are the framing and the dancer's own
        /// walk does not pull the view back as she moves.
        /// </summary>
        public void CollectFramingPlaces(List<Vector3> places)
        {
            if (places == null)
            {
                return;
            }

            // the frame covers the line and every place the dancers' own walks
            // can reach. the reach comes from the clips' own root tracks, so the
            // frame is fixed from the first frame and does not pump as a dancer
            // walks.
            places.Clear();
            foreach (var slot in ensemble)
            {
                if (slot.member?.Instance == null)
                {
                    continue;
                }

                var inLane = placementMode == PlacementMode.FixedLane && slot.hasLaneMark;
                var mark = inLane ? slot.laneMark : slot.member.WorldSpot;
                if (!slot.hasTravel)
                {
                    places.Add(mark);
                    continue;
                }

                // the mark plus the walk's own reach, at both ends of the walk
                places.Add(mark + slot.travelMin);
                places.Add(mark + slot.travelMax);
            }

            if (places.Count == 0)
            {
                return;
            }

            framingMin = places[0];
            framingMax = places[0];
            for (var i = 0; i < places.Count; i++)
            {
                framingMin = Vector3.Min(framingMin, places[i]);
                framingMax = Vector3.Max(framingMax, places[i]);
            }

            places.Clear();
            places.Add(framingMin);
            places.Add(framingMax);
        }

        /// <summary>
        /// Holds one member on her lane mark, turned to face the room. The mark
        /// is where she started, so the walk she has made since then rides on
        /// top of it and her walk-in and walk-out still happen.
        /// </summary>
        private void PlaceInLane(EnsembleSlot slot)
        {
            if (!slot.hasLaneMark)
            {
                LayoutLanes();
            }

            // the lane mark is where she began. Her own walk since then rides on
            // the skeleton's root node, which the clip rewrites every frame, so
            // the mark itself never changes and the travel cannot accumulate.
            //
            // N12 Y-channel contract (documented, not changed): the lanes lock
            // is an X/Z lock. This call positions the member on the lane line;
            // the GROUNDED height afterwards belongs to the existing foot plant
            // (PlantFeetAndFacing -> SnapToFloor), whose airtime gating is owned
            // end-to-end by GameCharacter. Nothing in the toggle/seek resync
            // path (ResyncPlacementState) writes ANY position channel, let alone
            // a vertical one, so a vertical air offset added in GameCharacter's
            // jump subsystem passes through lanes mode un-fought. Deliberately
            // left byte-identical for ordinary playback: rewriting the pre-plant
            // height here would change the plant's bounds measurement by less
            // than a centimetre but break the exact-reproduction invariant.
            slot.member.SetWorldPose(slot.laneMark, slot.laneYaw);
            slot.visible = true;
            slot.member.SetVisible(slot.visible);
        }

        /// <summary>
        /// Keeps every performer's feet on the floor and turns her to face the room.
        /// The correction is absolute, so a performer cannot sink or rise over time.
        /// </summary>
        private void PlantFeetAndFacing()
        {
            foreach (var slot in ensemble)
            {
                if (slot.member == null)
                {
                    continue;
                }

                var member = slot.member;

                // the concert clips bake walking into the Position bone, so freezing
                // that node at its first value is what keeps a member on her lane
                member.CancelRootOffset();

                // the concert's own formation track authors each slot's facing, so
                // seed the solver with the rotY key at the current time instead of
                // estimating it from a stride snapshot, which flips mid-step
                if (!slot.laneYawSolved)
                {
                    Vector3 fp; float frot; bool fvis;
                    if (formation != null
                        && !string.IsNullOrEmpty(slot.slotGroup)
                        && formation.HasRotationVariation(slot.slotGroup)
                        && formation.Evaluate(slot.slotGroup, (float)routineTime, out fp, out frot, out fvis))
                    {
                        slot.laneYaw = frot;
                        slot.laneYawSolved = true;
                    }
                    else
                    {
                        // fall back to the prefab's native facing; the concert clips
                        // already carry the correct stage heading, so estimating yaw
                        // from foot vectors only ever corrupts it
                        slot.laneYaw = 0f;
                        slot.laneYawSolved = true;
                    }
                }

                member.Instance.transform.rotation =
                    Quaternion.Euler(0f, slot.laneYaw, 0f);

                // the mark is snapped onto the drawn body, because the baked travel
                // moves the body inside the rig as well as the rig itself. The
                // dancer's own walk is on the skeleton's root node, so the snap
                // target carries it and the drawn body lands on the mark plus
                // the walk she has made since she started.
                //
                // outside the line the concert's own spot is the mark, so the
                // snap must land on the authored place rather than the lane
                var inLane = placementMode == PlacementMode.FixedLane && slot.hasLaneMark;
                var mark = inLane
                    ? slot.laneMark + member.TravelFromStart
                    : member.CurrentSlot;

                // the concert's authored place already sets where the dancer
                // stands, so only her height is corrected here. snapping her
                // sideways as well moved her off the concert's own place.
                member.SnapToFloor(mark, floorHeight, inLane);
            }
        }


        /// <summary>
        /// Places one ensemble member where the concert's own formation track puts
        /// her at this instant. Falls back to her fixed slot when the routine ships
        /// no formation data, so a cast never collapses to the origin.
        /// </summary>
        private void PlaceOnAuthoredSpot(EnsembleSlot slot, float time)
        {
            var member = slot.member;
            if (member?.Instance == null)
            {
                return;
            }

            var host = member.transform;
            var target = member.CurrentSlot;
            var rotY = 0f;
            var visible = true;

            var hasGroup = !string.IsNullOrEmpty(slot.slotGroup);
            var pos = Vector3.zero;
            var found = placementMode == PlacementMode.AuthoredTrack
                        && hasGroup
                        && formation.Evaluate(slot.slotGroup, time, out pos, out rotY, out visible);

            // the formation track's held keys are instant relocations. the game
            // hides them with a camera cut, but the practice camera does not
            // cut, so applying them throws the dancer sideways across the floor.
            // the anchor is therefore only moved by a small frame-local drift:
            // a big change of place is logged and held, and the clip's own root
            // track is the only thing that carries her, which is walking.
            if (found && visible)
            {
                var authored = new Vector3(pos.x, 0f, pos.z);
                if (!slot.hasLastShown)
                {
                    // even-opening experiment: open the rehearsal on the room's
                    // even lane line (where static mode stands) instead of the
                    // concert's scattered authored opening, then let the clip's
                    // own walk and the formation cuts carry her from there.
                    var seed = evenOpeningLineup && slot.hasLaneMark
                        ? openingArrangementCentre + new Vector3(slot.laneMark.x, 0f, slot.laneMark.z)
                        : authored;
                    slot.lastShown = seed;
                    slot.hasLastShown = true;
                    target = seed;
                }
                else
                {
                    target = slot.lastShown;
                    var drift = authored - target;
                    drift.y = 0f;
                    if (drift.magnitude > anchorMaxDrift)
                    {
                        PositioningDebugLog.Event(
                            time,
                            slot.slotGroup,
                            "authored-held",
                            $"dist={drift.magnitude:F2} held=({target.x:F2},{target.z:F2}) " +
                            $"authored=({authored.x:F2},{authored.z:F2})");
                    }
                    else
                    {
                        target += drift;
                        slot.lastShown = target;
                    }
                }
            }
            else if (found)
            {
                // the concert took her out of its shot. the practice room keeps
                // her on her feet at the place she was last seen rather than
                // walking her to the off-camera park spot
                if (!slot.hasLastShown)
                {
                    slot.lastShown = slot.hasLaneMark
                        ? openingArrangementCentre + new Vector3(slot.laneMark.x, 0f, slot.laneMark.z)
                        : target;
                    slot.hasLastShown = true;
                }

                target = slot.lastShown;
            }

            // nobody is ever hidden in the practice room
            slot.visible = true;
            var nowVisible = !found || visible;
            if (nowVisible != slot.concertVisible)
            {
                // the concert put this performer into or took her out of its
                // shot, so the cast in the picture changed in one frame. that
                // is a cut the concert asked for, not ordinary choreography.
                NoteFormationCut("shot-change");
            }

            slot.concertVisible = nowVisible;

            // the prefab carries its own offset inside the member's wrapper,
            // which is not part of the clip's root track. the wrapper is put
            // back by that offset, so the composed world spot is the held place
            // plus the clip's own root, which is her walk.
            var local = member.Instance.transform.localPosition;
            var authoredHost = new Vector3(target.x - local.x, target.y, target.z - local.z);
            member.MoveSlot(target);
            host.position = authoredHost;
            host.rotation = Quaternion.Euler(0f, rotY, 0f);

            // the concert hides a performer outright when she leaves the shot, and
            // every mesh belonging to her has to disappear with her
            member.SetVisible(slot.visible);
        }

        /// <summary>
        /// Even-row opening servo for DANCE_EVEN_OPENING. Measured facts on
        /// 1081 drove this design:
        /// - world = anchor + the clip's own baked root contribution, and every
        ///   concert clip opens somewhere else (left2 +4.4 m, right1 -2.5 m),
        ///   so seeding the anchor alone only SHIFTED the scattered cluster;
        /// - a ONE-SHOT correction lands the body on the row inside its own
        ///   pose but a downstream writer (plant / separation / correction
        ///   reset) undoes it before the frame ends — v5 settled back to the
        ///   scattered opening with corr=(0,0).
        /// A bounded per-frame servo cannot lose that race: every pose it reads
        /// the RENDERED body, steers the anchor by exactly the residual onto
        /// the row, cancels the clip's baked offset through the standing
        /// correction channel (measured against the RAW root, so it is
        /// idempotent and cannot feed back into the snap check), and registers
        /// the spot in poseHeldThisFrame so the post-plant re-assert protects
        /// it. Budget 10 poses, released early once within 2 cm: convergence in
        /// one or two frames is the norm, and it can never latch.
        /// </summary>
        private void EvenOpeningRebase(EnsembleSlot slot)
        {
            if (!evenOpeningLineup || slot.member?.Instance == null)
            {
                return;
            }
            if (slot.evenRowWindow > 0)
            {
                // protection window: re-assert the STORED constant held spot so
                // the feet-and-facing plant cannot shove the landing off the
                // row. Nothing is re-measured here — a constant written once
                // at bake time cannot feed back into an oscillation.
                slot.evenRowWindow--;
                if (slot.member.BindRoot != null)
                {
                    var hp = slot.member.BindRoot.position;
                    var edx = slot.evenRowHeld.x - hp.x;
                    var edz = slot.evenRowHeld.z - hp.z;
                    if (edx * edx + edz * edz > 1e-8f)
                    {
                        slot.member.BindRoot.position =
                            new Vector3(slot.evenRowHeld.x, hp.y, slot.evenRowHeld.z);
                        slot.member.PrevRootWorldPos = slot.member.BindRoot.position;
                        slot.member.HasPrevRootPos = true;
                    }
                }
                if (slot.evenRowWindow == 0)
                {
                    PositioningDebugLog.Event(
                        (float)routineTime,
                        slot.slotGroup,
                        "even-open-bake-done",
                        $"held=({slot.evenRowHeld.x:F2},{slot.evenRowHeld.z:F2}) " +
                        "standing correction carries her from the row onward");
                    // additive publish only (Lane C P1): the opening bake lands --
                    // spring chains absorb the landing.
                    if (DanceLab.Runtime.Spring.SpringDirector.instance != null) DanceLab.Runtime.Spring.SpringDirector.NotifyServoSettle(slot.slotGroup);
                }
                return;
            }
            if (slot.evenRowWindow != -1)
            {
                // baked and released: the one standing correction alone carries
                // her from the row for the rest of the song — exactly the
                // accepted reference's shape (one constant correction standing
                // unchanged for the whole song). Never re-run, never re-writen.
                return;
            }
            if (!slot.hasLaneMark)
            {
                LayoutLanes();
            }
            if (!slot.hasLaneMark)
            {
                return;
            }

            var target = openingArrangementCentre + new Vector3(slot.laneMark.x, 0f, slot.laneMark.z);

            if (slot.member.BindRoot != null)
            {
                // Compose against the CLIP'S OWN RAW ROOT DEMAND for this frame,
                // never against the composed/held position. Measured defect this
                // replaces (1048 seamguard capture): the bake used to measure the
                // RENDERED body and write err = row - body as the standing
                // correction, but the body it measured already carried whatever
                // clamp hold the teleport check had applied moments earlier in
                // the same frame (left2/right2: the clip's own baked opening step
                // of 1.401 m was held, then the bake subtracted the held spot
                // again). The pipeline re-adds the correction on top of every
                // fresh clip sample, so the hold got double-counted: body landed
                // at row - 1.4 m and STAYED there for the whole song — a silent
                // one-frame pop outward of the finished even row.
                //
                // corr := row - raw(0) makes the composition exact by identity:
                // body(0) = raw(0) + corr = row, and every future frame follows
                // body(t) = row + (raw(t) - raw(0)) — the dancer walks her
                // choreography starting FROM the row, with no measurement that a
                // concurrent repair could contaminate. Written once, never
                // rewritten: no feedback path exists (v4's per-frame re-measuring
                // servo oscillated period-2 and collapsed into 5.94 m / 7.04 m
                // teleports when its budget expired).
                var rawNow = slot.member.LastSampledRawRoot;
                var corr = new Vector3(target.x - rawNow.x, 0f, target.z - rawNow.z);
                var moved = new Vector3(target.x, slot.member.BindRoot.position.y, target.z);
                slot.member.BindRoot.position = moved;
                slot.member.SetRootCorrection(corr);
                slot.member.PrevRootWorldPos = moved;
                slot.member.HasPrevRootPos = true;
                slot.evenRowHeld = moved;
                // Two frames of constant re-assert protect the landing from the
                // feet-and-facing plant (the seam pin uses the same window);
                // two frames of frozen travel at the idle opening is invisible.
                slot.evenRowWindow = 2;
                // registered so the post-plant re-assert restores THIS frame's
                // translated spot as the last writer instead of letting the
                // feet-and-facing plant shove her back off the row
                poseHeldThisFrame[slot.member] = moved;

                PositioningDebugLog.Event(
                    (float)routineTime,
                    slot.slotGroup,
                    "even-open-bake",
                    $"raw=({rawNow.x:F3},{rawNow.z:F3}) -> row=({target.x:F2},{target.z:F2}) " +
                    $"corr=({corr.x:F2},{corr.z:F2}) held=({slot.evenRowHeld.x:F2},{slot.evenRowHeld.z:F2})");
            }
        }

        /// <summary>
        /// Concert formations occasionally bring two members to nearly the same
        /// marked spot; spread any pair closer than minDist symmetrically
        /// around their midpoint so everyone stays individually readable.
        ///
        /// the separation acts on the RENDERED bodies (the hips the drawn mesh
        /// actually carries), not on the placement hosts: the hosts can stand
        /// metres apart while the clips' own root tracks compose both dancers
        /// onto the same floor spot (measured on 1048: hosts 6.1 m apart, hips
        /// 0.06 m apart). A host-space check never sees that crossing, so the
        /// shift is written onto each member's root node after the pose is
        /// composed. The clip rewrites that node from its own track every
        /// frame, so the shift is recomputed fresh each frame instead of
        /// carried: when the choreography separates them naturally the shift
        /// falls to zero on its own and no stale offset ever rides along.
        /// </summary>
        private void RelaxOverlaps()
        {
            // 0.7 m between hip centres is roughly one and a half shoulder
            // widths, so two dancers read as clearly separate people without
            // straining the choreography's own close formations.
            const float minDist = 0.7f;
            var separationFired = 0;
            var placed = new List<EnsembleSlot>(ensemble.Count);
            foreach (var s in ensemble)
            {
                // a performer the concert has taken off-stage keeps her spot;
                // pulling her back toward the cast would drag her through the
                // room wall on the way back in
                if (s.member != null && s.member.Instance != null && s.concertVisible)
                {
                    placed.Add(s);
                }
            }

            for (var iter = 0; iter < 8; iter++)
            {
                var moved = false;
                for (var i = 0; i < placed.Count; i++)
                {
                    for (var j = i + 1; j < placed.Count; j++)
                    {
                        var ma = placed[i].member;
                        var mb = placed[j].member;
                        var a = ma.CoreCentre;
                        var b = mb.CoreCentre;
                        var dx = b.x - a.x;
                        var dz = b.z - a.z;
                        var d = Mathf.Sqrt(dx * dx + dz * dz);
                        if (d >= minDist)
                        {
                            continue;
                        }

                        var nx = d > 1e-4f ? dx / d : 1f;
                        var nz = d > 1e-4f ? dz / d : 0f;
                        var push = (minDist - d) * 0.5f;
                        ShiftRootHorizontal(ma, -nx * push, -nz * push);
                        ShiftRootHorizontal(mb, nx * push, nz * push);
                        separationFired++;
                        moved = true;
                    }
                }

                if (!moved)
                {
                    break;
                }
            }

            if (separationFired > 0)
            {
                // one line per frame, not per pair per iteration: the event is
                // the audit trail that the body-space separation acted, and the
                // rendered columns above show how far apart it left them
                PositioningDebugLog.Event(
                    routineTime,
                    "",
                    "separation",
                    $"pairs={separationFired} minDist={minDist:F2}");
            }
        }

        /// <summary>
        /// Moves one member's root node horizontally after her pose has been
        /// composed. Only the root node moves, so the feet stay planted and the
        /// drawn body follows; the shift never survives into the next frame's
        /// clip sample, which is what keeps it from accumulating into a glide.
        /// </summary>
        private static void ShiftRootHorizontal(GameCharacter member, float dx, float dz)
        {
            if (member?.BindRoot == null)
            {
                return;
            }

            var p = member.BindRoot.position;
            member.BindRoot.position = new Vector3(p.x + dx, p.y, p.z + dz);
        }

        /// <summary>
        /// Poses one performer from her own segment schedule, because a concert may
        /// switch one performer's clip while the others keep dancing.
        /// </summary>
        private void PoseMemberFromSchedule(EnsembleSlot slot, AnimationClip[] clipTable, int fallbackIndex)
        {
            if (slot.segments.Count > 0)
            {
                double segClipTime;
                var activeSeg = slot.SegmentAt(routineTime, routine.timelineHz, out segClipTime);
                var sci = IndexOfClip(activeSeg.clip);
                if (sci >= 0 && clipTable[sci] != null)
                {
                    var isNewClip = slot.activeClip != activeSeg.clip;
                    var isNewSegment = isNewClip
                        || slot.activeSegmentHead != activeSeg.head
                        || slot.activeSegmentStart != activeSeg.start;
                    // a seek, a scrub or the routine's own wrap lands mid
                    // schedule, so the walk must be re-derived from where it
                    // starts instead of carried across a gap that was never
                    // played. only a small forward step is continuous playback.
                    // a Seek() marks itself explicitly: a SLOW scrub whose steps
                    // are each under the half-second window would otherwise slip
                    // through as "continuous" and carry a walk across gaps that
                    // were never played, which is exactly the glitchy-scrub
                    // residual state owner subgoal N6 names.
                    var discontinuous = lastAppliedRoutineTime < 0.0
                        || routineTime < lastAppliedRoutineTime
                        || routineTime - lastAppliedRoutineTime > 0.5
                        || seekResyncPending;
                    if (isNewClip)
                    {
                        // across a CONTINUOUS clip switch the body must carry on
                        // from where it stood: the incoming clip's root track
                        // opens at its own value, and without a carry the body
                        // would open somewhere else in one frame and snap back
                        // on the next (the out-and-back blip). the composed
                        // position right before the switch becomes the anchor;
                        // the new clip's first sample turns it into the
                        // correction, so the standing repair rides on top of
                        // the new root exactly as the carry rule requires. a
                        // seek, scrub or wrap leaves the anchor unset, because
                        // those land mid-schedule and the walk is re-derived.
                        if (!discontinuous && slot.member.BindRoot != null)
                        {
                            // the pin target must be where the body ACTUALLY
                            // stood at the end of the previous frame. the raw
                            // BindRoot read can disagree with the rendered spot
                            // (measured 0.47 m on 1081 at t=20.13: the pin then
                            // dragged the dancer to a spot she was never at —
                            // a one-frame snap the owner keeps rejecting).
                            // PrevRootWorldPos is written by the placement pass
                            // at the end of every pose, in the same space the
                            // pin writes, so a switch displaces her by exactly
                            // zero and the new clip carries her from there.
                            slot.seamAnchor = slot.member.HasPrevRootPos
                                ? slot.member.PrevRootWorldPos
                                : slot.member.BindRoot.position;
                            slot.hasSeamAnchor = true;
                        }
                        slot.activeClip = activeSeg.clip;
                        slot.activeFallbackClip = null;
                        // a new clip starts a new root track, so the previous clip's
                        // snap repair must not ride onto it
                        slot.member.ResetRootTracking();
                        // find the planted foot height across the whole new clip
                        // before playback, so a clip that opens in midair keeps
                        // its jump instead of learning the raised pose as the floor
                        // (jump-arc subsystem; no-op unless DANCE_JUMP_ARC=0)
                        slot.member.PrepareStance(clipTable[sci]);
                        // the new clip's root track starts the performer at her
                        // own place in it, so she changes place in one frame.
                        // that is the concert switching her motion, so the
                        // camera cuts with it instead of gliding across the
                        // room to find her.
                        if (slot.hasLastShown)
                        {
                            NoteFormationCut("motion-switch");
                        }
                    }
                    if (isNewSegment || discontinuous)
                    {
                        slot.activeSegmentHead = activeSeg.head;
                        slot.activeSegmentStart = activeSeg.start;
                        if (placementMode == PlacementMode.FixedLane)
                        {
                            // the walk carries across a seam: the new segment's
                            // opening root value becomes the reference and the
                            // walk she has already made stays, so the segment's
                            // motion is added on top of it instead of throwing
                            // her back onto her lane mark
                            var carry = discontinuous
                                ? Vector3.zero
                                : slot.member.TravelFromStart;
                            var hz = routine != null ? routine.timelineHz : 60f;
                            var headRoot = SampleRootPosition(clipTable[sci], activeSeg.head / hz, null, activeSeg.loop);
                            slot.member.ReanchorTravel(headRoot, carry);
                        }
                        else
                        {
                            // outside the line the clip's own root places her,
                            // so a seam starts a fresh measurement as before
                            slot.member.ClearTravelOrigin();
                        }
                    }
                    if (isNewClip)
                    {
                        Debug.Log($"[dancelab] SEGMENT member={slot.member.bodyBundleName} " +
                                  $"t={routineTime:F2} clip={activeSeg.clip} start={activeSeg.start} " +
                                  $"head={activeSeg.head} length={activeSeg.length} speed={activeSeg.speed:F2}");
                    }

                    PoseOnMember(slot.member, clipTable[sci], (float)segClipTime, slot, activeSeg.loop);

                    // the game blends across a clip switch for half a second
                    // (UseSecondMotion), so a segment seam is not a snap: the root
                    // jump at the switch is the blend, not locomotion to repair.
                    // The routine's OWN first pose is not a switch — there is no
                    // previous clip to blend from — yet isNewClip is true there
                    // too (activeClip starts null). Opening the suspension window
                    // on the first pose disarmed the teleport clamp for the whole
                    // opening (measured on 1081 v8: left2's clip raw root jumps
                    // 7.19 m at t=0.133, the suspended clamp let it ride straight
                    // into the body, and she stranded at z=+7 for the rest of the
                    // song). Same rule the seam anchor above already follows: a
                    // discontinuous landing (first pose, seek, scrub, wrap) gets
                    // no blend window.
                    if (isNewClip && !discontinuous)
                    {
                        slot.member.HoldRootAcrossSeam();
                    }

                    return;
                }
            }

            // the unscheduled fallback holds one clip for the whole routine, which
            // is the loop the worksheet would have asked for itself
            var fallbackClip = clipTable[fallbackIndex];
            if (slot.activeFallbackClip != fallbackClip)
            {
                slot.activeFallbackClip = fallbackClip;
                // learn the planted foot height before playback so a fallback
                // clip that opens in midair keeps its jump (jump-arc subsystem;
                // no-op unless DANCE_JUMP_ARC=0). Deliberately NOT touching
                // the root tracker here: the scheduled path already owns the
                // snap-tracker reset at its own clip change, and the frozen
                // ground path must stay byte-identical wherever the subsystem
                // is off or idle.
                slot.member.PrepareStance(fallbackClip);
            }

            PoseOnMember(slot.member, fallbackClip, (float)routineTime, slot, true);
        }

        /// <summary>
        /// Moves the performer onto the concert's own stage spot for this instant.
        /// The stage track is in the concert's stage space, so it is moved onto
        /// the room by the offset between the room's centre and the spot this
        /// slot started from. The stage move is recorded on the slot so the
        /// teleport check can tell a stage move from a snap in the clip.
        /// </summary>
        private void ApplyFormationOffset(EnsembleSlot slot)
        {
            if (slot.member?.Instance == null)
            {
                return;
            }

            Vector3 formPos;
            float formRotY;
            bool formVisible;
            if (string.IsNullOrEmpty(slot.slotGroup)
                || !formation.Evaluate(slot.slotGroup, (float)routineTime, out formPos, out formRotY, out formVisible))
            {
                if (slot.member != null && Time.frameCount % 30 == 0)
                {
                    Debug.Log($"[dancelab] FORM_MISS slot={slot.slotGroup ?? "(null)"} t={routineTime:F2}");
                }
                slot.formationOffset = Vector3.zero;
                slot.hasFormationOffset = false;
                return;
            }

            // the concert's hidden flag means off the camera's perspective, not
            // off stage. The hidden keys collapse to the origin or to a shared
            // mark, so the dancer keeps the last place she was seen at instead of
            // teleporting to that collapse point. The height returns to the
            // floor, because a hidden key never holds a dancer in the air.
            if (!formVisible && slot.hasLastShown)
            {
                var hiddenSpot = new Vector3(formPos.x, 0f, formPos.z);
                if (hiddenSpot.sqrMagnitude <= 0.01f)
                {
                    formPos = new Vector3(slot.lastShown.x, 0f, slot.lastShown.z);
                }
            }

            // the clip has just written its root Position curve onto the node
            // under the instance, so the host carries the stage spot and the
            // clip's root travel rides on top: world = formation(t) + root(t),
            // which is the composition rule measured against the camera track's
            // charaPos ground truth.
            //
            // the clip's root is written absolutely, so the formation offset
            // has to be put back on top of it. without that the concert's own
            // staging was thrown away and the cast stood wherever the clip's
            // root happened to point, which spread the cast far wider than the
            // concert ever staged it.
            // the anchor is held the same way the authored placement holds it:
            // only a small frame-local drift is absorbed, so the concert's held
            // keys cannot throw her across the room and her own clip does the walking
            var stagePosition = new Vector3(formPos.x, 0f, formPos.z);
            if (!slot.hasLastShown)
            {
                slot.lastShown = stagePosition;
                slot.hasLastShown = true;
            }
            else
            {
                var drift = stagePosition - slot.lastShown;
                drift.y = 0f;
                if (drift.magnitude <= anchorMaxDrift)
                {
                    slot.lastShown += drift;
                }
            }

            var held = slot.lastShown;
            slot.member.MoveSlot(held);
            slot.member.transform.position = held;
            slot.formationOffset = held;
            slot.hasFormationOffset = true;

            LogFormationCuts(slot);
        }

        /// <summary>
        /// Logs the change of place the concert asked for by holding a formation
        /// key. A held key is a cut, so the dancer changes place in one frame
        /// instead of travelling, and every cut is written down so the behaviour
        /// can be checked against the log rather than only seen.
        /// </summary>
        private void LogFormationCuts(EnsembleSlot slot)
        {
            if (slot.slotGroup == null || slot.member == null)
            {
                return;
            }

            if (!loggedCutGroups.Add(slot.slotGroup))
            {
                return;
            }

            var cuts = formation.Cuts(slot.slotGroup);
            foreach (var cut in cuts)
            {
                Debug.Log($"[dancelab] CUT member={slot.member.bodyBundleName} group={slot.slotGroup} " +
                          $"frame={cut.frame:F0} t={cut.time:F2} " +
                          $"dist={cut.distance:F3} from=({cut.from.x:F2},{cut.from.z:F2}) " +
                          $"to=({cut.to.x:F2},{cut.to.z:F2}) reason=held-key");
            }

            Debug.Log($"[dancelab] CUTS member={slot.member.bodyBundleName} group={slot.slotGroup} " +
                      $"count={cuts.Count}");
        }

        /// <summary>
        /// True when the concert's own data says a performer changed place in
        /// one frame at this moment.
        ///
        /// the signal is the formation track's own interpolation type. a key
        /// the concert marked as a hold lands the dancer on a new place in one
        /// frame, and a key it marked as a travel glides her there. the concert
        /// says which, so the camera does not need a distance threshold of its
        /// own, and a threshold would cut legitimate travels and glide real
        /// cuts.
        ///
        /// a cut lands on the first frame AT OR AFTER the concert's key time.
        /// the key time rarely falls exactly on a frame, so a window centred
        /// on the key time can fall between two frames and the cut is then
        /// never reported at all. the window is the span since the last
        /// applied pose instead, which is exactly "the cut happened since
        /// the last frame".
        /// </summary>
        private bool FormationCutLandsNow(EnsembleSlot slot)
        {
            if (slot?.slotGroup == null || formation == null)
            {
                return false;
            }

            var time = (float)routineTime;
            var since = (float)Math.Max(0.0, routineTime - lastAppliedRoutineTime);
            var window = Mathf.Max(1f / Mathf.Max(1f, routine.timelineHz), since);
            var cuts = formation.CutsIn(slot.slotGroup, time - window, time);
            return cuts.Count > 0;
        }

        /// <summary>
        /// Returns the concert's next discontinuity within a horizon, together
        /// with the cast the camera will need to hold when it lands. The
        /// concert's own formation track and motion schedule are enough to
        /// know both, so the camera can prepare before the cut instead of
        /// correcting after it.
        /// </summary>
        public bool TryGetUpcomingCut(
            float fromTime,
            float horizon,
            out float cutTime,
            out List<Vector3> castAtCut)
        {
            cutTime = float.MaxValue;
            castAtCut = null;
            if (routine == null || ensemble.Count == 0)
            {
                return false;
            }

            var toTime = fromTime + Mathf.Max(0f, horizon);
            var hasCut = false;

            foreach (var slot in ensemble)
            {
                if (slot?.slotGroup == null)
                {
                    continue;
                }

                var cuts = formation.CutsIn(slot.slotGroup, fromTime, toTime);
                foreach (var cut in cuts)
                {
                    if (cut.time < cutTime)
                    {
                        cutTime = cut.time;
                        hasCut = true;
                    }
                }

                var shotChanges = formation.ShotChangesIn(slot.slotGroup, fromTime, toTime);
                foreach (var change in shotChanges)
                {
                    if (change.time < cutTime)
                    {
                        cutTime = change.time;
                        hasCut = true;
                    }
                }
            }

            foreach (var slot in ensemble)
            {
                if (slot?.segments == null)
                {
                    continue;
                }

                for (var i = 1; i < slot.segments.Count; i++)
                {
                    var previous = slot.segments[i - 1];
                    var current = slot.segments[i];
                    if (current.clip == previous.clip)
                    {
                        continue;
                    }

                    var switchTime = current.start / Mathf.Max(1f, routine.timelineHz);
                    if (switchTime < fromTime || switchTime > toTime)
                    {
                        continue;
                    }

                    if (switchTime < cutTime)
                    {
                        cutTime = switchTime;
                        hasCut = true;
                    }
                }
            }

            if (!hasCut)
            {
                return false;
            }

            CollectPredictedPlaces(cutTime + 1f / 60f, castAtCut);
            return castAtCut != null && castAtCut.Count > 0;
        }

        /// <summary>
        /// Predicts where the concert's visible performers will stand at a
        /// future song time, using the measured composition rule: the
        /// scheduled clip root plus the concert's formation track.
        /// </summary>
        public void CollectPredictedPlaces(float time, List<Vector3> output)
        {
            if (output == null)
            {
                return;
            }

            output.Clear();
            if (routine == null || ensemble.Count == 0)
            {
                return;
            }

            foreach (var slot in ensemble)
            {
                if (slot?.member == null || slot.slotGroup == null)
                {
                    continue;
                }

                var segment = slot.SegmentAt(time, routine.timelineHz, out var clipTime);
                var clipIndex = IndexOfClip(segment.clip);
                if (clipIndex < 0 || clips == null || clipIndex >= clips.Length || clips[clipIndex] == null)
                {
                    continue;
                }

                if (!formation.Evaluate(slot.slotGroup, time, out var formationPosition,
                        out _, out var visible) || !visible)
                {
                    continue;
                }

                var clipRoot = SampleRootPositionCached(
                    clips[clipIndex], (float)clipTime, segment.loop);
                var world = new Vector3(
                    clipRoot.x + formationPosition.x,
                    0f,
                    clipRoot.z + formationPosition.z);
                output.Add(ClampToDanceRoom(world));
            }
        }

        /// <summary>
        /// Keeps the performer inside the dance room after the clip's root
        /// track has run. The worksheet's stage spot is where the slot stands
        /// and the clip's travel rides on top of it, so the room clamp runs on
        /// the composed world position every frame.
        /// </summary>
        private void ClampMemberToRoomLive(EnsembleSlot slot)
        {
            if (slot.member?.BindRoot == null)
            {
                return;
            }

            var root = slot.member.BindRoot;
            var clamped = ClampMemberToRoom(slot.member, root.position);
            if ((clamped - root.position).sqrMagnitude > 0.000001f)
            {
                slot.member.SetRootCorrection(clamped - root.position);
                root.position = clamped;
            }

            slot.visible = true;
            slot.member.SetVisible(true);
        }

        private void PoseOnMember(GameCharacter member, AnimationClip clip, float clipTime, EnsembleSlot slot = null, bool loop = false)
        {
            if (member == null || member.Instance == null || clip == null)
            {
                return;
            }

            // sample straight onto the real prefab: SampleAnimation resolves each
            // curve by transform path, so every bond the clip animates is written
            // regardless of legacy Animation state bookkeeping
            clip.SampleAnimation(member.Instance, ClipSampleTime(clip, clipTime, loop));

            // the clip's own root position for this frame, taken BEFORE the
            // standing repair is added on top. Snap detection measures the
            // clip's step against the previous clip step: measuring the
            // composed position feeds every repair back into the next frame's
            // delta and latches the clamp onto one spot forever.
            var rawRootPos = member.BindRoot != null ? member.BindRoot.position : Vector3.zero;
            // published for consumers that must compose against the clip's own
            // demand (the even-row opening bake) rather than reverse-engineer it
            // from the composed root minus the correction.
            member.LastSampledRawRoot = rawRootPos;

            // a continuous clip switch pins the body where it stood: the
            // composed position captured right before the switch is re-applied
            // as this frame's correction, and the snap check is skipped for the
            // whole window. measured defect: without the pin the teleport clamp
            // reads the new clip's own root opening as a snap and holds twice
            // with opposite corrections — the body flickers metres out and back
            // while the choreography keeps playing (every excursion on 1081).
            // pinning is the owner's rule stated literally: when the position
            // must change at a switch it STICKS, it never pops and returns.
            if (slot != null && slot.hasSeamAnchor && member.BindRoot != null)
            {
                // two frames: the excursion measurements show the paired hold
                // striking the switch frame and the one right after it, so the
                // pin covers both and releases into normal travel behind the
                // standing repair
                const int seamPinWindow = 2;
                if (slot.seamHoldFrames <= 0)
                {
                    slot.seamHoldFrames = seamPinWindow;
                }
                member.SetRootCorrection(slot.seamAnchor - rawRootPos);
                member.BindRoot.position = slot.seamAnchor;
                member.PrevRootWorldPos = slot.seamAnchor;
                member.HasPrevRootPos = true;
                member.PrevRawRootPos = rawRootPos;
                member.HasPrevRawRootPos = true;
                if (slot.hasFormationOffset)
                {
                    member.PrevFormationOffset = slot.formationOffset;
                }
                var pinnedHeld = ClampMemberToRoom(member, slot.seamAnchor);
                if ((pinnedHeld - slot.seamAnchor).sqrMagnitude > 0.000001f)
                {
                    member.SetRootCorrection(pinnedHeld - rawRootPos);
                    member.BindRoot.position = pinnedHeld;
                    member.PrevRootWorldPos = pinnedHeld;
                }
                // the seam pin must survive the feet-and-facing plant like any
                // other hold: the plant rewrites the wrapper rotation and moves
                // the child root in world space (measured up to ~0.5 m on 1081),
                // and an un-re-asserted pinned dancer leaves the seam shifted —
                // the residual 0.4 m jumps the gate still flagged at t=20.2 /
                // 27.13. register the final pinned spot so the post-plant pass
                // re-asserts it as the last writer of the frame.
                poseHeldThisFrame[member] = member.BindRoot.position;
                PositioningDebugLog.Event(
                    routineTime,
                    slot.slotGroup,
                    "seam-pin",
                    $"anchor=({slot.seamAnchor.x:F2},{slot.seamAnchor.z:F2}) " +
                    $"raw=({rawRootPos.x:F2},{rawRootPos.z:F2}) framesLeft={slot.seamHoldFrames}");
                slot.seamHoldFrames--;
                if (slot.seamHoldFrames <= 0)
                {
                    slot.hasSeamAnchor = false;
                }
                member.CancelRootOffset();
                return;
            }

            // the clip wrote the root from its own track, so the correction that
            // repaired an earlier snap is put back on top of it
            if (member.BindRoot != null && member.RootCorrection != Vector3.zero)
            {
                member.BindRoot.position += member.RootCorrection;
            }
            ProbePhase(member, "composed", Vector3.zero, false);

            // teleport clamp: engine-side camera-POV / stage-run snaps bake large
            // root-position jumps into the clip data. Anything above the threshold
            // is a snap, not dance movement, so the jump is repaired with a
            // correction that rides on top of the clip's own root track. Writing
            // the root directly would not hold, because the clip writes it again
            // on the next frame.
            //
            // the worksheet's own stage moves are the concert's staging and are
            // not snaps, so the formation's contribution is taken back out before
            // the jump is measured
            if (member.BindRoot != null)
            {
                // while a clip-switch blend is running the root jump at the seam
                // is the blend, not a snap, so the snap check is suspended and the
                // position is only held inside the room
                var inSeam = member.InSeamBlend;
                var currPos = member.BindRoot.position;
                if (inSeam)
                {
                    member.PrevRootWorldPos = currPos;
                    member.HasPrevRootPos = true;
                    member.PrevRawRootPos = rawRootPos;
                    member.HasPrevRawRootPos = true;
                    if (slot != null && slot.hasFormationOffset)
                    {
                        member.PrevFormationOffset = slot.formationOffset;
                    }

                    var seamHeld = ClampMemberToRoom(member, currPos);
                    if ((seamHeld - currPos).sqrMagnitude > 0.000001f)
                    {
                        member.SetRootCorrection(seamHeld - currPos);
                        member.BindRoot.position = seamHeld;
                        member.PrevRootWorldPos = seamHeld;
                    }

                    member.CancelRootOffset();
                    return;
                }

                if (member.HasPrevRootPos)
                {
                    var delta = Vector3.Distance(member.PrevRootWorldPos, currPos);
                    var stageOffset = new StageOffset();
                    if (slot != null && slot.hasFormationOffset)
                    {
                        stageOffset.Previous = member.PrevFormationOffset;
                        stageOffset.Current = slot.formationOffset;
                        stageOffset.IsSet = true;
                    }

                    // the snap check rides on the clip's OWN raw root step, taken
                    // before any repair correction is added on top. measuring the
                    // composed position feeds every hold's correction back into
                    // the next frame's delta and latches the clamp onto one spot
                    // for the rest of the song (the frozen-dancer defect); the raw
                    // channel is never touched by a correction, so it cannot feed
                    // back. the stage track's own move is taken back out first, so
                    // the concert's staging is not mistaken for a clip snap.
                    var rawClipStep = member.HasPrevRawRootPos
                        ? Vector3.Distance(rawRootPos, member.PrevRawRootPos)
                        : 0f;
                    if (stageOffset.IsSet && member.HasPrevRawRootPos)
                    {
                        rawClipStep = Vector3.Distance(
                            rawRootPos - stageOffset.Current,
                            member.PrevRawRootPos - stageOffset.Previous);
                    }

                    // a real engine snap is a ONE-frame raw jump. a streak of
                    // oversized raw steps is the clip carrying fast travel at a
                    // high sample rate, and the clamp releases instead of pinning
                    // her to the spot forever. the counter decays on calm frames,
                    // so one release does not re-arm into a hitch cycle while the
                    // fast travel is still running: the streak has to fully stop
                    // before the clamp will hold again.
                    var oversized = rawClipStep > teleportClampThreshold;
                    if (oversized)
                    {
                        member.OverThresholdFrames = Math.Min(member.OverThresholdFrames + 1, 64);
                    }
                    else if (member.OverThresholdFrames > 0)
                    {
                        member.OverThresholdFrames -= 1;
                    }
                    var release = oversized && member.OverThresholdFrames >= sustainedDemandReleaseFrames;

                    if (!oversized || release)
                    {
                        if (release)
                        {
                            PositioningDebugLog.Event(
                                routineTime,
                                slot != null ? slot.slotGroup : "",
                                "clamp-release",
                                $"rawStep={rawClipStep:F3} frames={member.OverThresholdFrames} " +
                                $"held=({currPos.x:F2},{currPos.z:F2})");
                            // additive publish only (Lane C P1): the sustained-demand
                            // clamp release relocates the body -- spring chains absorb it.
                            if (DanceLab.Runtime.Spring.SpringDirector.instance != null) DanceLab.Runtime.Spring.SpringDirector.NotifyClampRelease(slot != null ? slot.slotGroup : "");
                        }
                        member.PrevRootWorldPos = currPos;
                        member.HasPrevRootPos = true;
                        if (slot != null && slot.hasFormationOffset)
                        {
                            member.PrevFormationOffset = slot.formationOffset;
                        }
                        member.PrevRawRootPos = rawRootPos;
                        member.HasPrevRawRootPos = true;
                        member.CancelRootOffset();
                        // still clamp the live position: the clip can carry
                        // the root past the room without a per-frame snap
                        var held = ClampMemberToRoom(member, currPos);
                        if ((held - currPos).sqrMagnitude > 0.000001f)
                        {
                            member.SetRootCorrection(held - currPos);
                            member.BindRoot.position = held;
                            currPos = held;
                            member.PrevRootWorldPos = held;
                        }
                        return;
                    }

                    // oversized and not yet sustained: a genuine one-frame snap.
                    // she stays where she was standing, and the correction that
                    // cancels the jump rides on top of the clip's root every frame
                    // from now on, so the clip's later travel still carries her
                    // from that held place. clamping only to the room let an
                    // in-room snap through.
                    //
                    // the repair is computed against the clip's RAW root, not the
                    // composed position: currPos still carries the previous frame's
                    // standing repair re-added above, so holding against it doubles
                    // the correction and pushes the body PAST the held spot — the
                    // next frame recomputes against clean state, flips the sign, and
                    // drags her back (measured on 1081: correction +1.81 m then
                    // -2.24 m across one second, the visible flicker-out-and-back;
                    // the accepted reference absorbs the same baked clip jump with
                    // a body that never leaves the held spot and a correction that
                    // persists unchanged). measuring against the raw channel — which
                    // no correction ever touches — makes the hold idempotent: the
                    // body sticks at exactly the held position and follows the
                    // clip's own travel from there, frame after frame.
                    var before = currPos;
                    var heldSnap = ClampMemberToRoom(member, member.PrevRootWorldPos);
                    var correction = heldSnap - rawRootPos;

                    member.SetRootCorrection(correction);
                    member.BindRoot.position = heldSnap;
                    ProbePhase(member, "hold", heldSnap, true);
                    // unconditional: the post-plant re-assert below is placement
                    // behaviour, not debugging — it must hold without the log on
                    poseHeldThisFrame[member] = heldSnap;
                    Debug.Log($"[dancelab] ROOT_HOLD t={routineTime:F4} member={member.bodyBundleName} rawStep={rawClipStep:F3} delta={delta:F3} " +
                              $"from=({member.PrevRootWorldPos.x:F2},{member.PrevRootWorldPos.z:F2}) " +
                              $"to=({before.x:F2},{before.z:F2}) held=({heldSnap.x:F2},{heldSnap.z:F2}) " +
                              $"correction=({correction.x:F2},{correction.z:F2})");
                    currPos = heldSnap;
                }
                member.PrevRootWorldPos = currPos;
                member.HasPrevRootPos = true;
                member.PrevRawRootPos = rawRootPos;
                member.HasPrevRawRootPos = true;
                if (slot != null && slot.hasFormationOffset)
                {
                    member.PrevFormationOffset = slot.formationOffset;
                }

                // the room is enforced on every frame, not only on snaps: the
                // clip re-applies its baked travel each frame and a single
                // snap repair does not hold against it
                var roomHeld = ClampMemberToRoom(member, currPos);
                if ((roomHeld - currPos).sqrMagnitude > 0.000001f)
                {
                    member.SetRootCorrection(roomHeld - currPos);
                    member.BindRoot.position = roomHeld;
                    member.PrevRootWorldPos = roomHeld;
                }
            }

            member.CancelRootOffset();

            // the lane layout sets the body position itself, so the slot hold would
            // pull her back onto her spawn mark
            if (placementMode != PlacementMode.FixedLane)
            {
                member.HoldGround();
            }

            if (style == PlayStyle.Humanized)
            {
                member.FilterPose(member.OrderedNodes, followOmega, jerkLimit, snapNext);
            }

            {
                var elbow = FindInDepth(member.Instance.transform, "Elbow_L");
                if (elbow != null)
                {
                    var e = elbow.localRotation.eulerAngles;
                    Debug.Log($"[dancelab] MEMBERPOSE clip={clip.name} ct={clipTime:F3} " +
                              $"body={(member.bodyBundleName ?? "?").Substring(member.bodyBundleName.LastIndexOf('/') + 1)} ElbowL=({e.x:F1},{e.y:F1},{e.z:F1})");
                }
            }

            // mirroring is a frame-space flip applied to the rendered output; it
            // must not also negate the model scale, which stacks a second mirror
            // and turns asymmetric poses backwards
            member.Instance.transform.localScale = Vector3.one;
        }

        /// <summary>
        /// RENDERED-FRAME CONTINUITY GUARD. The teleport clamp judges every
        /// sampling step individually, and its exemption windows (clip-switch
        /// seam blend, sustained-demand release, held-key cuts) can swallow a
        /// whole burst of steps. A clip with baked locomotion then delivers a
        /// one-frame horizontal hop at the CAPTURE cadence that nobody ever
        /// judged: measured on 1050, right1/right2 stepped 0.56 / 0.70 m in ONE
        /// rendered frame while host and correction stayed frozen and vertical
        /// did not move — the owner-visible "very obvious jump". This guard
        /// judges the delivered cadence directly and sticks anyone over the cap
        /// with the same standing-correction idiom as the clamp hold: the
        /// repair references the clip's RAW root, which no correction touches,
        /// so the hold cannot feed back. Global by construction — it knows no
        /// song, no slot, no timestamp.
        /// </summary>
        private void GuardRenderedFrameContinuity()
        {
            foreach (var slot in ensemble)
            {
                var member = slot?.member;
                if (member?.BindRoot == null)
                {
                    continue;
                }

                var br = member.BindRoot.position;
                var cur = new Vector2(br.x, br.z);

                // sanctioned movements this guard must never fight:
                // - first rendered frame (no previous spot to be continuous with)
                // - a performer entering or leaving the concert's shot
                // - the concert's own held-key cut landing this frame
                // - this slot's seam PIN actively holding her: that pose path
                //   returns early with the body written exactly onto the anchor,
                //   so continuity there is guaranteed by construction. NOTE:
                //   the game's seam BLEND COUNTER is deliberately NOT an
                //   exemption — it keeps ticking after the pin released, and a
                //   baked clip artifact inside that tail is exactly the hop this
                //   guard exists to catch (measured on 1050 right2: 0.699 m one
                //   rendered frame into a stale blend window).
                // - a seek or wrap: anything larger than the playback step
                var seeked = Math.Abs(routineTime - lastAppliedRoutineTime) > 0.1;
                var visibilityChanged = slot.concertVisible != slot.rfLastVisible;
                if (!slot.hasRfBase || visibilityChanged || seeked || slot.rfCutFrame ||
                    (slot.hasSeamAnchor && slot.seamHoldFrames > 0))
                {
                    slot.rfBase = cur;
                    slot.hasRfBase = true;
                    slot.rfStreak = 0;
                    slot.rfLastVisible = slot.concertVisible;
                    continue;
                }

                var step = Vector2.Distance(slot.rfBase, cur);
                if (step <= renderedFrameMaxStep)
                {
                    slot.rfBase = cur;
                    slot.rfStreak = 0;
                    slot.rfLastVisible = slot.concertVisible;
                    continue;
                }

                slot.rfStreak++;
                slot.rfLastVisible = slot.concertVisible;
                var was = slot.rfBase;

                if (slot.rfStreak >= renderedHoldReleaseFrames)
                {
                    // the demand has been oversized for consecutive rendered
                    // frames: this is the clip carrying fast travel, not a snap.
                    // let her go and re-seed on where she stands now.
                    slot.rfBase = cur;
                    PositioningDebugLog.Event(
                        routineTime,
                        slot.slotGroup,
                        "rf-release",
                        $"step={step:F3} streak={slot.rfStreak} at=({cur.x:F2},{cur.y:F2})");
                    continue;
                }

                // isolated oversized hop: stick her where she stood, with the
                // clamp hold's exact idiom — the repair references the clip's
                // raw root (never touched by corrections, so it cannot latch),
                // and the held spot is registered as the frame's last writer so
                // the feet-and-facing plant cannot undo it.
                var heldSnap = ClampMemberToRoom(member, new Vector3(was.x, br.y, was.y));
                var correction = heldSnap - member.LastSampledRawRoot;
                member.SetRootCorrection(correction);
                member.BindRoot.position = heldSnap;
                member.PrevRootWorldPos = heldSnap;
                member.HasPrevRootPos = true;
                poseHeldThisFrame[member] = heldSnap;
                slot.rfBase = new Vector2(heldSnap.x, heldSnap.z);
                PositioningDebugLog.Event(
                    routineTime,
                    slot.slotGroup,
                    "rf-hold",
                    $"step={step:F3} was=({was.x:F2},{was.y:F2}) " +
                    $"held=({heldSnap.x:F2},{heldSnap.z:F2}) corr=({correction.x:F2},{correction.z:F2})");
            }
        }

        /// <summary>
        /// Members whose teleport clamp held their place on THIS pose frame. The
        /// staged measurements after each placement phase compare the held spot
        /// against what the drawn hip actually reads, so a body displaced by a
        /// later writer (feet plant, overlap separation, skeleton channels) is
        /// attributed to that writer instead of guessed at.
        /// </summary>
        private readonly Dictionary<GameCharacter, Vector3> poseHeldThisFrame =
            new Dictionary<GameCharacter, Vector3>();

        /// <summary>
        /// Where each clamp-held member was pinned THIS pose frame, measured
        /// again after every later placement phase. A held dancer's drawn hip
        /// must stay on her held spot through plant, separation and logging; a
        /// stage where it leaves names the writer that moved her.
        /// </summary>
        private void LogHeldStages(string phase)
        {
            if (!PositioningDebugLog.Enabled || poseHeldThisFrame.Count == 0)
            {
                return;
            }
            foreach (var kv in poseHeldThisFrame)
            {
                var m = kv.Key;
                if (m == null || m.Instance == null)
                {
                    continue;
                }
                Vector3 body, footL, footR, clipRoot;
                m.MeasureRenderedPose(out body, out footL, out footR, out clipRoot);
                var br = m.BindRoot != null ? m.BindRoot.position : Vector3.zero;
                Debug.Log($"[dancelab] HELDSTAGE phase={phase} member={m.bodyBundleName} " +
                          $"held=({kv.Value.x:F3},{kv.Value.z:F3}) " +
                          $"bind=({br.x:F3},{br.z:F3}) body=({body.x:F3},{body.z:F3}) " +
                          $"driftBind={Vector2.Distance(new Vector2(br.x, br.z), new Vector2(kv.Value.x, kv.Value.z)):F3} " +
                          $"driftBody={Vector2.Distance(new Vector2(body.x, body.z), new Vector2(kv.Value.x, kv.Value.z)):F3}");
            }
        }

        /// <summary>
        /// Per-member phase probes inside one member's pose: where the bind
        /// root sits before the clip composes this frame, right after the
        /// teleport clamp wrote its held spot, and at the very end of the pose.
        /// Three points name the writer that displaces a held body instead of
        /// narrowing it down by inference.
        /// </summary>
        private void ProbePhase(GameCharacter member, string phase, Vector3 heldSpot, bool hasHold)
        {
            if (!PositioningDebugLog.Enabled || member == null || member.BindRoot == null)
            {
                return;
            }
            var p = member.BindRoot.position;
            Debug.Log($"[dancelab] PHASEPROBE t={routineTime:F4} phase={phase} member={member.bodyBundleName} " +
                      $"bind=({p.x:F3},{p.z:F3}) corr=({member.RootCorrection.x:F3},{member.RootCorrection.z:F3})" +
                      (hasHold ? $" held=({heldSpot.x:F3},{heldSpot.z:F3})" : ""));
        }

        private int memberPoseLogTick;

        /// <summary>
        /// Writes the same posed locals onto the real prefab nodes by path.
        /// </summary>
        private void CopyToCharacter()
        {
            if (character == null || paths == null || rig == null)
            {
                return;
            }

            for (var i = 0; i < paths.Length && i < rig.Length; i++)
            {
                if (!character.TryResolveNode(paths[i], out var node) || node == null || rig[i] == null)
                {
                    continue;
                }
                node.localRotation = rig[i].localRotation;
                node.localPosition = rig[i].localPosition;
            }
        }

        /// <summary>
        /// When the next segment starts shortly after the current one, blend into it so the
        /// authored seam becomes a smooth crossing instead of a snap.
        /// </summary>
        private float TryBlendAcrossSeam(int index, double clipTime)
        {
            var segs = routine.segments;
            if (index + 1 >= segs.Count || seamBlend <= 0f)
            {
                return -1f;
            }

            var cur = segs[index];
            var next = segs[index + 1];
            var curEnd = (cur.start + cur.length) / routine.timelineHz;
            var lead = curEnd - routineTime;

            if (lead > seamBlend || lead < 0.0)
            {
                return -1f;
            }

            var nextIdx = IndexOfClip(next.clip);
            if (nextIdx < 0 || clips[nextIdx] == null)
            {
                return -1f;
            }

            var nextTime = ClipTime(routine, next, routineTime + lead);
            SampleInto(clips[nextIdx], nextTime, proxyB, next.loop);

            var t = 1f - (float)(lead / seamBlend);
            return Mathf.Clamp01(Mathf.SmoothStep(0f, 1f, t));
        }

        /// <summary>
        /// Turns the authored motion into something a human can follow. Two stages run on
        /// the fixed step so the result is identical in the player and in the offline
        /// metric: a critically damped follow that removes the snap, then a per joint
        /// velocity cap that keeps the fast accents inside a followable range.
        /// </summary>
        private Quaternion Humanize(Quaternion current, Quaternion target)
        {
            if (snapNext)
            {
                snapNext = false;
                return target;
            }

            var dt = (float)FixedStep;

            // critically damped follow
            var omega = followOmega;
            var alpha = 1f - Mathf.Exp(-omega * dt);
            var followed = Quaternion.Slerp(current, target, alpha);

            // per joint velocity cap
            var maxStep = jerkLimit * dt;
            var angle = Quaternion.Angle(current, followed);
            if (angle <= maxStep || maxStep <= 0f)
            {
                return followed;
            }
            return Quaternion.Slerp(current, followed, maxStep / angle);
        }

        private void SampleInto(AnimationClip clip, double time, GameObject target, bool loop = false)
        {
            clip.SampleAnimation(target, ClipSampleTime(clip, (float)time, loop));
        }

        /// <summary>
        /// The game places the dancer at a stage offset. The practice view wants the dancer
        /// standing at the origin, so the root's opening translation is cancelled while its
        /// relative movement over the routine is kept.
        /// </summary>
        private void ApplyRootOffset(AnimationClip clip, GameObject proxy)
        {
            if (!rootOffsets.ContainsKey(clip.name))
            {
                var probe = proxy.transform.Find(RootBone);
                if (probe == null)
                {
                    rootOffsets[clip.name] = Vector3.zero;
                }
                else
                {
                    clip.SampleAnimation(proxy, 0.0f);
                    rootOffsets[clip.name] = probe.localPosition;
                }
            }

            var root = proxy.transform.Find(RootBone);
            if (root != null)
            {
                root.localPosition = root.localPosition - rootOffsets[clip.name];
            }
        }

        /// <summary>Destroys a helper object in both play mode and editor tooling.</summary>
        private static void Dispose(UnityEngine.Object obj)
        {
            if (obj == null)
            {
                return;
            }
            if (Application.isPlaying)
            {
                Destroy(obj);
            }
            else
            {
                DestroyImmediate(obj);
            }
        }

        private int IndexOfClip(string name)
        {
            if (clips == null)
            {
                return -1;
            }
            var needle = name == null ? "" : name.ToLowerInvariant();
            for (var i = 0; i < clips.Length; i++)
            {
                if (clips[i] != null && clips[i].name != null &&
                    clips[i].name.ToLowerInvariant() == needle)
                {
                    return i;
                }
            }
            return -1;
        }

        private static Quaternion Mirror(Quaternion q)
        {
            return new Quaternion(-q.x, q.y, q.z, q.w);
        }
    }
}
