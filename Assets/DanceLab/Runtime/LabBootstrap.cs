using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>Loads the routine bank and drives the routine driver, feeding local keyboard ui.</summary>
    public sealed class LabBootstrap : MonoBehaviour
    {
        public RoutineDriver driver;
        public Camera labCamera;

        /// <summary>
        /// Scroll-wheel zoom factor; 1 is the auto-framed view. Reached with
        /// SHIFT+wheel: the plain wheel dials the absolute composed elevation
        /// instead (see screenTiltTargetDeg), and this keeps the historic
        /// pull-in/pull-out for captures and for learners who want it.
        /// </summary>
        public float zoomFactor = 1f;

        /// <summary>
        /// The dialled ABSOLUTE composed-elevation target, in degrees above
        /// the horizon (owner goals N3/N4). NULL means OFF - the framing mode's
        /// own native angle frames the shot and every capture and build that
        /// never dials a tilt renders byte-identically to before. Once dialled
        /// (plain mouse wheel, or DANCE_TILT at startup) the target REPLACES
        /// the mode's native elevation instead of stacking an offset on it,
        /// survives camera mode switches, and the wheel band itself names the
        /// view the learner gets.
        /// </summary>
        private float? screenTiltTargetDeg;

        /// <summary>True once a tilt has been dialled in or seeded.</summary>
        private bool ScreenTiltArmed => screenTiltTargetDeg.HasValue;

        /// <summary>
        /// The tilt band the wheel may dial into, in degrees, as ABSOLUTE
        /// composed elevations (owner goal N4): the floor sits one degree
        /// above level - low enough for the flat front-on, eye-height read of
        /// the formation, high enough that LookAt never meets the world up
        /// head-on - and the ceiling sits one degree below the zenith, where
        /// the top-down read of the formation lives. The band spans the whole
        /// safe range, so both flat extremes are wheel-reachable from every
        /// mode; the old offset-over-native scheme could not promise either.
        /// </summary>
        private const float kMinScreenTiltDeg = 1f;
        private const float kMaxScreenTiltDeg = 89f;

        /// <summary>The tilt currently composed: the dialled target clamped
        /// into the band, or zero when no tilt is dialled.</summary>
        private float EffectiveScreenTiltDeg()
        {
            if (!screenTiltTargetDeg.HasValue)
            {
                return 0f;
            }

            return Mathf.Clamp(
                screenTiltTargetDeg.Value, kMinScreenTiltDeg, kMaxScreenTiltDeg);
        }

        /// <summary>
        /// Moves the dialled elevation target by one wheel step. The first
        /// step of a session baselines from the elevation the lens already
        /// composes to, so engaging the tilt never snaps the picture; after
        /// that each notch steps the FINAL composed elevation, in whole degrees
        /// per notch, and the band clamps it. Scrolling past a band edge while
        /// already there changes nothing, so the tilt stays disarmed at rest.
        /// </summary>
        private void StepScreenTiltTarget(float wheel)
        {
            var delta = wheel * tiltWheelDegrees;
            if (!screenTiltTargetDeg.HasValue)
            {
                var baseline = Mathf.Clamp(
                    CurrentComposedElevationDeg(), kMinScreenTiltDeg, kMaxScreenTiltDeg);
                var stepped = Mathf.Clamp(baseline + delta, kMinScreenTiltDeg, kMaxScreenTiltDeg);
                if (Mathf.Approximately(stepped, baseline))
                {
                    // the gesture pushed against the band edge the lens is
                    // already at: nothing moved, so nothing is dialled
                    return;
                }

                screenTiltTargetDeg = stepped;
                return;
            }

            screenTiltTargetDeg = Mathf.Clamp(
                screenTiltTargetDeg.Value + delta, kMinScreenTiltDeg, kMaxScreenTiltDeg);
        }

        /// <summary>Degrees of tilt per scroll-wheel unit (one notch is about
        /// 0.1 of an axis unit, so the default lands near 3 degrees per notch
        /// and the whole 88-degree band takes roughly 29 notches). The step is
        /// applied to the ABSOLUTE composed-elevation target, so each notch
        /// moves the FINAL picture by exactly this much.</summary>
        private static readonly float tiltWheelDegrees = EnvFloat("DANCE_TILT_WHEEL_DEG", 30f);

        // --- free camera ---------------------------------------------------
        // the user's own viewpoint: spherical coordinates around the cast's
        // centre, seeded from the live camera pose on entry so the hand-off
        // never snaps, and never fought by an auto-fit.
        private float freeYawDeg;
        private float freePitchDeg;
        private float freeDistance;
        private bool freeSeeded;
        private bool freeDragging;
        private Vector2 freeLastMouse;
        private const float kFreeDragDegreesPerPixel = 0.15f;
        private const float kFreeMinDistance = 2f;
        private const float kFreeMaxDistance = 60f;

        /// <summary>Metres the free orbit dollies per scroll-wheel unit with
        /// Shift held: one notch (about 0.1 of an axis unit) moves the lens
        /// roughly 0.4 m, which spans the practice room in a few dozen
        /// notches.</summary>
        private const float kFreeDollyMetresPerWheelUnit = 4f;

        /// <summary>The shallowest the free orbit may dip below the cast's own
        /// level: enough for the owner's "under-ish" view, short of flipping
        /// under the floor.</summary>
        private const float kFreeMinPitchDeg = -10f;

        /// <summary>The steepest the free orbit may climb: short of the zenith,
        /// where the orbit's up vector degenerates.</summary>
        private const float kFreeMaxPitchDeg = 85f;

        /// <summary>
        /// How far above the floor the fixed practice camera sits. The raised
        /// view is what tells a dancer who is in front and who is behind, which
        /// a flat view from the audience cannot show.
        /// </summary>
        public float cameraHeight = 4.5f;

        private Dictionary<string, AnimationClip> clips;
        private List<Routine> routines;
        private int routineIndex;
        private string[] rigPaths;
        private Transform dancer;
        private Transform roomRoot;
        private readonly List<GameCharacter> castMembers = new List<GameCharacter>();
        private LauncherSelection pendingSelection;
        private InstrumentalPlayer musicPlayer;

        /// <summary>
        /// True while the capture path is driving the song clock itself, so the
        /// runtime update path leaves the music alone.
        /// </summary>
        private bool captureDriving;
        private CastBlob runtimeCast;
        private int runtimeMusicId;
        private bool runtimeRoutineReady;

        /// <summary>The installed concert worksheet's own stage positions, per slot.</summary>
        private System.Collections.Generic.List<List<FormationOffset>> runtimeWorksheetOffsets;

        /// <summary>The installed concert worksheet's own camera track.</summary>
        private CameraTrack runtimeWorksheetCamera;

        /// <summary>How the practice room frames the stage.</summary>
        public enum CameraMode
        {
            /// <summary>A fixed frontal view that keeps the whole cast in frame.</summary>
            Static,

            /// <summary>A fixed view that pans sideways with the cast.</summary>
            LockPan,

            /// <summary>The concert's own authored camera track.</summary>
            Concert,

            /// <summary>
            /// Frames the five dancers' bounding box every frame, so the
            /// formation movement is visible and the camera follows the group.
            /// </summary>
            Dynamic,

            /// <summary>
            /// The user's own viewpoint. Mouse-drag orbits around the cast's
            /// centre; nothing auto-fits while this mode runs. Entering from
            /// any other mode seeds the orbit from the current camera pose, so
            /// the hand-off does not snap.
            /// </summary>
            Free,
        }

        // the settled product default is the dynamic cast-following framing;
        // DANCE_CAM and the in-app camera toggle (key C) override it
        private CameraMode cameraMode = CameraMode.Dynamic;

        /// <summary>The point the camera frames, which is the dance room's centre.</summary>
        private Vector3 cameraFocus = Vector3.zero;

        /// <summary>
        /// The point the active framing actually aims the lens at, written by
        /// every framing path. The screen tilt orbits the camera around it, so
        /// the pivot has to be the real aim point and not the room-centre proxy
        /// (the dynamic camera's aim follows the cast while cameraFocus lags).
        /// </summary>
        private Vector3 cameraAimPoint = new Vector3(0f, 0.9f, 0f);

        /// <summary>True while a deterministic capture owns the camera framing.</summary>
        public bool cameraOwnedByCapture;

        private void Awake()
        {
            // the launcher probes the viewer with -dumpicons on first run to export
            // jacket/portrait art so UmaLauncher's UI can show them.
            foreach (var arg in System.Environment.GetCommandLineArgs())
            {
                if (arg == "-dumpicons")
                {
                    DumpIcons();
                    Application.Quit();
                    return;
                }
            }

            // headless capture prioritises throughput over fidelity: cheapest
            // shadows, no aa, lowest anisotropic level, smallest render scale
            QualitySettings.shadows = ShadowQuality.Disable;
            QualitySettings.antiAliasing = 0;
            QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable;
            QualitySettings.realtimeReflectionProbes = false;
            Application.targetFrameRate = 60;

            // Open the window at the primary display's native resolution,
            // maximised-windowed, so the practice view is big and sharp
            // instead of a small default box. An external harness that pins
            // the size (the headless capture rig passes -screen-width /
            // -screen-height, or sets the capture env) keeps its own size and
            // stays ordinary windowed, so capture frames never change.
            if (!CommandLineSpecifiesResolution() && !CaptureHarnessActive())
            {
                ApplyNativeResolution();
            }
            else
            {
                Screen.fullScreenMode = FullScreenMode.Windowed;
            }

            // audio listener required for any AudioSource to produce sound
            if (FindObjectOfType<AudioListener>() == null)
            {
                var go = new GameObject("AudioListener");
                go.AddComponent<AudioListener>();
            }

            // per-frame positioning log for teleport debugging, off unless
            // DANCE_POS_LOG names a file
            PositioningDebugLog.Configure();

            RigFactory.LoadRestPose(Resources.Load<TextAsset>("dance/rest_pose"));

            LoadLibrary();
            LoadBank();
            ApplyLauncherSelection();
            SelectRoutineFromEnvironment();

            var rootGo = new GameObject("Dancer");
            dancer = rootGo.transform;
            rigPaths = BuildRig(dancer);

            if (driver == null)
            {
                driver = rootGo.AddComponent<RoutineDriver>();
            }

            var table = CollectClips();

            // an ensemble routine brings its own cast, each member on its own body
            // bundle and its own motion clip, so the single character stands aside
            var cast = runtimeCast ?? LoadCast(routines[routineIndex]);
            if (cast != null && cast.members.Length > 0)
            {
                driver.character = null;
                LoadFormation(routines[routineIndex]);
                SpawnCast(cast);
                driver.Configure(routines[routineIndex], table, dancer, rigPaths);
                LoadEnsembleClips(cast, table);
                ApplyStartupOverrides();
                StartMusic(routines[routineIndex]);
                AimCameraAtCast();
                ReportCastLayout();
                MaybeBeginSongTimeCapture();
                return;
            }

            var character = rootGo.AddComponent<GameCharacter>();
            var loaded = character.Load();
            if (!loaded)
            {
                BoneProxyBuilder.Build(dancer, rigPaths);
            }

            driver.character = loaded ? character : null;

            if (loaded)
            {
                // prefer the game's own motion clips: their bindings match the shipped
                // prefab exactly, unlike the reconstructed ones
                var wanted = new List<string>();
                foreach (var s in routines[routineIndex].segments)
                {
                    if (!wanted.Contains(s.clip))
                    {
                        wanted.Add(s.clip);
                    }
                }
                var gameClips = character.LoadSongClips(wanted);
                if (gameClips.Count > 0)
                {
                    // the decoded clips carry the routine's choreography, so they win;
                    // the shipped clip for the same name is only the rest pose and stays
                    // as a fallback for anything we did not decode
                    var merged = new List<AnimationClip>(table);
                    foreach (var kv in gameClips)
                    {
                        var existing = System.Array.Find(table, c => Normalize(c.name) == Normalize(kv.Key));
                        if (existing == null)
                        {
                            merged.Add(kv.Value);
                        }
                    }
                    table = merged.ToArray();
                }
            }

            driver.Configure(routines[routineIndex], table, dancer, rigPaths);

            if (loaded)
            {
                character.MapRealNodes(rigPaths);
                foreach (var clip in table)
                {
                    character.BindClip(clip);
                }
            }

            ApplyStartupOverrides();
            StartMusic(routines[routineIndex]);

            ReportRigBounds();
            EnsureCamera(dancer);
            MaybeBeginSongTimeCapture();
        }

        private void StartMusic(Routine routine)
        {
            // parse song id from routine id, e.g. "1004_1st" -> 1004
            var parts = routine.id.Split('_');
            if (parts.Length == 0 || !int.TryParse(parts[0], out var songId) || songId <= 0)
            {
                Debug.LogWarning($"[dancelab] routine id '{routine.id}' has no parseable song id, no music");
                return;
            }

            var musicGo = new GameObject("MusicPlayer");
            musicGo.transform.SetParent(transform, false);
            musicPlayer = musicGo.AddComponent<InstrumentalPlayer>();
            musicPlayer.songId = songId;
            musicPlayer.dataRoot = ResolveDataRoot();

            // the dance waits for the bank: the routine clock is held at zero
            // until the decode lands, so the first step lands on the first
            // audio sample instead of running ahead of a bank that is still
            // loading.
            if (driver != null)
            {
                driver.holdForMusic = true;
            }

            musicPlayer.Ready += OnMusicReady;
            musicPlayer.Failed += OnMusicFailed;
            musicPlayer.PlayFrom(0f);
            Debug.Log($"[dancelab] music starting for song {songId}, dance held until the bank is ready");
        }

        /// <summary>
        /// Puts the music on a song time. The capture path drives the routine by
        /// hand with the routine paused, so it calls this for every frame it
        /// writes instead of relying on the runtime update path.
        /// </summary>
        public void SyncMusicTo(double songTime)
        {
            if (musicPlayer == null || driver == null || driver.holdForMusic)
            {
                return;
            }

            // the capture steps the routine by hand, so its song time is the
            // authority. the update path would otherwise pull the clock back to
            // the routine's own time on every rendered frame and the two would
            // fight over it
            captureDriving = true;
            musicPlayer.SetSongTimeExact(songTime);
        }

        /// <summary>
        /// The audio's own song position against the routine's, for the capture
        /// log. the capture steps the routine by hand, so this is the number
        /// that says whether the frame and the audio agree.
        /// </summary>
        public string CaptureSyncLine(double songTime)
        {
            if (musicPlayer == null)
            {
                return "";
            }

            var drift = musicPlayer.AudioTime - (float)songTime;
            return $"[dancelab] CAPSYNC frame_time={songTime:F4} audio={musicPlayer.AudioTime:F4} " +
                   $"drift={drift:F4} ready={musicPlayer.Clip != null} bankLen={musicPlayer.ClipLength:F3}";
        }

        /// <summary>
        /// Releases the dance once the bank has decoded, and anchors the audio to
        /// the routine clock so the two start together.
        /// </summary>
        private void OnMusicReady(bool ready)
        {
            if (!ready)
            {
                return;
            }

            if (driver != null)
            {
                driver.holdForMusic = false;
            }

            if (musicPlayer != null)
            {
                musicPlayer.SetSongTime(driver != null ? (float)driver.RoutineTime : 0f);
            }

            Debug.Log($"[dancelab] dance released, music anchored at " +
                      $"{(driver != null ? driver.RoutineTime : 0.0):F2}s");
        }

        /// <summary>
        /// The bank could not be decoded, so the dance runs on its own clock
        /// rather than waiting for audio that will never arrive.
        /// </summary>
        private void OnMusicFailed(string reason)
        {
            if (driver != null)
            {
                driver.holdForMusic = false;
            }

            Debug.LogWarning($"[dancelab] music unavailable, dance continues without audio: {reason}");
        }

        // starts the deterministic song-time capture when DANCE_CAP_LEN is set
        private void MaybeBeginSongTimeCapture()
        {
            if (SongTimeCapture.Begin(this) != null)
            {
                Debug.Log("[dancelab] song-time capture engaged");
            }
        }

        /// <summary>Logs every member's world and screen-projected position once.</summary>
        private void ReportCastLayout()
        {
            if (labCamera == null)
            {
                return;
            }

            foreach (var slot in driver.ensemble)
            {
                if (slot.member?.Instance == null)
                {
                    continue;
                }
                var smr = slot.member.Instance.GetComponentInChildren<SkinnedMeshRenderer>();
                var wp = smr != null ? smr.bounds.center : slot.member.Instance.transform.position;
                var sp = labCamera.WorldToScreenPoint(wp);
                Debug.Log($"[dancelab] LAYOUT clip={slot.clipName} world=({wp.x:F3},{wp.y:F3},{wp.z:F3}) screen=({sp.x:F0},{sp.y:F0})");
            }
        }

        /// <summary>Reads the cast resource a routine points at, if it has one.</summary>
        private CastBlob LoadCast(Routine routine)
        {
            if (routine == null || string.IsNullOrEmpty(routine.castResource))
            {
                return null;
            }

            var asset = Resources.Load<TextAsset>("dance/" + routine.castResource);
            if (asset == null)
            {
                Debug.LogWarning($"[dancelab] cast resource '{routine.castResource}' not found");
                return null;
            }

            var blob = JsonUtility.FromJson<CastBlob>(asset.text);
            if (blob != null)
            {
                Debug.Log($"[dancelab] cast loaded: {blob.members.Length} members from {routine.castResource}");
            }
            return blob;
        }

        /// <summary>
        /// Resolves the body prefab a performer wears, preferring the character's own
        /// race costume so the whole cast shares one outfit style while keeping their
        /// own colour. Falls back to the concert's dress when the install lacks one.
        /// </summary>
        private string ResolveCostumeBody(CastMemberDef def)
        {
            var dataRoot = ResolveDataRoot();
            var masterPath = System.IO.Path.Combine(dataRoot, "master", "master.mdb");
            var metaPath = System.IO.Path.Combine(dataRoot, "meta");

            try
            {
                using (var db = GameMasterDb.Reader.Open(masterPath))
                using (var meta = GameMetaReader.MetaDb.Open(metaPath))
                {
                    if (db == null || meta == null)
                    {
                        return def.bodyBundle;
                    }

                    var raceDress = CostumeResolver.RaceDressFor(db, def.charaId, def.dressId);
                    var choice = CostumeResolver.Resolve(db, meta, def.charaId, raceDress);
                    if (choice == null)
                    {
                        choice = CostumeResolver.Resolve(db, meta, def.charaId, def.dressId);
                    }

                    if (choice != null)
                    {
                        Debug.Log($"[dancelab] member {def.charaId} wears dress {raceDress}: {choice.Value.bundle}");
                        return choice.Value.bundle;
                    }

                    return def.bodyBundle;
                }
            }
            catch (System.Exception error)
            {
                Debug.LogWarning($"[dancelab] costume lookup failed for member {def.charaId}: {error.Message}");
                return def.bodyBundle;
            }
        }

        /// <summary>Returns a copy of a cast member wearing a different dress.</summary>
        private static CastMemberDef WithDress(CastMemberDef def, int dressId)
        {
            var copy = new CastMemberDef
            {
                positionId = def.positionId,
                charaId = def.charaId,
                bodyBundle = def.bodyBundle,
                dressId = dressId,
                color = def.color,
                sequenceIndex = def.sequenceIndex,
                clip = def.clip,
                slotGroup = def.slotGroup,
                fallbackX = def.fallbackX,
                fallbackZ = def.fallbackZ,
                segments = def.segments,
            };
            return copy;
        }

        /// <summary>
        /// Spawns each cast member from its own game body bundle and lays them out
        /// inline, facing the camera.
        /// </summary>
        private void SpawnCast(CastBlob cast)
        {
            var room = new GameObject("DanceRoom");
            roomRoot = room.transform;


            foreach (var def in cast.members)
            {
                // the launcher's pick overrides the shipped dress for a matched performer
                var dressId = def.dressId;
                if (pendingSelection != null)
                {
                    foreach (var pick in pendingSelection.slots)
                    {
                        if (pick.chara_id == def.charaId && pick.dress_id > 0)
                        {
                            dressId = pick.dress_id;
                            Debug.Log($"[dancelab] member {def.charaId} takes launcher dress {dressId}");
                            break;
                        }
                    }
                }

                var tuned = dressId != def.dressId ? WithDress(def, dressId) : def;

                var go = new GameObject("Member_" + tuned.charaId);
                go.transform.SetParent(roomRoot, false);
                go.transform.position = new Vector3(tuned.fallbackX, 0f, tuned.fallbackZ);

                var member = go.AddComponent<GameCharacter>();
                member.characterId = tuned.charaId;
                member.bodyBundleName = ResolveCostumeBody(tuned);
                member.useOutfitTint = true;
                member.outfitTint = ParseHex(def.color);

                if (!member.Load())
                {
                    Debug.LogWarning($"[dancelab] member {def.charaId} body missing: {def.bodyBundle}");
                    continue;
                }

                // the prefab sits on the game's own stage height, so bring her down
                // to the room floor and keep her feet there
                member.Instance.transform.localPosition = Vector3.zero;

                // some prefabs carry their own lateral offset, so recentre the
                // rendered body on the slot it was given
                var smr = member.Instance.GetComponentInChildren<SkinnedMeshRenderer>();
                if (smr != null)
                {
                    var bodyCentre = smr.bounds.center.x;
                    var offset = bodyCentre - go.transform.position.x;
                    go.transform.position = new Vector3(
                        go.transform.position.x - offset,
                        go.transform.position.y,
                        go.transform.position.z);
                    Debug.Log($"[dancelab] member {def.charaId} recentred by {offset:F3} m");
                }

                castMembers.Add(member);
                member.SetSlot(go.transform.position);
                var slot = new RoutineDriver.EnsembleSlot
                {
                    member = member,
                    clipName = def.clip,
                    slotGroup = def.slotGroup,
                };

                // a concert may switch one performer's clip while the others keep
                // dancing, so every member carries its own segment schedule
                if (def.segments != null)
                {
                    slot.segments.AddRange(def.segments);
                }

                driver.ensemble.Add(slot);
                Debug.Log($"[dancelab] member {def.charaId} spawned at x={def.fallbackX:F3} " +
                          $"slot={def.slotGroup} clip={def.clip} segs={slot.segments.Count}");
            }
        }


        /// <summary>
        /// Loads the concert's authored stage placement track, which is what puts each
        /// performer in the right place at the right moment.
        /// </summary>
        private void LoadFormation(Routine routine)
        {
            // a concert built from the install carries the game's own stage
            // positions, which replace the shipped track
            if (runtimeWorksheetOffsets != null && runtimeWorksheetOffsets.Count > 0)
            {
                driver.formation.LoadWorksheetOffsets(runtimeWorksheetOffsets, routine.timelineHz);
                driver.cameraTrack = runtimeWorksheetCamera;

                // the tracked character's height in the game's world is the stage
                // base on elevated stages; dancers and camera both drop it so the
                // lab floor and the authored framing share one y=0
                var stageBase = 0f;
                if (runtimeWorksheetCamera != null && runtimeWorksheetCamera.positions.Count > 0)
                {
                    // the camera keys' charaPos is the tracked character's world
                    // position, which carries the stage height; the lab floor sits
                    // at y=0 so both camera and dancers drop it
                    stageBase = runtimeWorksheetCamera.positions[0].charaPos.y;
                    if (stageBase == 0f)
                    {
                        // a concert whose first camera key does not carry the
                        // height (base 0 keys store zero); take the first key
                        // that does
                        foreach (var key in runtimeWorksheetCamera.positions)
                        {
                            if (key.charaPos.y != 0f)
                            {
                                stageBase = key.charaPos.y;
                                break;
                            }
                        }
                    }
                    runtimeWorksheetCamera.stageHeight = stageBase;
                    driver.stageHeightOffset = stageBase;
                }

                for (var ci = 0; ci < runtimeWorksheetCamera.positions.Count && ci < 4; ci++)
                {
                    var ck = runtimeWorksheetCamera.positions[ci];
                    Debug.Log($"[dancelab] CAMKEY f={ck.frame} pos=({ck.position.x:F3},{ck.position.y:F3},{ck.position.z:F3}) " +
                              $"chara=({ck.charaPos.x:F3},{ck.charaPos.y:F3},{ck.charaPos.z:F3}) relBase={ck.charaRelativeBase}");
                }

                // the formation's heights are measured from the concert's own
                // stage, so the player's stage base follows the camera's
                driver.formation.stageBaseHeight = stageBase;
                Debug.Log($"[dancelab] worksheet formation loaded: {runtimeWorksheetOffsets.Count} slots" +
                          (driver.cameraTrack != null && driver.cameraTrack.HasData
                              ? $", camera track {driver.cameraTrack.positions.Count} pos keys"
                              : ""));
                // the concert's stage space sits on the room's own origin, so
                // authored stage coordinates map straight onto the floor
                return;
            }

            if (string.IsNullOrEmpty(routine.formationResource))
            {
                Debug.Log("[dancelab] routine ships no formation track");
                return;
            }

            var asset = Resources.Load<TextAsset>("dance/" + routine.formationResource);
            if (asset == null)
            {
                Debug.LogWarning($"[dancelab] formation '{routine.formationResource}' not found");
                return;
            }

            var blob = JsonUtility.FromJson<FormationBlob>(asset.text);
            if (blob == null || blob.groups == null || blob.groups.Length == 0)
            {
                Debug.LogWarning("[dancelab] formation parsed empty");
                return;
            }

            driver.formation.Load(blob);
            Debug.Log($"[dancelab] formation loaded: {blob.groups.Length} groups from {routine.formationResource}");
        }

        /// <summary>Pulls each member's own motion clip out of the local install.</summary>
        private void LoadEnsembleClips(CastBlob cast, AnimationClip[] table)
        {
            var wanted = new List<string>();
            foreach (var def in cast.members)
            {
                if (!wanted.Contains(def.clip))
                {
                    wanted.Add(def.clip);
                }

                // a switched segment names a different clip, so every scheduled clip
                // has to be fetched as well
                if (def.segments == null)
                {
                    continue;
                }

                foreach (var seg in def.segments)
                {
                    if (!string.IsNullOrEmpty(seg.clip) && !wanted.Contains(seg.clip))
                    {
                        wanted.Add(seg.clip);
                    }
                }
            }

            var merged = new List<AnimationClip>(table);
            foreach (var member in castMembers)
            {
                var gameClips = member.LoadSongClips(wanted);
                foreach (var kv in gameClips)
                {
                    var existing = System.Array.Find(merged.ToArray(), c => Normalize(c.name) == Normalize(kv.Key));
                    if (existing == null)
                    {
                        merged.Add(kv.Value);
                    }
                }
            }

            var table2 = merged.ToArray();
            driver.Configure(driver.routine, table2, dancer, rigPaths);
            foreach (var member in castMembers)
            {
                foreach (var clip in table2)
                {
                    member.BindClip(clip);
                }
            }
            Debug.Log($"[dancelab] ensemble clip table holds {table2.Length} clips");
        }

        private static Color ParseHex(string hex)
        {
            if (string.IsNullOrEmpty(hex))
            {
                return Color.white;
            }

            if (!uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber,
                               System.Globalization.CultureInfo.InvariantCulture, out var v))
            {
                return Color.white;
            }

            return new Color(((v >> 16) & 0xff) / 255f, ((v >> 8) & 0xff) / 255f, (v & 0xff) / 255f, 1f);
        }

        private float RoomHalfWidth()
        {
            return 7.5f;
        }

        private float RoomDepth()
        {
            return 12f;
        }

        /// <summary>
        /// The closest camera distance at which every corner of the dancers'
        /// reachable box still projects inside the frame. The fixed view is
        /// solved by the real frustum instead of a guessed pull-back, so the
        /// dancers fill as much of the frame as they can while every one of
        /// them stays in shot.
        /// </summary>
        private float FitStaticDistance(float focusX, float focusZ, Vector3 min, Vector3 max)
        {
            var corners = new Vector3[8];
            var n = 0;
            for (var xi = 0; xi < 2; xi++)
            {
                for (var zi = 0; zi < 2; zi++)
                {
                    for (var yi = 0; yi < 2; yi++)
                    {
                        corners[n++] = new Vector3(
                            xi == 0 ? min.x : max.x,
                            yi == 0 ? min.y : max.y,
                            zi == 0 ? min.z : max.z);
                    }
                }
            }

            var fits = new Func<float, bool>(distance =>
            {
                var pos = new Vector3(focusX, cameraHeight, focusZ + distance);
                var look = new Vector3(focusX, 0.9f, focusZ);
                var forward = look - pos;
                var up = Vector3.up;
                var right = Vector3.Cross(up, forward.normalized).normalized;
                var realUp = Vector3.Cross(forward.normalized, right).normalized;

                var tanVertical = Mathf.Tan(labCamera.fieldOfView * 0.5f * Mathf.Deg2Rad);
                var aspect = labCamera.aspect > 0.1f ? labCamera.aspect : 16f / 9f;
                var tanHorizontal = tanVertical * aspect;

                for (var i = 0; i < corners.Length; i++)
                {
                    var rel = corners[i] - pos;
                    var z = Vector3.Dot(rel, forward.normalized);
                    if (z <= 0.05f)
                    {
                        return false;
                    }

                    var x = Vector3.Dot(rel, right);
                    var y = Vector3.Dot(rel, realUp);
                    if (Mathf.Abs(x) > z * tanHorizontal || Mathf.Abs(y) > z * tanVertical)
                    {
                        return false;
                    }
                }

                return true;
            });

            // the fit tightens as the camera comes closer, so a scan finds the
            // first distance that works and the search narrows from there
            var step = 0.25f;
            var found = -1f;
            for (var d = 2f; d <= 200f; d += step)
            {
                if (fits(d))
                {
                    found = d;
                    break;
                }
            }

            if (found < 0f)
            {
                return 200f;
            }

            var low = Mathf.Max(2f, found - step);
            for (var i = 0; i < 12; i++)
            {
                var mid = (low + found) * 0.5f;
                if (fits(mid))
                {
                    found = mid;
                }
                else
                {
                    low = mid;
                }
            }

            return found;
        }

        /// <summary>
        /// Frames the whole cast while keeping the concert's own shot direction, so
        /// stage left reads the same way here as it does in the footage. The camera
        /// sits along the concert's view ray and pulls back far enough for every
        /// performer to fit inside the frustum.
        /// </summary>
        private void AimCameraAtCast()
        {
            if (labCamera == null)
            {
                var camGo = new GameObject("LabCamera");
                labCamera = camGo.AddComponent<Camera>();
                camGo.tag = "MainCamera";
            }

            // frame the cast's spawn layout, not its live positions: a dancer who
            // walks off during the concert must not drag the room (and the camera)
            // away from the dance floor the tutorial is framed on
            var centers = new List<Vector3>();
            var extents = new List<Vector3>();
            foreach (var member in castMembers)
            {
                if (member.Instance == null)
                {
                    continue;
                }
                // the spawn mark, not the live mesh bounds: the mesh bounds follow
                // the concert's own travel, which is exactly what must not move
                // the camera or the room
                centers.Add(member.CurrentSlot + new Vector3(0f, 0.9f, 0f));
                extents.Add(new Vector3(0.6f, 0.9f, 0.3f));
            }

            // in lined-up mode the dancer's own walk is kept, so the spawn layout
            // alone leaves her outside the shot. the framing is the widest extent
            // the line and its walks have reached, so the fixed view holds the
            // whole rehearsal without pumping in and out as one dancer walks
            if (driver != null &&
                driver.placementMode == RoutineDriver.PlacementMode.FixedLane)
            {
                var live = new List<Vector3>();
                driver.CollectFramingPlaces(live);
                if (live.Count == 2)
                {
                    centers.Clear();
                    extents.Clear();
                    centers.Add(live[0] + new Vector3(0f, 0.9f, 0f));
                    centers.Add(live[1] + new Vector3(0f, 0.9f, 0f));
                    extents.Add(new Vector3(0.6f, 0.9f, 0.3f));
                    extents.Add(new Vector3(0.6f, 0.9f, 0.3f));
                }
            }

            if (centers.Count == 0)
            {
                FollowSubject(dancer);
                return;
            }

            var minX = float.MaxValue;
            var maxX = float.MinValue;
            var minZ = float.MaxValue;
            var maxZ = float.MinValue;
            var minY = float.MaxValue;
            var maxY = float.MinValue;
            for (var i = 0; i < centers.Count; i++)
            {
                var c = centers[i];
                var e = extents[i];
                minX = Mathf.Min(minX, c.x - e.x);
                maxX = Mathf.Max(maxX, c.x + e.x);
                minZ = Mathf.Min(minZ, c.z - e.z);
                maxZ = Mathf.Max(maxZ, c.z + e.z);
                minY = Mathf.Min(minY, c.y - e.y);
                maxY = Mathf.Max(maxY, c.y + e.y);
            }

            var focusX = (minX + maxX) / 2f;
            var focusY = Mathf.Max(0.9f, (minY + maxY) / 2f);
            var focusZ = (minZ + maxZ) / 2f;
            var halfWidth = (maxX - minX) / 2f;
            var halfHeight = (maxY - minY) / 2f;
            var depth = maxZ - minZ;
            var focus = new Vector3(focusX, focusY, focusZ);
            cameraFocus = new Vector3(focusX, 0f, focusZ);

            labCamera.fieldOfView = 40f;
            var aspect = labCamera.aspect;
            if (aspect <= 0.1f)
            {
                aspect = 16f / 9f;
            }

            // stage-left heading: fixed forward view
            var heading = new Vector3(0f, 0f, -1f);

            // solve the pull-back so the widest slice of the stage fits the frustum
            var tanVertical = Mathf.Tan(labCamera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            var tanHorizontal = tanVertical * aspect;
            var needed = Mathf.Max(halfWidth / tanHorizontal, halfHeight / tanVertical);
            var distance = Mathf.Max(2.0f, (needed + depth * 0.75f) / Mathf.Max(0.35f, zoomFactor));

            if (cameraMode == CameraMode.LockPan)
            {
                // the camera pans sideways with the cast but keeps its distance and
                // height fixed, so the horizon never tilts under the dancer
                labCamera.transform.position =
                    new Vector3(focusX, 1.6f, focusZ + distance);
                cameraAimPoint = new Vector3(focusX, 1.0f, focusZ);
                labCamera.transform.LookAt(cameraAimPoint);
                ApplyScreenTilt();
                RefreshRoomBounds();
                return;
            }

            if (cameraMode == CameraMode.Static)
            {
                // a fixed view from the audience side, which puts the world's
                // larger x on screen left and keeps every performer in frame. the
                // camera looks at the centre of what it framed, so a dancer who
                // walked up-stage stays inside the shot instead of ending up
                // behind the back wall.
                //
                // the view is raised, because a flat view from the audience
                // cannot tell a dancer who is in front from one who is behind,
                // and the raised view is what keeps the line readable.
                var reach = new Vector3(minX, 0f, minZ);
                var reachMax = new Vector3(maxX, 1.8f, maxZ);
                var fit = FitStaticDistance(focusX, focusZ, reach, reachMax);
                // the scroll wheel tightens the solved frame, so the learner can
                // pull in on the line without the camera ever moving on its own
                fit /= Mathf.Max(0.35f, zoomFactor);
                labCamera.transform.position =
                    new Vector3(focusX, cameraHeight, focusZ + fit);
                cameraAimPoint = new Vector3(focusX, 0.9f, focusZ);
                labCamera.transform.LookAt(cameraAimPoint);
                ApplyScreenTilt();
                RefreshRoomBounds();
                return;
            }


            labCamera.transform.position = focus - heading * distance + new Vector3(0f, 0.45f, 0f);
            cameraAimPoint = focus;
            labCamera.transform.LookAt(cameraAimPoint);
            ApplyScreenTilt();
            RefreshRoomBounds();
        }

        /// <summary>
        /// Applies the persistent screen tilt: orbits the camera around the
        /// COMBINED MIDPOINT OF THE DANCERS' OWN CENTRES (owner goal N3 -
        /// <see cref="CastCentroid"/>, the mean of every visible performer's
        /// hip, with the room-centre fallback kept inside it), so the pivot
        /// keeps tracking the cast as they move instead of staying on the
        /// field/stage midpoint. The dialled value is the ABSOLUTE composed
        /// elevation (owner goal N4): it replaces the framing mode's native
        /// angle rather than stacking an offset on it, and the wheel band
        /// [kMinScreenTiltDeg, kMaxScreenTiltDeg] spans level-front-on to
        /// near-top-down, so both flat extremes are reachable from every mode.
        /// Azimuth and distance to the pivot stay put. Every framing writer
        /// calls this immediately after its native pose lands, so the tilt
        /// composes ON TOP of whichever mode is active and survives mode
        /// switches. A zero tilt is a no-op, so builds and captures that never
        /// dial one render exactly as before.
        /// </summary>
        private void ApplyScreenTilt()
        {
            if (labCamera == null || !ScreenTiltArmed)
            {
                return;
            }

            var tiltDeg = EffectiveScreenTiltDeg();
            if (tiltDeg <= 0f)
            {
                return;
            }

            var pivot = CastCentroid();
            var offset = labCamera.transform.position - pivot;
            var radius = offset.magnitude;
            if (radius < 0.05f)
            {
                // the camera sits on its own pivot: there is nothing to orbit
                return;
            }

            var flat = new Vector3(offset.x, 0f, offset.z);
            var flatLength = flat.magnitude;
            var azimuth = flatLength > 0.0001f ? Mathf.Atan2(flat.x, flat.z) : 0f;

            // the dial IS the composed elevation now, and the band itself sits
            // short of both poles: one degree above the horizon, where a front
            //-on view is level with the cast without LookAt meeting the world
            // up head-on, and one degree below the zenith, where the top-down
            // read lives. Clamping the FINAL elevation (not an offset delta)
            // is what makes the band a promise about the picture.
            var tiltRad = tiltDeg * Mathf.Deg2Rad;
            var horizontal = radius * Mathf.Cos(tiltRad);
            labCamera.transform.position = pivot + new Vector3(
                Mathf.Sin(azimuth) * horizontal,
                radius * Mathf.Sin(tiltRad),
                Mathf.Cos(azimuth) * horizontal);
            labCamera.transform.LookAt(pivot);
        }

        /// <summary>
        /// The elevation the lens sits at right now, measured around the same
        /// pivot the tilt orbits (the cast centroid). The wheel baselines the
        /// absolute target from this on the FIRST dialled notch, so the gesture
        /// starts exactly where the learner already is instead of snapping to
        /// the middle of the band.
        /// </summary>
        private float CurrentComposedElevationDeg()
        {
            if (labCamera == null)
            {
                return 0f;
            }

            var offset = labCamera.transform.position - CastCentroid();
            var flat = new Vector3(offset.x, 0f, offset.z);
            var flatLength = flat.magnitude;
            return flatLength > 0.0001f
                ? Mathf.Atan2(offset.y, flatLength) * Mathf.Rad2Deg
                : 90f;
        }

        /// <summary>
        /// The centre of the rendered cast: the mean of every visible
        /// performer's own centre (her hip, which holds still through turns).
        /// This is what the free orbit circles, so the view follows the group
        /// without ever solving a framing of its own.
        /// </summary>
        private Vector3 CastCentroid()
        {
            var sum = Vector3.zero;
            var count = 0;
            if (driver != null)
            {
                foreach (var slot in driver.ensemble)
                {
                    if (slot.member?.Instance == null || !slot.visible)
                    {
                        continue;
                    }

                    sum += slot.member.CoreCentre;
                    count++;
                }
            }

            if (count == 0)
            {
                return cameraFocus + new Vector3(0f, 0.9f, 0f);
            }

            return sum / count;
        }

        /// <summary>
        /// Derives the free orbit's spherical coordinates from the camera's
        /// live pose around the given centre, so entering free mode places the
        /// lens exactly where the outgoing framing left it. No tilt fold: with
        /// the dialled tilt the composed elevation IS the target in every mode
        /// (including this one), so there is no offset to subtract and nothing
        /// to double-count — the seed reads the hand-off angle directly and the
        /// transition stays snap-free. Undialled, the free view composes the
        /// seeded pitch alone, exactly as before.
        /// </summary>
        private void SeedFreeOrbit(Vector3 centroid)
        {
            var offset = labCamera.transform.position - centroid;
            var radius = offset.magnitude;
            if (radius < 0.05f)
            {
                // degenerate pose (the lens sits on its own centre): fall back
                // to the room's settled frontal view
                freeDistance = 8f;
                freeYawDeg = 0f;
                freePitchDeg = Mathf.Clamp(20f, kFreeMinPitchDeg, kFreeMaxPitchDeg);
                freeSeeded = true;
                return;
            }

            freeDistance = Mathf.Clamp(radius, kFreeMinDistance, kFreeMaxDistance);
            freeYawDeg = Mathf.Atan2(offset.x, offset.z) * Mathf.Rad2Deg;
            freePitchDeg = Mathf.Asin(Mathf.Clamp(offset.y / radius, -1f, 1f)) * Mathf.Rad2Deg;
            freePitchDeg = Mathf.Clamp(freePitchDeg, kFreeMinPitchDeg, kFreeMaxPitchDeg);
            freeSeeded = true;
        }

        /// <summary>
        /// The free view: a spherical orbit the player steers herself. Left-drag
        /// swings yaw and pitch around the cast's centre; the plain wheel dials
        /// the SAME absolute composed-elevation target every other mode uses
        /// (so the gesture never fights the mode), and with a tilt dialled the
        /// vertical drag steers that target directly; Shift+wheel dollies the
        /// orbit radius. Nothing here auto-fits: the distance, angles and
        /// centre offsets belong to the player for as long as the mode runs.
        /// </summary>
        private void UpdateFreeCamera()
        {
            if (labCamera == null)
            {
                return;
            }

            var centroid = CastCentroid();
            if (!freeSeeded)
            {
                SeedFreeOrbit(centroid);
            }

            if (Input.GetMouseButtonDown(0))
            {
                freeDragging = true;
                freeLastMouse = Input.mousePosition;
            }

            if (freeDragging)
            {
                if (Input.GetMouseButton(0))
                {
                    var now = Input.mousePosition;
                    var delta = new Vector2(now.x - freeLastMouse.x, now.y - freeLastMouse.y);
                    freeLastMouse = now;
                    freeYawDeg += delta.x * kFreeDragDegreesPerPixel;
                    if (ScreenTiltArmed)
                    {
                        // with the tilt dialled, the composed elevation IS the
                        // dial (owner goal N4), so the vertical drag steers that
                        // same absolute target instead of fighting a value the
                        // next frame would overwrite
                        screenTiltTargetDeg = Mathf.Clamp(
                            EffectiveScreenTiltDeg() + delta.y * kFreeDragDegreesPerPixel,
                            kMinScreenTiltDeg, kMaxScreenTiltDeg);
                    }
                    else
                    {
                        freePitchDeg = Mathf.Clamp(
                            freePitchDeg + delta.y * kFreeDragDegreesPerPixel,
                            kFreeMinPitchDeg, kFreeMaxPitchDeg);
                    }
                }
                else
                {
                    freeDragging = false;
                }
            }

            // the dialled tilt IS the composed elevation: the wheel band names
            // the picture directly (level-front-on to near-top-down) in every
            // mode. Undialled, the orbit's own seeded pitch frames the view
            // exactly as before, so the zero-tilt no-op invariant holds. Both
            // branches sit short of the poles where LookAt degenerates against
            // the world up: the band caps at 89 degrees, the free drag caps at
            // its own settled bounds
            var elevation = ScreenTiltArmed
                ? EffectiveScreenTiltDeg()
                : freePitchDeg;
            var elevationRad = elevation * Mathf.Deg2Rad;
            var yawRad = freeYawDeg * Mathf.Deg2Rad;
            var horizontal = Mathf.Cos(elevationRad) * freeDistance;
            labCamera.transform.position = centroid + new Vector3(
                Mathf.Sin(yawRad) * horizontal,
                Mathf.Sin(elevationRad) * freeDistance,
                Mathf.Cos(yawRad) * horizontal);
            cameraAimPoint = centroid;
            labCamera.transform.LookAt(cameraAimPoint);
            RefreshRoomBounds();
        }

        /// <summary>
        /// Re-aims the camera for the positions the dancers are in right now.
        /// The deterministic capture steps the routine after the frame's own
        /// late update, so it calls this to frame the exact frame it writes.
        /// </summary>
        public void RefreshCameraFraming()
        {
            // the free view belongs to the player: a deterministic capture
            // never re-frames it, it holds the orbit it was left in
            if (cameraMode == CameraMode.Free)
            {
                return;
            }

            if (cameraMode == CameraMode.Dynamic)
            {
                AimCameraDynamically();
                return;
            }

            if (driver != null &&
                (driver.placementMode == RoutineDriver.PlacementMode.AuthoredTrack ||
                 driver.placementMode == RoutineDriver.PlacementMode.FixedLane ||
                 cameraMode == CameraMode.LockPan))
            {
                AimCameraAtCast();
            }
        }

        /// <summary>
        /// <summary>
        /// How many performers the room is rendering right now.
        ///
        /// the camera does not cut while the room shows nobody. a cut in
        /// the concert's data while every performer is off camera is a change
        /// in a shot that is not being shown, and the camera has nothing to
        /// follow, so the cut is held until the cast comes back.
        /// </summary>
        private int VisiblePerformers(RoutineDriver source)
        {
            var count = 0;
            foreach (var slot in source.ensemble)
            {
                if (slot.member?.Instance != null && slot.visible)
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// The dynamic framing: the five dancers' bounding box every frame, the
        /// target the group's centre, the distance solved so the whole group
        /// holds in the frame and a body fills the target fraction of the frame
        /// height. The follow is damped so a formation change reads as a pull
        /// back rather than a jump cut.
        ///
        /// The angle is locked: the camera looks along a fixed yaw and a fixed
        /// pitch, so it dollies and trucks but never swings. The group is
        /// followed sideways, which is the pan.
        /// </summary>
        private void AimCameraDynamically()
        {
            if (driver == null || labCamera == null)
            {
                return;
            }

            // the followers advance against the SONG clock, not the wall clock.
            // the capture steps the song by hand while the renderer runs at
            // whatever speed it manages, so a wall-clock damping factor makes
            // the camera's response depend on the frame rate. the song clock
            // is the same whichever machine renders the capture.
            //
            // the camera is also asked to aim twice for some frames, once from
            // the late update and once from the capture's own step. the song
            // clock tells the two apart, so a frame that advances the song
            // advances the followers once.
            var songTime = driver.RoutineTime;
            if (songTime > cameraFollowSongTime)
            {
                cameraFollowStep = (float)(songTime - cameraFollowSongTime);
                cameraFollowSongTime = songTime;
            }
            else if (songTime < cameraFollowSongTime - 0.5)
            {
                // the song was seeked or wrapped around. following that gap
                // would glide the camera across the whole song, so the
                // followers are reseeded at the new time instead.
                cameraFollowSongTime = songTime;
                cameraFollowStep = 0f;
                focusFollower.Reset();
                distanceFollower.Reset();
                clearanceFollower.Reset();
                boxFollower.Reset();
                pitchFollower.Reset();
                dynamicCameraSeeded = false;
                dynamicCeilingSeeded = false;
                dynamicClearanceSeeded = false;
                dynamicFramingHeld = false;

                // the camera's settled state goes with it: the angle is
                // re-seeded and re-locked on the new stretch, and the held
                // zoom reference restarts from the new framing demand
                dynamicPitchSeeded = false;
                dynamicPitchLocked = false;
                dynamicZoomSeeded = false;
            }
            else
            {
                cameraFollowStep = 0f;
            }

            // the followers share one response and one set of caps, so the
            // focus and the distance move with the same weight.
            focusFollower.response = dynamicFollowResponse;
            focusFollower.maxSpeed = new Vector3(
                dynamicFollowMaxSpeed, dynamicFollowMaxSpeed, dynamicFollowMaxSpeed);
            focusFollower.maxAcceleration = new Vector3(
                dynamicFollowMaxAcceleration, dynamicFollowMaxAcceleration, dynamicFollowMaxAcceleration);
            focusFollower.feedforward = dynamicFollowFeedforward;

            distanceFollower.response = dynamicFollowResponse;
            distanceFollower.maxSpeed = dynamicFollowMaxSpeed;
            distanceFollower.maxAcceleration = dynamicFollowMaxAcceleration;
            distanceFollower.feedforward = dynamicFollowFeedforward;

            clearanceFollower.response = dynamicFollowResponse;
            clearanceFollower.maxSpeed = dynamicFollowMaxSpeed;
            clearanceFollower.maxAcceleration = dynamicFollowMaxAcceleration;
            clearanceFollower.feedforward = dynamicFollowFeedforward;

            boxFollower.response = dynamicFollowResponse;
            boxFollower.expandSpeed = dynamicBoxExpandSpeed;
            boxFollower.contractSpeed = dynamicBoxContractSpeed;
            boxFollower.maxAcceleration = new Vector3(
                dynamicBoxExpandAcceleration, dynamicBoxExpandAcceleration, dynamicBoxExpandAcceleration);
            // the envelope leads by one response time, not two. the
            // envelope must CONTAIN the cast every frame, and a lead of two
            // response times overshoots a target that stops moving, which
            // would make the envelope bigger than the cast and the camera
            // further back than it needs to be.
            boxFollower.feedforward = dynamicBoxFeedforward;

            var places = new List<Vector3>();
            driver.CollectLivePlaces(places);
            if (places.Count == 0)
            {
                return;
            }

            var rawMin = places[0];
            var rawMax = places[0];
            for (var i = 0; i < places.Count; i++)
            {
                rawMin = Vector3.Min(rawMin, places[i]);
                rawMax = Vector3.Max(rawMax, places[i]);
            }

            // the group's box is an envelope, not a per-frame reading. the
            // concert brings performers in and out of the shot, which makes
            // the raw box jump, and a shot that jumps on every change reads
            // as a cut.
            //
            // the envelope grows at once, so a performer who steps out is
            // inside the shot straight away, and shrinks slowly, so a
            // performer who steps in does not pull the shot in around her.
            // damping both ways made the box collapse onto a single dancer
            // while the cast changed.
            //
            // the asymmetry lives in the envelope's TARGET, and the camera's
            // own follower absorbs it, so the camera's acceleration stays
            // continuous even when the cast changes size.
            //
            // the concert's cut is a change in its own staging, not a change of
            // shot for this camera. this camera is ours, so it keeps its framing
            // and glides across the change instead of reseeding the box, the
            // focus, the dolly and the clearance floor, which is what made the
            // lens jump. the discontinuity is consumed here so it is logged
            // once, and the framing envelope widens toward the cast the concert
            // will show next from its own schedule.
            var concertCut = driver.PoseHasFormationCut && VisiblePerformers(driver) > 0;
            if (concertCut)
            {
                driver.ConsumeFormationCut();
                if (dynamicCameraTrace)
                {
                    Debug.Log($"[dancelab] CAMCUT t={driver.RoutineTime:F3} reason={driver.PoseCutReason}");
                }
            }

            // a performer discontinuity is repaired where the performer is
            // posed, so the camera never has to hide one with a cut.
            var performerTeleport = driver.PoseHasPerformerTeleport && VisiblePerformers(driver) > 0;
            if (performerTeleport)
            {
                driver.ConsumePerformerTeleport();
                if (dynamicCameraTrace)
                {
                    Debug.Log($"[dancelab] CAMCUT t={driver.RoutineTime:F3} reason=performer-teleport");
                }
            }

            // the cast the concert will show at its next authored cut is
            // known from the formation track and the motion schedule. the
            // framing envelope takes that cast in before the cut lands, so
            // the lens is already wide enough when the dancers arrive.
            driver.TryGetUpcomingCut(
                (float)songTime,
                dynamicCutHorizon,
                out _,
                out var predictedCast);
            var hasPredictedCast = predictedCast != null && predictedCast.Count > 0;
            if (hasPredictedCast)
            {
                for (var i = 0; i < predictedCast.Count; i++)
                {
                    var place = predictedCast[i];
                    rawMin = Vector3.Min(rawMin, place);
                    rawMax = Vector3.Max(rawMax, place);
                }
            }

            CollectPredictedBounds(
                predictedCast,
                driver.CastMedianBodyHeight(),
                hasPredictedCast);

            boxFollower.Step(rawMin, rawMax, cameraFollowStep);

            // the envelope CONTAINS the cast. it is the aim point's source,
            // and an aim point that does not cover the cast frames a
            // performer who is outside the envelope. the envelope therefore
            // takes in the raw bounds at once and gives them back slowly, so
            // the aim point moves continuously while the shot still holds
            // everyone.
            min = Vector3.Min(boxFollower.Min, rawMin);
            max = Vector3.Max(boxFollower.Max, rawMax);

            labCamera.fieldOfView = dynamicFieldOfView;

            // the camera looks toward negative z, so the lens sits on the
            // positive z side of the cast and the performers nearest the lens
            // are the ones at the largest z.
            //
            // the aim point follows the cast's middle across the room but
            // sits toward its near edge in depth. a cast staged across the
            // room has performers at very different depths, and aiming at
            // the middle of that spread put them all at a distance where
            // none of them read clearly.
            // the aim point comes from the envelope, so it moves continuously
            // even when the cast changes. the envelope's middle barely moves
            // when a performer walks in at the edge of the cast, which is
            // what keeps the camera from lurching at a cast change.
            var focusX = (min.x + max.x) * 0.5f;
            var focusZ = max.z - (max.z - min.z) * dynamicAimDepthFraction;
            var bodyHeight = driver.CastMedianBodyHeight();

            var firstFrame = !dynamicCameraSeeded;

            // THE ANGLE IS SOLVED, THEN LIMITED — NEVER WRITTEN DIRECTLY.
            //
            // the solver reads the LIVE spread, so writing its result straight
            // onto the camera lets every solver wiggle become an angle wiggle:
            // measured on 1037, the pitch swung 8->22 degrees with eight
            // direction reversals while the cast never reached the lock
            // spread. the angle therefore travels through the bounded pitch
            // follower on EVERY frame, locked or not: the solver moves the
            // TARGET, and the follower's speed and acceleration caps bound how
            // fast the picture can rotate. that is the owner's "limit on the
            // angle change", applied globally to every concert.
            var tanVertical0 = Mathf.Tan(dynamicFieldOfView * 0.5f * Mathf.Deg2Rad);
            var rise = Mathf.Max(0f, cameraHeight - dynamicAimHeight);
            var pitch = 0f;
            for (var i = 0; i < 8; i++)
            {
                var projected = bodyHeight * Mathf.Cos(pitch);
                var solved = bodyHeight > 0f
                    ? projected / (dynamicBodyHeightFraction * 2f * tanVertical0)
                    : 4f;
                pitch = Mathf.Atan2(rise, Mathf.Max(1f, solved));
            }

            // a cast that is spread deep into the stage cannot be held at
            // the framing size from a steep angle, because the steep angle
            // foreshortens the depth away. the pitch is solved for the
            // spread the cast actually has.
            var solvedSpreadPitch = SolveSpreadPitch(bodyHeight, tanVertical0, rise);
            if (solvedSpreadPitch > 0f)
            {
                pitch = solvedSpreadPitch;
            }

            if (!dynamicPitchSeeded)
            {
                // the first frame seeds the angle directly: there is no prior
                // angle to ease from, and the framing solvers below need a
                // real angle this frame. seeding through the follower's own
                // position keeps the ease continuous from here on.
                dynamicCameraPitch = pitch;
                dynamicPitchTarget = pitch;
                pitchFollower.Seed(pitch);
                dynamicPitchSeeded = true;
            }
            else if (!dynamicPitchLocked)
            {
                // pre-lock: the target tracks the solver every frame, but the
                // angle itself only MOVES through the bounded follower below,
                // so a swinging solver produces a swinging TARGET and a
                // rate-limited angle — not a swinging camera.
                dynamicPitchTarget = pitch;

                // the lock is the concert's own widest-formation gate as
                // before, PLUS a time-based fallback: a cast that never
                // reaches the lock spread (a duet that keeps dancing within
                // it) still SETTLES its angle instead of letting the solver
                // chase the live spread for the whole song. after the delay
                // the current solve is frozen and held like every other
                // concert's angle.
                var spreadGateOpen = false;
                var spreadPlaces = new List<Vector3>();
                driver.CollectLivePlaces(spreadPlaces);
                if (spreadPlaces.Count >= 2)
                {
                    var spreadX = 0f;
                    var spreadZ = 0f;
                    for (var i = 0; i < spreadPlaces.Count; i++)
                    {
                        for (var j = i + 1; j < spreadPlaces.Count; j++)
                        {
                            spreadX = Mathf.Max(spreadX, Mathf.Abs(spreadPlaces[i].x - spreadPlaces[j].x));
                            spreadZ = Mathf.Max(spreadZ, Mathf.Abs(spreadPlaces[i].z - spreadPlaces[j].z));
                        }
                    }

                    spreadGateOpen = spreadX >= dynamicPitchLockSpread || spreadZ >= dynamicPitchLockSpread;
                }

                if ((spreadGateOpen || songTime >= dynamicPitchLockDelay) && solvedSpreadPitch > 0f)
                {
                    // the angle is settled once and then HELD, so the horizon
                    // does not move. the target freezes at the current solve
                    // and the follower eases onto it; the yaw and roll stay
                    // locked at zero, and the angle still ends up exactly
                    // where the solver put it.
                    dynamicPitchTarget = pitch;
                    dynamicPitchLocked = true;
                }
            }

            // the angle is eased by the pitch follower on EVERY frame, so the
            // camera's rotation is as continuous as its dolly whether the
            // angle is locked or still tracking the solver. the follower's
            // speed and acceleration caps bound the swing.
            if (dynamicPitchSeeded)
            {
                pitchFollower.response = dynamicPitchResponse;
                pitchFollower.maxSpeed = dynamicPitchMaxSpeed;
                pitchFollower.maxAcceleration = dynamicPitchMaxAcceleration;
                dynamicCameraPitch = pitchFollower.Step(dynamicPitchTarget, cameraFollowStep);
            }

            // the distance at which one body fills the target fraction of the
            // frame height, so the framing target is a body rather than a
            // guessed pull-back.
            //
            // the camera looks down at the group, so a body's height projects
            // onto the image plane as its height times the cosine of the
            // pitch. without that factor the solver sat too close and the
            // performers came out about a third smaller than the target.
            var tanVertical = Mathf.Tan(dynamicFieldOfView * 0.5f * Mathf.Deg2Rad);

            // the framing target is about one body, so the target distance is
            // solved against where that body actually stands in the room.
            //
            // the body that sets the framing is the one nearest the aim
            // point, because that is the one the camera is aimed at. a body
            // that stands further back is seen at a greater depth and reads
            // smaller, so framing against it pulls the lens too far away.
            //
            // the focus is followed by a second-order follower, so the camera
            // leans into a truck and eases out of it instead of changing
            // speed instantly.
            //
            // the focus is seeded before anything is measured against it. the
            // aim point was still at the room's origin on the first frame
            // while the cast was already on the stage, so the lens measured
            // itself from the wrong place and opened the shot far too wide.
            // while the concert shows nobody the cast's own places are the
            // only thing to aim at, and the envelope still holds the last
            // framing because its follower never snapped in. the focus
            // follows the envelope, so it holds with it.
            focusFollower.Step(new Vector3(focusX, 0f, focusZ), cameraFollowStep);
            var dynamicCameraX = focusFollower.Position.x;
            var dynamicCameraZ = focusFollower.Position.z;
            if (firstFrame)
            {
                dynamicCameraSeeded = true;
            }

            var bodyPlaces = new List<Vector3>();
            driver.CollectLivePlaces(bodyPlaces);
            var aim = new Vector3(dynamicCameraX, dynamicAimHeight, dynamicCameraZ);
            var bodyPlace = Vector3.zero;
            var nearest = float.MaxValue;
            for (var i = 0; i < bodyPlaces.Count; i++)
            {
                var placeOffset = bodyPlaces[i] - aim;
                var along = placeOffset.y * Mathf.Sin(dynamicCameraPitch) +
                            placeOffset.z * Mathf.Cos(dynamicCameraPitch);
                var away = Mathf.Abs(along);
                if (away < nearest)
                {
                    nearest = away;
                    bodyPlace = bodyPlaces[i];
                }
            }

            // a concert may stage its cast across the room rather than in a
            // line. the performers then stand at very different depths and
            // no single distance makes them all read the same size. the
            // target is the performer nearest the aim, and the shot lets the
            // ones further back read smaller, which is what the reference
            // videos do when the camera pulls back for a wide formation.

            var bodyDistance = DistanceForBodyFraction(
                dynamicCameraPitch, bodyHeight, dynamicBodyHeightFraction, bodyPlace, aim);

            // every rendered performer has to stay under the ceiling, so the
            // lens keeps its distance from whichever one would fill the
            // picture. the reference videos hold their nearest performers
            // under half the frame height, and a performer who fills more than
            // that hides everyone behind her.
            //
            // every rendered performer is measured here rather than only the
            // one nearest the aim, because a dancer who steps toward the lens
            // or raises her arms is the one that grows, and the cast changes
            // while the concert runs.
            var readableDistance = 0f;
            var visiblePerformers = 0;
            foreach (var slot in driver.ensemble)
            {
                if (slot.member?.Instance == null || !slot.visible)
                {
                    continue;
                }

                visiblePerformers++;
                readableDistance = Mathf.Max(readableDistance, DistanceForBodyFraction(
                    dynamicCameraPitch, bodyHeight, dynamicMaxBodyHeightFraction, slot.member.CoreCentre, aim));
            }

            // the cast that will arrive at the concert's next authored cut is
            // held under the same ceiling, so a performer who lands close to
            // the lens does not grow past the frame's share.
            if (hasPredictedCast)
            {
                for (var i = 0; i < predictedCast.Count; i++)
                {
                    readableDistance = Mathf.Max(readableDistance, DistanceForBodyFraction(
                        dynamicCameraPitch,
                        bodyHeight,
                        dynamicMaxBodyHeightFraction,
                        predictedCast[i],
                        aim));
                }
            }

            // the fit is solved against the camera's own aim point, which is
            // the followed one, so the framing does not jump when the group
            // moves.
            //
            // the fit's RESULT jumps when the cast changes: on 1081 a
            // performer walked in and the cast's spread went from 3.7 m to
            // 8.0 m in one frame, so the fit went from 4.9 m to 12.1 m in
            // one frame. that jump is the camera's biggest lurch, and no
            // damping further down the chain can hide it: the follower is
            // asked to chase a target that teleported.
            //
            // the fit is a CONTAINMENT constraint, so it is not smoothed
            // here. the raw fit is the distance at which the whole cast is
            // inside the frame, and a smoothed fit is a fit the camera does
            // not meet: the performer is outside the frame on every frame the
            // follower is behind. the smoothing belongs on the camera's
            // motion, not on the constraint.
            var rawFit = FitDynamicDistance(dynamicCameraX, dynamicCameraZ, bodyHeight);
            var fit = rawFit;

            // the lens looks along the ray toward negative z, so the near edge
            // of the group is the one with the largest z. the lens has to sit
            // beyond it, or it would be inside the cast.
            //
            // the lens's own z is the aim point's z plus the ray's z times the
            // distance, so the distance that clears the near edge follows
            // directly from it.
            // the framing target is a body, so the camera comes as close as the
            // target asks for. the cast's spread only pushes it back when the
            // pull-back would shrink a body past the reference's smallest
            // reading, and even then it stops there. a wide concert formation
            // is the concert's own staging, and the shot does not turn into a
            // wide shot of tiny figures to hide it.
            //
            // the shot holds the whole cast inside the frame first and frames
            // to the body size second. a concert's own staging can be wide
            // enough that both cannot hold at once, and a cropped performer
            // is worse than a small one. the reference videos pull back for
            // their wide formations rather than losing anyone off the edge.
            var distance = Mathf.Max(bodyDistance, fit);

            distance = Mathf.Max(distance, readableDistance);
            distance /= Mathf.Max(0.35f, zoomFactor);
            distance = Mathf.Max(2f, distance);

            // the smallest body the shot may show is a limit on how far the
            // lens may back away, not a reason to back away. the body gets
            // smaller as the lens retreats, so the distance at which the body
            // reaches the smallest share is the furthest the lens may go.
            //
            // it caps the BODY-driven distance only. the padding rule owns the
            // shot's width, so a fit that needs more room than the cap allows
            // keeps its distance: a performer outside the frame or crowding
            // the edge is worse than a small one. capping the whole distance
            // pulled the lens back in and cancelled the padding the shot is
            // supposed to have.
            var smallestBodyDistance = DistanceForBodyFraction(
                dynamicCameraPitch, bodyHeight, dynamicMinBodyHeightFraction, bodyPlace, aim);
            if (smallestBodyDistance > 0f)
            {
                var bodyDrivenDistance = Mathf.Max(bodyDistance, readableDistance);
                distance = Mathf.Max(fit, Mathf.Min(bodyDrivenDistance, smallestBodyDistance));
            }

            // the lens has to stay in front of the nearest dancer. the near
            // edge moves when the concert brings a performer in or takes her
            // out, so the clearance is damped on its own, otherwise the shot
            // jumped as the cast changed.
            //
            // the clearance is measured along the lens rather than along the
            // floor. a dancer who stands near the lens and far to the side is
            // still in front of it, and measuring her on the floor alone put
            // the lens inside the cast.
            var rawClearance = 0f;
            foreach (var slot in driver.ensemble)
            {
                if (slot.member?.Instance == null || !slot.visible)
                {
                    continue;
                }

                slot.member.MeasureCoreBody(out var bodyMin, out var bodyMax);
                if (bodyMax == bodyMin)
                {
                    continue;
                }

                // the clearance is against the near edge of the body, not
                // its middle. the lens sits on the positive z side, so the
                // near edge is the body's own furthest z.
                var near = new Vector3(bodyMax.x, bodyMax.y, bodyMax.z);
                var offset = near - new Vector3(dynamicCameraX, dynamicAimHeight, dynamicCameraZ);
                var k = offset.y * Mathf.Sin(dynamicCameraPitch) +
                        offset.z * Mathf.Cos(dynamicCameraPitch);
                rawClearance = Mathf.Max(rawClearance, k + dynamicCameraClearance);
            }
            if (!dynamicClearanceSeeded)
            {
                dynamicClearanceFloor = rawClearance;
                dynamicClearanceSeeded = true;
            }
            else
            {
                // the clearance is a floor under the shot, so it follows the
                // raw value with a second-order follower. the lens stays
                // outside the cast without the floor snapping when a
                // performer walks past the lens.
                dynamicClearanceFloor = clearanceFollower.Step(rawClearance, cameraFollowStep);
            }

            // the concert's own cuts take the cast off the screen for a
            // moment. the framing targets collapse to nothing on those
            // frames: the fit solves against an empty cast, the body height
            // falls back to its floor and the readable distance goes to zero.
            // the camera read that collapse as a command to dive to the
            // minimum distance and then crawl back out, and on 1126 that
            // was a 1.96 m lurch at the act boundary.
            //
            // so the shot HOLDS its framing while the concert shows nobody.
            // the cast comes back into a shot that is already waiting for it.
            if (visiblePerformers == 0)
            {
                if (dynamicFramingHeld)
                {
                    distance = dynamicHeldDistance;
                }
            }
            else
            {
                dynamicHeldDistance = distance;
                dynamicFramingHeld = true;
            }

            distance = Mathf.Max(distance, dynamicClearanceFloor);
            var solvedDistance = distance;

            // THE BORDER ZOOM (owner goal N10) is measured HERE but applied
            // AFTER the deadband shaping below: effective zoom = base +
            // k * pow(maxEdgeProximity, p), p >= 2. The span rule was
            // tightened (the blanket padding pushed the dancers too far
            // away), so the safety it carried moves here, shaped by where
            // the dancers actually ARE on screen. It must ride on top of the
            // settled demand unattenuated: the deadband (1.5 m settled) would
            // swallow a borderline-width widening whole, and the owner asked
            // for the response to pick up DECISIVELY near the edge. Measured
            // against the LIVE viewport rather than the solved spread, because
            // a formation resting on the width rule sits at a nearly constant
            // edge share by construction — the moments a dancer really crowds
            // the border are the transients (cast changes, wide staging,
            // follower lag), and those are exactly what this term must catch.
            // The term only ever ADDS distance, so it can never crop anyone;
            // the hard containment floor below carries the guarantee
            // independently, and the second-order follower downstream keeps
            // the response smooth instead of snappy.
            var borderWidening = SolveBorderZoomWidening();

            // THE SOFT TARGET GOES THROUGH THE EXPONENTIAL DEADBAND.
            //
            // every hard guarantee is already carried by the containment
            // floor below — it takes the max of the raw fit, the readable
            // distance and the clearance, and it ASCENDS unimpeded, so no
            // shaping here can crop anyone or clip the near edge. what the
            // shaping changes is only how eagerly the lens chases the
            // aesthetic framing: the reference glides toward the live
            // demand with an exponential time constant, and demands inside
            // the deadband around it are rejected outright. the shot is
            // therefore mostly static through pose churn, and a genuinely
            // large sustained change passes through minus the rejected
            // part.
            if (!dynamicZoomSeeded)
            {
                dynamicZoomAnchor = solvedDistance;
                dynamicZoomSeeded = true;
            }
            else if (cameraFollowStep > 0f)
            {
                var glide = 1f - Mathf.Exp(-cameraFollowStep / dynamicZoomTau);
                dynamicZoomAnchor += (solvedDistance - dynamicZoomAnchor) * glide;
            }

            var zoomDemand = solvedDistance - dynamicZoomAnchor;
            if (Mathf.Abs(zoomDemand) > dynamicZoomDeadband)
            {
                distance = dynamicZoomAnchor +
                           Mathf.Sign(zoomDemand) * (Mathf.Abs(zoomDemand) - dynamicZoomDeadband);
            }
            else
            {
                distance = dynamicZoomAnchor;
            }

            // the border widening rides on top of the settled demand UNATTENUATED
            // (owner goal N10): k * pow(maxEdgeProximity, p), measured above
            // this frame's live viewport. It only ever adds metres, so the
            // picture never crops; when it is zero the framing is exactly the
            // tighter span-rule base, which is what makes the dancers read
            // bigger through the mid range while the edge still gets caught.
            distance += borderWidening;

            // the distance is followed by a second-order follower with
            // symmetric speed and acceleration caps. the old damping moved
            // away at four times the move-in rate, which made the camera lunge
            // out and crawl back. `Mathf.Lerp` with a factor over one
            // extrapolates past the target, so a slow frame could put the
            // lens four metres beyond the framing it had to hold and then
            // snap it back.
            //
            // a critically damped follower cannot overshoot its target, so
            // the shot holds the framing instead of oscillating around it.
            var followedDistance = distanceFollower.Step(distance, cameraFollowStep);

            // CONTAINMENT IS A FLOOR ON THE ACTUAL DISTANCE, NOT A TARGET A
            // FOLLOWER CHASES.
            //
            // a follower is always behind a target that jumps, and the shot
            // breaks its own guarantee on the frames while it catches up.
            // the trace showed exactly that: on 1084 a performer stepped
            // 2.69 m sideways and the fit jumped from 3.96 m to 8.18 m, but
            // the camera's distance only reached 5.03 m by the time the
            // capture ended that window, so the performer sat outside the
            // frame for 32 consecutive frames while the camera "caught up".
            // on 1060 the fit wanted 30 m and the camera sat at 20 m, and on
            // 1177 the fit wanted 8.2 m while the camera sat at 6.1 m. every
            // off-frame performer in the six failing concerts had a rawFit
            // above the camera's actual distance. that is the defect, and no
            // amount of follower speed removes it: the breach is on the first
            // frame after the jump.
            //
            // so the containment constraints are applied to the distance the
            // camera ACTUALLY has. the floor is the larger of the fit and the
            // readable distance, so every visible body is inside the frame
            // and no body fills more than its share, on every frame.
            //
            // the floor is not allowed to snap either, because a floor that
            // jumps is the same lurch one level up. so the floor is bounded:
            // it moves at most as fast as the camera's own dolly cap, and
            // when the constraint demands more than that, the shot breaks the
            // guarantee for a few frames rather than teleporting the lens.
            // the margin carries the floor slightly outside the constraint so
            // the common case never reaches that bound.
            var containmentFloor = Mathf.Max(rawFit, readableDistance, dynamicClearanceFloor);
            if (containmentFloor > 0f)
            {
                if (!dynamicCeilingSeeded || dynamicCutPending)
                {
                    dynamicCeilingFloor = containmentFloor;
                    dynamicCeilingSeeded = true;
                    dynamicCutPending = false;
                }
                else
                {
                    // the floor chases the constraint at a bounded rate, so a
                    // one-frame jump in the constraint becomes a measured
                    // retreat rather than a teleport.
                    //
                    // the rate is the constraint's OWN rate, so the floor
                    // keeps up with a constraint that moves and does not
                    // chase one that does not. the cap is a backstop against
                    // a single bad frame, and it is the same cap in both
                    // directions: a faster retreat than the return made the
                    // lens lunge out and crawl back, which read as a
                    // reaction rather than a glide.
                    // ASCENT IS UNIMPEDATED: the floor climbs to any rise in
                    // the constraint at the constraint's own rate, so nobody
                    // is ever cropped and the near edge is never clipped.
                    // DESCENT IS BANTED: a narrowing smaller than the descent
                    // band does not move the floor at all, so a constraint
                    // that wiggles cannot pump the lens back and forth
                    // through the floor. only a sustained narrowing of at
                    // least one band starts the floor coming down, and it
                    // errs wide, which is always the safe side.
                    var floorDelta = containmentFloor - dynamicCeilingFloor;
                    if (floorDelta < 0f && floorDelta > -dynamicZoomDescentBand)
                    {
                        floorDelta = 0f;
                    }

                    var floorRate = cameraFollowStep > 0f ? floorDelta / cameraFollowStep : 0f;
                    var floorStep = cameraFollowStep * Mathf.Min(
                        Mathf.Abs(floorRate), dynamicCeilingMaxSpeed);
                    dynamicCeilingFloor += Mathf.Sign(floorDelta) * floorStep;
                }
            }

            // the camera's distance is the larger of its own followed framing
            // and the containment floor. the floor wins, because the floor is
            // the guarantee.
            dynamicCameraDistance = Mathf.Max(followedDistance, dynamicCeilingFloor);

            // the camera sits on a fixed ray out of the group, so its heading
            // never changes: it dollies in and out and trucks sideways, and the
            // roll and yaw stay at zero
            var ray = new Vector3(0f, Mathf.Sin(dynamicCameraPitch), Mathf.Cos(dynamicCameraPitch));
            var focus = new Vector3(dynamicCameraX, dynamicAimHeight, dynamicCameraZ);
            var position = focus + ray * dynamicCameraDistance;

            labCamera.transform.position = position;
            labCamera.transform.rotation = Quaternion.LookRotation(-ray, Vector3.up);
            cameraAimPoint = focus;
            ApplyScreenTilt();
            cameraFocus = new Vector3(focusX, 0f, focusZ);
            RefreshRoomBounds();

            if (dynamicCameraTrace && cameraFollowStep > 0f)
            {
                var traceBodies = new List<string>();
                foreach (var slot in driver.ensemble)
                {
                    if (slot.member?.Instance == null || !slot.visible)
                    {
                        continue;
                    }

                    slot.member.MeasureCoreBody(out var bodyMin, out var bodyMax);
                    if (bodyMax == bodyMin)
                    {
                        continue;
                    }

                    traceBodies.Add(
                        $"{bodyMin.x:F3},{bodyMin.y:F3},{bodyMin.z:F3}," +
                        $"{bodyMax.x:F3},{bodyMax.y:F3},{bodyMax.z:F3} " +
                        $"core={slot.member.CoreCentre.x:F3},{slot.member.CoreCentre.z:F3}");
                }

                Debug.Log($"[dancelab] CAMTRACE ct={driver.RoutineTime:F4} step={cameraFollowStep:F4} " +
                          $"fx={focusX:F3} fz={focusZ:F3} camX={dynamicCameraX:F3} camZ={dynamicCameraZ:F3} " +
                          $"fit={fit:F3} rawFit={rawFit:F3} bodyD={bodyDistance:F3} readD={readableDistance:F3} " +
                          $"visible={visiblePerformers} " +
                          $"clear={rawClearance:F3} clearFloor={dynamicClearanceFloor:F3} " +
                          $"solved={solvedDistance:F3} " +
                          $"followed={followedDistance:F3} floor={dynamicCeilingFloor:F3} " +
                          $"dist={dynamicCameraDistance:F3} dVel={distanceFollower.Velocity:F3} " +
                          $"pitch={dynamicCameraPitch:F4} aimY={dynamicAimHeight:F3} fov={dynamicFieldOfView:F2} " +
                          $"pred={predictedCentres.Count} " +
                          $"predMin={FormatBounds(predictedMins)} predMax={FormatBounds(predictedMaxs)} " +
                          $"bodies={string.Join(";", traceBodies)}");
            }

            if (Time.frameCount % 15 == 0)
            {
                // the framing is measured, not asserted: the body height on
                // screen and the camera's own angle are written down so the
                // capture can be checked against the numbers
                var euler = labCamera.transform.rotation.eulerAngles;
                var bodyFraction = 0f;
                var fractions = new List<float>();
                foreach (var slot in driver.ensemble)
                {
                    var smr = slot.member?.Instance?.GetComponentInChildren<SkinnedMeshRenderer>();
                    if (smr == null)
                    {
                        continue;
                    }

                    // the camera frames every rendered performer, so the
                    // reading follows the same set.
                    if (!slot.visible)
                    {
                        continue;
                    }

                    slot.member.MeasureCoreBody(out var bodyMin, out var bodyMax);
                    if (bodyMax == bodyMin)
                    {
                        continue;
                    }

                    var mid = (bodyMin + bodyMax) * 0.5f;
                    var top = labCamera.WorldToViewportPoint(new Vector3(mid.x, bodyMax.y, mid.z));
                    var bottom = labCamera.WorldToViewportPoint(new Vector3(mid.x, bodyMin.y, mid.z));

                    var fraction = Mathf.Abs(top.y - bottom.y);
                    fractions.Add(fraction);
                    bodyFraction = Mathf.Max(bodyFraction, fraction);
                }

                var perDancer = new List<string>();
                var offFrame = 0;
                var framed = 0;
                foreach (var slot in driver.ensemble)
                {
                    var smr = slot.member?.Instance?.GetComponentInChildren<SkinnedMeshRenderer>();
                    if (smr == null)
                    {
                        continue;
                    }

                    // the camera frames every rendered performer, so the
                    // containment check follows the same set.
                    if (!slot.visible)
                    {
                        continue;
                    }

                    framed++;
                    slot.member.MeasureCoreBody(out var bodyMin, out var bodyMax);
                    if (bodyMax == bodyMin)
                    {
                        continue;
                    }

                    var bodyMid = (bodyMin + bodyMax) * 0.5f;
                    var centre = labCamera.WorldToViewportPoint(bodyMid);
                    var top = labCamera.WorldToViewportPoint(new Vector3(bodyMid.x, bodyMax.y, bodyMid.z));
                    var bottom = labCamera.WorldToViewportPoint(new Vector3(bodyMid.x, bodyMin.y, bodyMid.z));
                    var sideA = labCamera.WorldToViewportPoint(new Vector3(bodyMin.x, bodyMid.y, bodyMid.z));
                    var sideB = labCamera.WorldToViewportPoint(new Vector3(bodyMax.x, bodyMid.y, bodyMid.z));

                    // the camera looks toward negative z, so its right is the
                    // world's negative x. the two ends of the body are ordered
                    // on screen rather than by their world coordinate.
                    var leftX = Mathf.Min(sideA.x, sideB.x);
                    var rightX = Mathf.Max(sideA.x, sideB.x);
                    var topY = Mathf.Max(top.y, bottom.y);
                    var bottomY = Mathf.Min(top.y, bottom.y);

                    // a performer is out of frame when any corner of her body
                    // falls outside the picture.
                    var inside = centre.z > 0f &&
                                 topY <= 1f && bottomY >= 0f &&
                                 leftX >= -1f && rightX <= 1f;
                    if (!inside)
                    {
                        offFrame++;
                    }

                    var core = slot.member.CoreCentre;
                    var coreViewport = labCamera.WorldToViewportPoint(core);
                    perDancer.Add(
                        $"z={centre.z:F2} vp=({centre.x:F2},{centre.y:F2}) h={Mathf.Abs(top.y - bottom.y):F3} " +
                        $"x=({leftX:F2},{rightX:F2}) core=({coreViewport.x:F3},{coreViewport.z:F2}) " +
                        $"{(inside ? "in" : "OUT")}");
                }

                Debug.Log("[dancelab] DANCER " + string.Join(" ", perDancer));
                Debug.Log($"[dancelab] CONTAIN framed={framed} offFrame={offFrame}");

                fractions.Sort();
                var medianFraction = fractions.Count > 0 ? fractions[fractions.Count / 2] : 0f;
                var inBand = 0;
                foreach (var f in fractions)
                {
                    if (f >= 0.24f && f <= 0.45f)
                    {
                        inBand++;
                    }
                }

                Debug.Log($"[dancelab] DYNCAM x={focusX:F3} z={focusZ:F3} dist={dynamicCameraDistance:F3} " +
                          $"body={bodyFraction:F3} median={medianFraction:F3} pitch={dynamicCameraPitch * Mathf.Rad2Deg:F2} " +
                          $"yaw={euler.y:F2} roll={euler.z:F2} " +
                          $"height={driver.CastBodyHeight():F3} fit={fit:F3} bodyD={bodyDistance:F3} " +
                          $"readD={readableDistance:F3} clear={dynamicClearanceFloor:F3} " +
                          $"spread={(max.x - min.x):F3}x{(max.z - min.z):F3} " +
                          $"pred={ProjectedBodyFraction(dynamicCameraDistance, dynamicCameraPitch, bodyHeight, bodyPlace, aim):F3} " +
                          $"atBodyD={ProjectedBodyFraction(bodyDistance, dynamicCameraPitch, bodyHeight, bodyPlace, aim):F3} " +
                          $"bh={bodyHeight:F3} solved={solvedDistance:F3} " +
                          $"fVel={distanceFollower.Velocity:F3} fAcc={(dynamicFollowResponse * dynamicFollowResponse * (solvedDistance - dynamicCameraDistance) - 2f * dynamicFollowResponse * distanceFollower.Velocity):F3} " +
                          $"step={cameraFollowStep:F4} resp={dynamicFollowResponse:F2} " +
                          $"place=({bodyPlace.x:F2},{bodyPlace.z:F2}) aim=({aim.x:F2},{aim.z:F2}) " +
                          $"n={fractions.Count} inband={inBand} " +
                          $"tgtMeas={TargetMeasuredFraction(bodyPlace):F3} tgtY={bodyPlace.y:F3}");
            }
        }

        /// <summary>
        /// The closest distance along the locked camera ray at which the cast's
        /// spread still fits the frame sideways.
        ///
        /// the framing is a body-height target, not a fit-everything pull-back.
        /// demanding that every corner of the group's box sit inside the frame
        /// pushed the lens far enough back that the performers shrank to a
        /// tenth of the frame. the spread only decides how wide the shot has to
        /// be, so it is fitted sideways and the body height sets the distance.
        /// </summary>
        /// <summary>
        /// How many performers the concert is showing right now.
        /// </summary>
        private int VisibleCastCount()
        {
            var count = 0;
            foreach (var slot in driver.ensemble)
            {
                if (slot.member?.Instance != null && slot.visible)
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// Works out the pitch at which the live cast reads best in the frame.
        /// a cast that stands deep into the stage needs a shallower angle,
        /// because a steep angle shortens the depth the frame covers and the
        /// shot has to pull back far enough for the bodies to shrink.
        ///
        /// the pitch is chosen once, so the horizon stays where it is for the
        /// whole concert.
        /// </summary>
        private float SolveSpreadPitch(float bodyHeight, float tanVertical, float rise)
        {
            if (bodyHeight <= 0f || rise <= 0f)
            {
                return 0f;
            }

            var places = new List<Vector3>();
            driver.CollectLivePlaces(places);
            if (places.Count < 2)
            {
                return 0f;
            }

            // the pitch and the distance pull against each other: a steeper
            // angle foreshortens the depth away but pushes the lens back, and
            // a shallower one shows more depth but flattens the shot.
            //
            // the angle that wins is the one that leaves the cast reading
            // largest as a group. the smallest performer alone is the wrong
            // measure, because a shallow angle always makes the smallest one
            // bigger by shortening the depth the frame has to cover, which
            // pushed the answer to the shallow end of the range every time.
            //
            // the nearest performer is capped instead, because a performer who
            // fills more than half the picture hides everyone behind her.
            var aspect = labCamera.aspect > 0.1f ? labCamera.aspect : 16f / 9f;
            var tanHorizontal = tanVertical * aspect;
            var bestPitch = 0f;
            var bestReading = 0f;

            for (var step = 0; step <= 24; step++)
            {
                var candidate = Mathf.Deg2Rad * Mathf.Lerp(dynamicMinCameraPitch, dynamicMaxCameraPitch, step / 24f);
                var reading = CastReadingAtPitch(places, candidate, bodyHeight, tanVertical, tanHorizontal);
                if (reading > bestReading)
                {
                    bestReading = reading;
                    bestPitch = candidate;
                }
            }

            return bestPitch;
        }

        /// <summary>
        /// How large the cast reads at a candidate pitch, with the lens placed
        /// at the closest distance that still holds the whole cast inside the
        /// frame. the score is the middle performer's share of the frame
        /// height.
        /// </summary>
        private float CastReadingAtPitch(
            List<Vector3> places,
            float pitch,
            float bodyHeight,
            float tanVertical,
            float tanHorizontal)
        {
            var mins = new List<Vector3>();
            var maxs = new List<Vector3>();
            var centres = new List<Vector3>();
            CollectLiveBounds(mins, maxs, centres);
            if (centres.Count == 0)
            {
                return 0f;
            }

            var focusX = 0f;
            var focusZ = 0f;
            for (var i = 0; i < centres.Count; i++)
            {
                focusX += centres[i].x;
                focusZ += centres[i].z;
            }

            focusX /= centres.Count;
            focusZ /= centres.Count;
            var focus = new Vector3(focusX, dynamicAimHeight, focusZ);

            // the closest distance that holds every performer in the frame
            var fit = 0f;
            for (var i = 0; i < centres.Count; i++)
            {
                for (var corner = 0; corner < 8; corner++)
                {
                    var cornerPoint = new Vector3(
                        (corner & 1) == 0 ? mins[i].x : maxs[i].x,
                        (corner & 2) == 0 ? mins[i].y : maxs[i].y,
                        (corner & 4) == 0 ? mins[i].z : maxs[i].z);
                    var offset = cornerPoint - focus;
                    var k = offset.y * Mathf.Sin(pitch) + offset.z * Mathf.Cos(pitch);
                    var side = Mathf.Abs(offset.x);
                    var up = Mathf.Abs(offset.y * -Mathf.Cos(pitch) + offset.z * Mathf.Sin(pitch));
                    fit = Mathf.Max(fit, k + side / tanHorizontal);
                    fit = Mathf.Max(fit, k + up / tanVertical);
                }
            }

            if (fit <= 0.1f)
            {
                return 0f;
            }

            // every performer's share of the frame height at that distance
            var fractions = new List<float>();
            var lens = focus + new Vector3(0f, Mathf.Sin(pitch), Mathf.Cos(pitch)) * fit;
            for (var i = 0; i < centres.Count; i++)
            {
                var mid = (mins[i] + maxs[i]) * 0.5f;
                var top = ProjectedUp(lens, new Vector3(mid.x, maxs[i].y, mid.z), pitch, tanVertical);
                var bottom = ProjectedUp(lens, new Vector3(mid.x, mins[i].y, mid.z), pitch, tanVertical);
                fractions.Add(Mathf.Abs(top - bottom) * 0.5f);
            }

            fractions.Sort();

            // the score is the middle performer's share of the frame height.
            // a performer who fills more than the ceiling is held back by the
            // shot itself, which moves the lens out until she fits, so the
            // angle is not rejected here.
            return fractions[fractions.Count / 2];
        }

        /// <summary>
        /// The smallest body on screen at a candidate pitch, with the lens
        /// placed at the closest distance that still holds the whole cast
        /// inside the frame. zero means the cast does not fit at that angle.
        /// </summary>
        private float SmallestBodyFractionAtPitch(
            List<Vector3> places,
            float pitch,
            float bodyHeight,
            float tanVertical,
            float tanHorizontal)
        {
            // the angle is chosen against the same containment rule the fit
            // solver uses, so the two agree on which performers are in the
            // shot. the body extent is read from the live performers, so an
            // angle that looks right for the places can still crop a wide
            // performer's shoulders.
            var mins = new List<Vector3>();
            var maxs = new List<Vector3>();
            var centres = new List<Vector3>();
            CollectLiveBounds(mins, maxs, centres);
            if (centres.Count == 0)
            {
                return 0f;
            }

            // the aim point is the middle of the bodies themselves, which is
            // the same point the fit solver measures from. taking it from
            // the places instead put the two solvers on different axes and
            // the angle was chosen for a framing the shot never used.
            var focusX = 0f;
            var focusZ = 0f;
            for (var i = 0; i < centres.Count; i++)
            {
                focusX += centres[i].x;
                focusZ += centres[i].z;
            }

            focusX /= centres.Count;
            focusZ /= centres.Count;

            // the scan runs over the whole range and keeps the closest distance
            // at which every performer is inside the frame. the constraint is
            // not monotonic, because a performer near the lens gains room as
            // the lens backs away while one further back runs out of it, so
            // the scan cannot stop at the first distance that fails.
            var smallest = 0f;
            for (var step = 1; step <= 200; step++)
            {
                var distance = step * 0.25f;
                var holds = true;
                var fraction = float.MaxValue;
                for (var i = 0; i < centres.Count; i++)
                {
                    var offset = centres[i] - new Vector3(focusX, dynamicAimHeight, focusZ);
                    var k = offset.y * Mathf.Sin(pitch) + offset.z * Mathf.Cos(pitch);
                    var depth = distance - k;
                    if (depth <= 0.1f)
                    {
                        holds = false;
                        break;
                    }

                    var side = 0f;
                    var up = 0f;
                    for (var corner = 0; corner < 8; corner++)
                    {
                        var cornerPoint = new Vector3(
                            (corner & 1) == 0 ? mins[i].x : maxs[i].x,
                            (corner & 2) == 0 ? mins[i].y : maxs[i].y,
                            (corner & 4) == 0 ? mins[i].z : maxs[i].z);
                        var cornerOffset = cornerPoint - new Vector3(focusX, dynamicAimHeight, focusZ);
                        side = Mathf.Max(side, Mathf.Abs(cornerOffset.x));
                        up = Mathf.Max(up, Mathf.Abs(cornerOffset.y * -Mathf.Cos(pitch) +
                                                    cornerOffset.z * Mathf.Sin(pitch)));
                    }

                    if (side > depth * tanHorizontal || up > depth * tanVertical)
                    {
                        holds = false;
                        break;
                    }

                    fraction = Mathf.Min(fraction, bodyHeight * Mathf.Cos(pitch) / (2f * depth * tanVertical));
                }

                if (!holds)
                {
                    continue;
                }

                if (smallest == 0f)
                {
                    smallest = fraction;
                }
            }

            return smallest;
        }

        /// <summary>
        /// The share of the frame height a standing body fills when the lens
        /// sits a given distance back from the aim point.
        ///
        /// the body is projected from its two ends rather than scaled by the
        /// cosine of the pitch. the ends sit at different depths, so the
        /// cosine alone puts the body a third too small in the picture and
        /// the camera pulled back further than the framing asked for.
        ///
        /// the body stands at its own place in the room, so the geometry is
        /// solved in world space and the lens distance is the only thing that
        /// moves.
        ///
        /// the share is of the whole frame height, so a body filling a third
        /// of the picture comes out at a third.
        /// </summary>
        private float ProjectedBodyFraction(
            float lensDistance,
            float pitch,
            float bodyHeight,
            Vector3 bodyPlace,
            Vector3 aim)
        {
            if (bodyHeight <= 0f)
            {
                return 0f;
            }

            var tanVertical = Mathf.Tan(dynamicFieldOfView * 0.5f * Mathf.Deg2Rad);
            var lens = aim + new Vector3(0f, Mathf.Sin(pitch), Mathf.Cos(pitch)) * lensDistance;

            // the body is measured from the live bones rather than from a
            // standing height at the root, because the dancer is bent and
            // turned by the dance and the root sits well below the middle of
            // the body. measuring from the root put the model's feet below
            // the real feet and the model's head below the real head, so the
            // solver aimed the lens for a body that was never in the shot.
            var bodyMin = Vector3.zero;
            var bodyMax = Vector3.zero;
            if (!TryMeasureBodyAt(bodyPlace, out bodyMin, out bodyMax))
            {
                return 0f;
            }

            var mid = (bodyMin + bodyMax) * 0.5f;
            var top = ProjectedUp(lens, new Vector3(mid.x, bodyMax.y, mid.z), pitch, tanVertical);
            var bottom = ProjectedUp(lens, new Vector3(mid.x, bodyMin.y, mid.z), pitch, tanVertical);
            return Mathf.Abs(top - bottom) * 0.5f;
        }

        /// <summary>
        /// Finds the live body that stands at the given place and measures its
        /// bones.
        /// </summary>
        private bool TryMeasureBodyAt(Vector3 place, out Vector3 min, out Vector3 max)
        {
            min = Vector3.zero;
            max = Vector3.zero;
            var found = false;
            foreach (var slot in driver.ensemble)
            {
                if (slot.member?.Instance == null || !slot.visible)
                {
                    continue;
                }

                if ((slot.member.CoreCentre - place).sqrMagnitude > 0.04f)
                {
                    continue;
                }

                slot.member.MeasureCoreBody(out min, out max);
                return max != min;
            }

            return found;
        }

        /// <summary>
        /// The share of the frame height the target body actually occupies,
        /// measured the same way the framing reading is measured.
        /// </summary>
        private float TargetMeasuredFraction(Vector3 bodyPlace)
        {
            var best = 0f;
            foreach (var slot in driver.ensemble)
            {
                if (slot.member?.Instance == null || !slot.visible)
                {
                    continue;
                }

                var place = slot.member.CoreCentre;
                if ((place - bodyPlace).sqrMagnitude > 0.04f)
                {
                    continue;
                }

                slot.member.MeasureLiveBody(out var bodyMin, out var bodyMax);
                if (bodyMax == bodyMin)
                {
                    continue;
                }

                var mid = (bodyMin + bodyMax) * 0.5f;
                var top = labCamera.WorldToViewportPoint(new Vector3(mid.x, bodyMax.y, mid.z));
                var bottom = labCamera.WorldToViewportPoint(new Vector3(mid.x, bodyMin.y, mid.z));
                best = Mathf.Max(best, Mathf.Abs(top.y - bottom.y));
            }

            return best;
        }

        private static float ProjectedUp(Vector3 lens, Vector3 point, float pitch, float tanVertical)
        {
            var offset = point - lens;
            var forward = -new Vector3(0f, Mathf.Sin(pitch), Mathf.Cos(pitch));
            var up = new Vector3(0f, Mathf.Cos(pitch), -Mathf.Sin(pitch));
            var depth = Vector3.Dot(offset, forward);
            if (depth <= 0.1f)
            {
                return 0f;
            }

            return Vector3.Dot(offset, up) / (depth * tanVertical);
        }

        /// <summary>
        /// The distance at which a standing body fills the target share of
        /// the frame at the current pitch. the share shrinks as the lens
        /// backs away, so the distance is found by walking out from the aim
        /// point until the body reaches the target.
        ///
        /// the body is measured at the depth it actually sits at, which is
        /// the lens distance less how far the dancer stands along the lens
        /// from the aim point. a body that stands further from the lens than
        /// the aim point is further away and reads smaller.
        /// </summary>
        private float DistanceForBodyFraction(
            float pitch,
            float bodyHeight,
            float target,
            Vector3 bodyPlace,
            Vector3 aim)
        {
            if (bodyHeight <= 0f || target <= 0.001f)
            {
                return 0f;
            }

            // the body fills less of the frame as the lens backs away, and
            // more of it as the lens comes in, so the distance is bracketed
            // by a walk out from close to the aim point.
            var low = 0.5f;
            var high = 200f;
            for (var step = 0; step < 40; step++)
            {
                var mid = (low + high) * 0.5f;
                if (ProjectedBodyFraction(mid, pitch, bodyHeight, bodyPlace, aim) > target)
                {
                    low = mid;
                }
                else
                {
                    high = mid;
                }
            }

            return (low + high) * 0.5f;
        }

        private float FitDynamicDistance(float focusX, float focusZ, float bodyHeight)
        {
            var mins = new List<Vector3>();
            var maxs = new List<Vector3>();
            var centres = new List<Vector3>();
            CollectLiveBounds(mins, maxs, centres);
            if (centres.Count == 0)
            {
                return 0f;
            }

            var tanVertical = Mathf.Tan(dynamicFieldOfView * 0.5f * Mathf.Deg2Rad);
            var aspect = labCamera.aspect > 0.1f ? labCamera.aspect : 16f / 9f;
            var tanHorizontal = tanVertical * aspect;
            // the span rule decides how wide the shot is. the corner dancers'
            // OWN CENTRES reach the requested share of the frame's half
            // width, so the group fills the picture and the margin past each
            // corner dancer is whatever is left over.
            var spanFill = Mathf.Clamp(dynamicCastSpanFill, 0.2f, 1f);
            var heightFill = Mathf.Clamp(dynamicCastHeightFraction, 0.3f, 1f);

            // the distance at which the whole cast is inside the frame is
            // solved from the projection itself rather than from the group's
            // width alone. a dancer who stands near the lens and far to the
            // side needs more room than the group's width says, because the
            // frame is narrower at his depth.
            //
            // with the camera at focus + ray * distance, a dancer's depth along
            // the lens is distance - k, where k is how far his own place sits
            // from the aim point along the ray. his sideways offset has to fit
            // inside the frame's half width at that depth, which gives the
            // distance he needs.
            //
            // the offsets carry the body's own half width and half height, so
            // the constraint holds a whole performer inside the frame rather
            // than only her centre point.
            var focus = new Vector3(focusX, dynamicAimHeight, focusZ);
            var required = 0f;

            for (var i = 0; i < centres.Count; i++)
            {
                // the body's own corners are projected onto the camera's
                // axes, so the solver holds what the dancer actually occupies
                // inside the frame.
                //
                // each corner is solved on its own. a corner that sits both
                // deep and far to the side needs the distance that covers
                // both at once, and taking the deepest corner for the depth
                // and the widest for the side and adding them together asked
                // for more room than the picture has.
                for (var corner = 0; corner < 8; corner++)
                {
                    var cornerPoint = new Vector3(
                        (corner & 1) == 0 ? mins[i].x : maxs[i].x,
                        (corner & 2) == 0 ? mins[i].y : maxs[i].y,
                        (corner & 4) == 0 ? mins[i].z : maxs[i].z);
                    var offset = cornerPoint - focus;
                    var cornerK = offset.y * Mathf.Sin(dynamicCameraPitch) +
                                  offset.z * Mathf.Cos(dynamicCameraPitch);
                    var cornerSide = Mathf.Abs(offset.x);
                    var cornerUp = Mathf.Abs(offset.y * -Mathf.Cos(dynamicCameraPitch) +
                                             offset.z * Mathf.Sin(dynamicCameraPitch));

                    if (tanHorizontal > 0.001f)
                    {
                        // the core has to be inside the frame.
                        required = Mathf.Max(required, cornerK + cornerSide / tanHorizontal);

                        // the corner dancers' centres reach the requested
                        // share of the half width. the dancer's own reach is
                        // not part of this: an outstretched hand would zoom
                        // the shot every time she turned.
                        var centreOffset = centres[i] - focus;
                        var centreK = centreOffset.y * Mathf.Sin(dynamicCameraPitch) +
                                      centreOffset.z * Mathf.Cos(dynamicCameraPitch);
                        var centreSide = Mathf.Abs(centreOffset.x);
                        required = Mathf.Max(required, centreK + centreSide / (tanHorizontal * spanFill));
                    }

                    if (tanVertical > 0.001f)
                    {
                        required = Mathf.Max(required, cornerK + cornerUp / (tanVertical * heightFill));
                    }
                }
            }

            // the cast that will arrive at the concert's next authored cut is
            // held by the same fit, so the lens is already far enough back when
            // the cut lands.
            for (var i = 0; i < predictedCentres.Count; i++)
            {
                for (var corner = 0; corner < 8; corner++)
                {
                    var cornerPoint = new Vector3(
                        (corner & 1) == 0 ? predictedMins[i].x : predictedMaxs[i].x,
                        (corner & 2) == 0 ? predictedMins[i].y : predictedMaxs[i].y,
                        (corner & 4) == 0 ? predictedMins[i].z : predictedMaxs[i].z);
                    var offset = cornerPoint - focus;
                    var cornerK = offset.y * Mathf.Sin(dynamicCameraPitch) +
                                  offset.z * Mathf.Cos(dynamicCameraPitch);
                    var cornerSide = Mathf.Abs(offset.x);
                    var cornerUp = Mathf.Abs(offset.y * -Mathf.Cos(dynamicCameraPitch) +
                                             offset.z * Mathf.Sin(dynamicCameraPitch));

                    if (tanHorizontal > 0.001f)
                    {
                        // the core has to be inside the frame.
                        required = Mathf.Max(required, cornerK + cornerSide / tanHorizontal);

                        // the arriving corner dancers' centres reach the same
                        // share of the half width, so the shot does not widen
                        // and narrow again as they come in.
                        var centreOffset = predictedCentres[i] - focus;
                        var centreK = centreOffset.y * Mathf.Sin(dynamicCameraPitch) +
                                      centreOffset.z * Mathf.Cos(dynamicCameraPitch);
                        var centreSide = Mathf.Abs(centreOffset.x);
                        required = Mathf.Max(required, centreK + centreSide / (tanHorizontal * spanFill));
                    }

                    if (tanVertical > 0.001f)
                    {
                        required = Mathf.Max(required, cornerK + cornerUp / (tanVertical * heightFill));
                    }
                }
            }

            return required;
        }

        /// <summary>
        /// Extra pull-back, in metres, from the border zoom (owner goal N10):
        /// <c>k * pow(maxEdgeProximity, p)</c> with p &gt;= 2, measured against
        /// the LIVE viewport of the visible cast's centres. The curve shape is
        /// the owner's own: slow growth while a dancer is off centre but
        /// nowhere near the border, sharply accelerating in the last stretch
        /// before the edge so nobody exits the shot.
        /// <para>
        /// Horizontal edge proximity ONLY. The vertical framing deliberately
        /// lets bodies reach <see cref="dynamicCastHeightFraction"/> of the
        /// half height, so a vertical term would fight the settled framing on
        /// every frame instead of guarding the border. The trigger share sits
        /// at the tightened span fill, so a formation resting exactly on the
        /// width rule contributes nothing and the tighter framing survives;
        /// the term lives for the transients — cast changes, wide staging and
        /// follower lag — where a dancer really crowds the edge.
        /// </para>
        /// <para>
        /// Allocation-free: one pass over the ensemble, struct math only. The
        /// term only ever ADDS distance, so it can never crop anyone; the hard
        /// containment floor (rawFit + readable + clearance, ascending
        /// unimpeded) carries the guarantee independently of this shaping.
        /// </para>
        /// </summary>
        private float SolveBorderZoomWidening()
        {
            if (labCamera == null || driver == null)
            {
                return 0f;
            }

            var trigger = Mathf.Clamp(dynamicBorderZoomTrigger, 0.05f, 0.95f);
            var span = 1f - trigger;
            if (span <= 0.001f)
            {
                return 0f;
            }

            var maxProximity = 0f;
            foreach (var slot in driver.ensemble)
            {
                if (slot.member?.Instance == null || !slot.visible)
                {
                    continue;
                }

                var vp = labCamera.WorldToViewportPoint(slot.member.CoreCentre);
                if (vp.z <= 0.05f)
                {
                    // behind the lens: not a border case this term can serve
                    continue;
                }

                // |ndc| in half-width units: 0 at the frame centre, 1 at the edge
                var edgeShare = Mathf.Abs(vp.x - 0.5f) * 2f;
                var proximity = (edgeShare - trigger) / span;
                maxProximity = Mathf.Max(maxProximity, Mathf.Clamp01(proximity));
            }

            if (maxProximity <= 0f)
            {
                return 0f;
            }

            return dynamicBorderZoomGain *
                   Mathf.Pow(maxProximity, dynamicBorderZoomExponent);
        }

        private static string FormatBounds(List<Vector3> bounds)
        {
            if (bounds == null || bounds.Count == 0)
            {
                return "-";
            }

            var min = bounds[0];
            var max = bounds[0];
            for (var i = 1; i < bounds.Count; i++)
            {
                min = Vector3.Min(min, bounds[i]);
                max = Vector3.Max(max, bounds[i]);
            }

            return $"{min.x:F1},{min.z:F1}..{max.x:F1},{max.z:F1}";
        }

        /// <summary>
        /// Turns the concert's predicted future places into body-sized bounds,
        /// so the fit solver can hold the cast that will arrive at the next
        /// cut before the cut lands.
        /// </summary>
        private void CollectPredictedBounds(
            List<Vector3> predictedPlaces,
            float bodyHeight,
            bool hasPrediction)
        {
            predictedMins.Clear();
            predictedMaxs.Clear();
            predictedCentres.Clear();
            if (!hasPrediction || predictedPlaces == null || predictedPlaces.Count == 0)
            {
                return;
            }

            var halfHeight = Mathf.Max(0.1f, bodyHeight * 0.5f);
            var halfWidth = Mathf.Max(0.1f, bodyHeight * dynamicBodyWidthShare * 0.5f);
            for (var i = 0; i < predictedPlaces.Count; i++)
            {
                var place = predictedPlaces[i];
                var bodyMin = new Vector3(
                    place.x - halfWidth,
                    0f,
                    place.z - halfWidth);
                var bodyMax = new Vector3(
                    place.x + halfWidth,
                    halfHeight * 2f,
                    place.z + halfWidth);
                predictedMins.Add(bodyMin);
                predictedMaxs.Add(bodyMax);
                predictedCentres.Add((bodyMin + bodyMax) * 0.5f);
            }
        }

        /// <summary>
        /// The bodies of the performers the concert is showing. the framing
        /// holds whole bodies inside the frame, so it needs where each body
        /// actually reaches and not just the place she stands on.
        ///
        /// the width comes from the body itself rather than from the mesh
        /// bounds. the skinned mesh's box is the whole animation envelope, so
        /// it is as wide as an outstretched arm and it grows as the dance
        /// reaches out. framing against it pushed the lens far back and the
        /// performers came out tiny.
        ///
        /// the top and the bottom are the body's own reaches, so the solver
        /// measures the head and the feet rather than the middle of the mesh
        /// box. the middle of the box sits at the waist, and adding a half
        /// stature to it counted the body twice over.
        /// </summary>
        private void CollectLiveBounds(
            List<Vector3> mins,
            List<Vector3> maxs,
            List<Vector3> centres)
        {
            mins.Clear();
            maxs.Clear();
            centres.Clear();

            // the practice room renders every member on every frame, so the
            // whole rendered cast sets the shot. the concert's own shot list
            // only names who the official film was showing, and framing that
            // subset zoomed the lens onto one dancer while the other four
            // stood outside the frame.
            foreach (var slot in driver.ensemble)
            {
                if (slot.member?.Instance == null)
                {
                    continue;
                }

                if (!slot.visible)
                {
                    continue;
                }

                // the shot frames each performer's CORE, not her whole
                // reach. a dancer who twirls throws an outstretched hand out
                // past her own centre, and a shot that framed the hand
                // zoomed and panned every time she turned. the core holds
                // still through a turn, so the shot holds still with it.
                slot.member.MeasureCoreBody(out var bodyMin, out var bodyMax);
                if (bodyMax == bodyMin)
                {
                    continue;
                }

                // the fit is solved against each performer's own corners, so
                // the constraint holds every dancer exactly. the fit's
                // RESULT jumps when the cast changes, and that jump is
                // handled by the fit follower, which is where the
                // continuity belongs.
                mins.Add(bodyMin);
                maxs.Add(bodyMax);
                centres.Add(slot.member.CoreCentre);
            }
        }

        // the gimbal's followers. they carry velocity, so the camera's
        // acceleration stays continuous when the target moves.
        private readonly CameraFollowerVector focusFollower = new CameraFollowerVector();
        private readonly CameraFollower distanceFollower = new CameraFollower();
        private readonly CameraFollower clearanceFollower = new CameraFollower();
        private float dynamicCeilingFloor;
        private bool dynamicCeilingSeeded;
        private bool dynamicCutPending;
        private bool dynamicFramingHeld;
        private float dynamicHeldDistance;
        private readonly CameraBoxFollower boxFollower = new CameraBoxFollower();
        private double cameraFollowSongTime = -1.0;
        private float cameraFollowStep;

        private readonly List<Vector3> predictedMins = new List<Vector3>();
        private readonly List<Vector3> predictedMaxs = new List<Vector3>();
        private readonly List<Vector3> predictedCentres = new List<Vector3>();

        private Vector3 min;
        private Vector3 max;
        private float dynamicClearanceFloor;
        private bool dynamicClearanceSeeded;
        private float dynamicCameraDistance;
        private float dynamicCameraPitch;

        // the locked angle is settled once the cast has assembled, and it
        // holds for the rest of the concert. the solver runs every frame and
        // moves the TARGET; only the bounded follower ever writes the camera's
        // actual angle, so a swinging solver produces a rate-limited ease
        // instead of a cut.
        private bool dynamicPitchLocked;
        private float dynamicPitchTarget;
        private readonly CameraFollower pitchFollower = new CameraFollower();
        private bool dynamicCameraSeeded;

        // the angle's first-frame seed. false until the opening solve lands.
        private bool dynamicPitchSeeded;

        // seconds before the pitch settles when the cast never reaches the
        // lock spread — the duet case that free-swinged for 60 s on 1037
        // while the gate waited for a spread it never got.
        private static float dynamicPitchLockDelay = EnvFloat("DANCE_CAM_PITCH_LOCK_DELAY_S", 8f);

        // --- EXPONENTIAL ZOOM SHAPING -------------------------------------
        //
        // the framing demand is followed LINEARLY today: every wiggle of the
        // cast's spread moves the lens one-for-one, so pose churn reads as
        // the camera constantly zooming in and out. the owner's rule:
        // mostly static unless someone gets REALLY close to leaving the
        // shot — the response to a small change should be exponential,
        // effectively nil, and only a genuinely large sustained change may
        // move the lens.
        //
        // three parts, all on the shared dynamic camera, no song specifics:
        //
        // 1. the soft target passes through a deadband around a held
        //    reference, and the reference itself only glides toward the
        //    demand with an exponential time constant. jitter inside the
        //    band is rejected outright — the shot holds still — while
        //    sustained drift is absorbed by the slow glide instead of
        //    frame-for-frame tracking.
        // 2. the containment floor ASCENDS at the constraint's own rate
        //    exactly as before (nobody is ever cropped), but it only
        //    DESCENDS once the cast has really narrowed by the descent
        //    band, so a fluctuating constraint cannot pump the lens back
        //    and forth through the floor either.
        // 3. being further back than the demand is always safe — the bodies
        //    read smaller but stay in frame — so every rejected correction
        //    errs on the wide side, never the cropped side.
        private static float dynamicZoomDeadband = EnvFloat("DANCE_CAM_ZOOM_DEADBAND_M", 1.5f);

        /// <summary>Time constant of the exponential glide of the held
        /// zoom reference toward the live demand, in seconds.</summary>
        private static float dynamicZoomTau = EnvFloat("DANCE_CAM_ZOOM_TAU_S", 2.5f);

        /// <summary>The narrowing the containment floor must see before it
        /// contracts. metres below the held floor.</summary>
        private static float dynamicZoomDescentBand = EnvFloat("DANCE_CAM_ZOOM_DESCENT_BAND_M", 0.6f);

        // the framing the camera is currently holding between corrections.
        private bool dynamicZoomSeeded;
        private float dynamicZoomAnchor = 12f;

        /// <summary>The lens the dynamic camera frames the cast with.</summary>
        private static float dynamicFieldOfView = EnvFloat("DANCE_CAM_FOV", 40f);

        /// <summary>
        /// The fraction of the frame width the cast may span in the dynamic
        /// view. the camera solves its distance from the cast's live places, so
        /// this is a bound on the shot rather than the target.
        /// </summary>
        private static float dynamicCastHeightFraction = EnvFloat("DANCE_CAM_HEIGHT_FRACTION", 0.9f);

        /// <summary>
        /// The fraction of the frame height one body fills in the dynamic view.
        /// </summary>
        private static float dynamicBodyHeightFraction = EnvFloat("DANCE_CAM_BODY_FRACTION", 0.37f);

        /// <summary>
        /// The share of the frame's half width the corner dancers' centres
        /// reach.
        ///
        /// this is the shot's own width rule, and it is measured on the
        /// dancers' CENTRES rather than on the edge of their reach. an
        /// outstretched hand reaches a long way past a dancer's own centre,
        /// so a rule that framed the reach zoomed and panned every time
        /// somebody turned.
        ///
        /// the owner's settled margin: empty space beyond the outermost
        /// dancer, expressed as padding 0.8 — the frame reaches 0.8 of the
        /// half-span past the corner dancer, which is the same constraint
        /// as centres reaching 1 / (1 + 0.8) = 0.556 of the half width.
        /// the 0.9 default that replaced it left only ten percent of margin
        /// and read as too close; 0.556 restored the wide framing.
        ///
        /// session-controls-v2 (owner goal N10) tightened this to 0.62: the
        /// blanket 0.556 padding pushed the dancers too far from the screen,
        /// and the safety the padding used to carry is now carried by the
        /// EXPONENTIAL border-zoom term below, which stays flat through the
        /// mid range and climbs decisively as a dancer approaches the edge.
        /// 0.62 is a modest zoom-in (about eleven percent larger dancers than
        /// 0.556); DANCE_CAM_SPAN_FILL still overrides it for A/B.
        /// </summary>
        private static float dynamicCastSpanFill = EnvFloat("DANCE_CAM_SPAN_FILL", 0.62f);

        /// <summary>
        /// Metres of extra pull-back the border zoom adds at FULL edge
        /// proximity (owner goal N10). The term is
        /// <c>kGain * pow(proximity, pExponent)</c>, so this is the total
        /// widening when a dancer's centre sits exactly on the frame edge;
        /// mid-range proximity contributes a small fraction of it.
        /// </summary>
        private static float dynamicBorderZoomGain = EnvFloat("DANCE_CAM_BORDER_ZOOM_K_M", 1.0f);

        /// <summary>
        /// The exponent of the border-zoom curve. At 2.5 the response is slow
        /// while a dancer is off centre but nowhere near the border and turns
        /// sharply decisive in the last stretch before the edge, which is the
        /// shape the owner asked for: "slower when the characters are off
        /// center but not close to the border but it increases the closer a
        /// character is to the border".
        /// </summary>
        private static float dynamicBorderZoomExponent = EnvFloat("DANCE_CAM_BORDER_ZOOM_EXP", 2.5f);

        /// <summary>
        /// The edge-share at which the border zoom starts counting. Below it
        /// the term is exactly zero; above it the proximity ramps from 0 to 1
        /// as the outermost centre travels from this share of the half width
        /// to the edge itself.
        /// </summary>
        private static float dynamicBorderZoomTrigger = EnvFloat("DANCE_CAM_BORDER_ZOOM_TRIGGER", 0.62f);

        /// <summary>
        /// How wide a performer's body is, as a share of her standing height.
        /// a body is about a fifth as wide as it is tall, and the mesh's own
        /// box is much wider because it carries the whole animation.
        /// </summary>
        private static float dynamicBodyWidthShare = EnvFloat("DANCE_CAM_BODY_WIDTH_SHARE", 0.2f);

        /// <summary>
        /// How far into the cast's depth the camera aims. zero aims at the
        /// far edge, one aims at the near edge, and a half aims at the
        /// middle of the group.
        /// </summary>
        private static float dynamicAimDepthFraction = EnvFloat("DANCE_CAM_AIM_DEPTH", 0.5f);

        /// <summary>
        /// How far in front of the nearest dancer the lens stays, in metres.
        /// </summary>
        private static float dynamicCameraClearance = EnvFloat("DANCE_CAM_CLEARANCE", 0.75f);

        /// <summary>
        /// The shallowest angle the locked camera may take. below this the shot
        /// reads as the floor rather than as the performers.
        /// </summary>
        private static float dynamicMinCameraPitch = EnvFloat("DANCE_CAM_MIN_PITCH", 8f);

        /// <summary>
        /// The steepest angle the locked camera may take. above this the shot
        /// looks down on the performers instead of at them.
        /// </summary>
        private static float dynamicMaxCameraPitch = EnvFloat("DANCE_CAM_MAX_PITCH", 22f);

        /// <summary>
        /// The smallest fraction of the frame height a body may shrink to when a
        /// formation spreads wide. the reference videos keep their performers
        /// between 24 and 45 percent of frame height, so the camera stops
        /// pulling back rather than shrinking the cast to nothing. a performer
        /// who is genuinely outside the concert's own shot stays outside ours.
        /// </summary>
        private static float dynamicMinBodyHeightFraction = EnvFloat("DANCE_CAM_MIN_BODY_FRACTION", 0.24f);

        /// <summary>
        /// The largest fraction of the frame height the nearest dancer may fill.
        /// The reference videos keep their performers between 24 and 45 percent
        /// of frame height, so the dancer closest to the lens stays inside that
        /// band and the group is never framed from the inside.
        /// </summary>
        private static float dynamicMaxBodyHeightFraction = EnvFloat("DANCE_CAM_MAX_BODY_FRACTION", 0.45f);

        // how far the cast has to spread before the locked angle is settled
        private static float dynamicPitchLockSpread = EnvFloat("DANCE_CAM_PITCH_LOCK_SPREAD", 2.5f);

        /// <summary>The height the locked camera ray points at.</summary>
        private static float dynamicAimHeight = EnvFloat("DANCE_CAM_AIM_HEIGHT", 0.9f);

        /// <summary>
        /// The gimbal's spring frequency in radians per second. a higher value
        /// reaches a new framing sooner, a lower one gives the camera more
        /// weight. the old first-order lag was equivalent to about 3 per
        /// second, so this starts near that.
        /// </summary>
        private static float dynamicFollowResponse = EnvFloat("DANCE_CAM_FOLLOW_RESPONSE", 1.1f);

        /// <summary>
        /// The fastest the camera may dolly or truck, in metres per second.
        /// the measured build reached 1.8 m/s at the 95th percentile and
        /// 2 m in a single frame, which read as a jump rather than a move.
        /// the cap keeps the shot's own pace below the speed a viewer reads
        /// as deliberate.
        /// </summary>
        private static float dynamicFollowMaxSpeed = EnvFloat("DANCE_CAM_FOLLOW_MAX_SPEED", 1.2f);

        /// <summary>
        /// The largest acceleration the camera may apply, in metres per second
        /// squared. this is the gimbal's weight: it bounds how hard the camera
        /// can change its speed.
        /// </summary>
        private static float dynamicFollowMaxAcceleration = EnvFloat("DANCE_CAM_FOLLOW_MAX_ACCEL", 3f);
        private static float dynamicFollowFeedforward = EnvFloat("DANCE_CAM_FOLLOW_FEEDFORWARD", 0f);

        /// <summary>
        /// How fast the cast's framing envelope may expand, in metres per
        /// second. a performer who steps out has to be inside the shot
        /// straight away, but the envelope's own edge is what the camera
        /// aims at, so an expand faster than the camera's own dolly makes
        /// the aim point run away from the shot.
        /// </summary>
        private static float dynamicBoxExpandSpeed = EnvFloat("DANCE_CAM_BOX_EXPAND", 2.5f);

        /// <summary>
        /// How fast the cast's framing envelope may contract, in metres per
        /// second. the cast closing up does not pull the shot in around her.
        /// </summary>
        private static float dynamicBoxContractSpeed = EnvFloat("DANCE_CAM_BOX_CONTRACT", 1f);
        private static float dynamicBoxExpandAcceleration =
            EnvFloat("DANCE_CAM_BOX_EXPAND_ACCEL", 12f);
        private static float dynamicBoxFeedforward = EnvFloat("DANCE_CAM_BOX_FEEDFORWARD", 1f);
        /// <summary>
        /// How far ahead the camera looks for the concert's next authored cut.
        /// the formation track and the motion schedule are the concert's own
        /// data, so the camera can prepare for a cut without a future frame.
        /// </summary>
        private static float dynamicCutHorizon = EnvFloat("DANCE_CAM_CUT_HORIZON", 1f);

        /// <summary>
        /// The fastest the containment floor may move, in metres per second.
        /// the floor is the camera's guarantee that every performer is inside
        /// the frame, so it has to be able to keep up with a cast that
        /// spreads, but it must not outrun the shot. the measured build moved
        /// the lens 2 m in a single frame when this cap was 30 m/s, and the
        /// shot read as a series of jumps rather than a camera.
        /// </summary>
        private static float dynamicCeilingMaxSpeed = EnvFloat("DANCE_CAM_CEILING_MAX_SPEED", 2f);
        private static float dynamicPitchResponse = EnvFloat("DANCE_CAM_PITCH_RESPONSE", 2f);
        private static float dynamicPitchMaxSpeed = EnvFloat("DANCE_CAM_PITCH_MAX_SPEED", 0.6f);
        private static float dynamicPitchMaxAcceleration = EnvFloat("DANCE_CAM_PITCH_MAX_ACCEL", 3f);
        private static bool dynamicCameraTrace =
            System.Environment.GetEnvironmentVariable("DANCE_CAM_TRACE") == "1";

        /// <summary>
        /// Keeps the dance room in step with the cast's opening arrangement, so
        /// the room is a fixed physical space the cast starts in the middle of.
        /// The room's own size is fixed by the player, and the camera frames
        /// the dancers rather than the room.
        /// </summary>
        /// <summary>
        /// Reads a tuning value from the environment, falling back to the
        /// value the shot was built with. the camera's framing is operator
        /// adjustable so a new concert does not need a rebuild.
        /// </summary>
        private static float EnvFloat(string name, float fallback)
        {
            var raw = System.Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrEmpty(raw))
            {
                return fallback;
            }

            if (float.TryParse(raw, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var value))
            {
                return value;
            }

            return fallback;
        }

        private static int EnvInt(string name, int fallback)
        {
            var raw = System.Environment.GetEnvironmentVariable(name);
            if (string.IsNullOrEmpty(raw))
            {
                return fallback;
            }

            if (int.TryParse(raw, out var value))
            {
                return value;
            }

            return fallback;
        }

        private void RefreshRoomBounds()
        {
            if (driver == null || labCamera == null)
            {
                return;
            }

            // the room is anchored on the cast's own opening arrangement, so the
            // cast starts centred in the room and then performs its formation
            // inside it. the room does not follow the camera, so the camera
            // cannot drag the floor away from what the dancer stands on.
            //
            // the opening arrangement comes from the placement rule at song
            // time zero, so the anchor is the same whether or not a pose has
            // been written yet. it still waits for the placement mode to be
            // final, because the rule depends on it.
            if (!roomAnchored && driver.PoseCount > roomPoseBaseline)
            {
                // the room's centre is the concert's own opening arrangement,
                // so the cast starts in the middle of the room and then
                // performs its formation inside it
                roomCentre = driver.openingArrangementCentre;
                roomAnchored = true;
                Debug.Log($"[dancelab] ROOM_ANCHOR centre=({roomCentre.x:F3},{roomCentre.z:F3}) " +
                          $"halfWidth={driver.roomHalfWidth:F3} halfDepth={driver.roomHalfDepth:F3} " +
                          $"mode={driver.placementMode} poses={driver.PoseCount} baseline={roomPoseBaseline}");
            }

            driver.SetRoomCamera(labCamera, roomCentre);
            UpdateRoomOverlay();
        }

        /// <summary>The point the dance room is centred on.</summary>
        private Vector3 roomCentre = Vector3.zero;

        /// <summary>True once the room has been anchored to the cast's opening.</summary>
        private bool roomAnchored;

        /// <summary>
        /// The pose count when the placement mode was last changed. The room
        /// anchors on the next pose after that, so it measures the opening
        /// arrangement in the mode the player actually runs in.
        /// </summary>
        private int roomPoseBaseline;

        /// <summary>
        /// Finds a shader that ships in the player build for the room overlay.
        /// </summary>
        private static Shader FindRoomShader()
        {
            var names = new[]
            {
                "Universal Render Pipeline/Unlit",
                "Unlit/Color",
                "Sprites/Default",
                "Universal Render Pipeline/Lit",
                "Universal Render Pipeline/Simple Lit",
                "Standard",
            };
            foreach (var name in names)
            {
                var shader = Shader.Find(name);
                if (shader != null)
                {
                    return shader;
                }
            }
            return null;
        }

        /// <summary>
        /// The white and grey checkerboard the practice floor is painted with.
        /// The texture is generated at runtime, so no game-owned asset enters
        /// the build, and it carries one square per metre across the floor's
        /// own size. The room shader does not honour a texture scale, so the
        /// pattern is baked into the texture instead of tiled by the material.
        /// </summary>
        private static Material GetCheckerMaterial(Shader shader, int cellsX, int cellsZ)
        {
            if (shader == null)
            {
                return null;
            }

            const int pixelsPerCell = 8;
            var texWidth = Mathf.Max(1, cellsX) * pixelsPerCell;
            var texHeight = Mathf.Max(1, cellsZ) * pixelsPerCell;
            if (checkerMaterial != null && checkerMaterial.shader == shader &&
                checkerTexture != null && checkerTexture.width == texWidth &&
                checkerTexture.height == texHeight)
            {
                return checkerMaterial;
            }

            if (checkerTexture != null)
            {
                Destroy(checkerTexture);
            }

            var tex = new Texture2D(texWidth, texHeight, TextureFormat.RGB24, false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };

            for (var y = 0; y < tex.height; y++)
            {
                for (var x = 0; x < tex.width; x++)
                {
                    var cx = x / pixelsPerCell % 2;
                    var cy = y / pixelsPerCell % 2;
                    var shade = (cx + cy) % 2 == 0 ? 235 : 214;
                    var value = shade / 255f;
                    tex.SetPixel(x, y, new Color(value, value, value, 1f));
                }
            }
            tex.Apply();

            var material = checkerMaterial;
            if (material == null || material.shader != shader)
            {
                material = new Material(shader);
                checkerMaterial = material;
            }
            if (material.HasProperty("_BaseMap"))
            {
                material.SetTexture("_BaseMap", tex);
                material.SetTextureScale("_BaseMap", Vector2.one);
            }
            if (material.HasProperty("_MainTex"))
            {
                material.SetTexture("_MainTex", tex);
                material.SetTextureScale("_MainTex", Vector2.one);
            }
            if (material.HasProperty("_BaseColor"))
            {
                material.SetColor("_BaseColor", Color.white);
            }
            if (material.HasProperty("_Color"))
            {
                material.SetColor("_Color", Color.white);
            }
            checkerTexture = tex;
            return material;
        }

        private static Material checkerMaterial;
        private static Texture2D checkerTexture;

        /// <summary>
        /// Draws the practice room's floor. The floor is the visual counterpart
        /// of the foot-contact plane: it is drawn at <see cref="TrackFloorContactOffset"/>
        /// below <see cref="RoutineDriver.floorHeight"/>, the height
        /// <c>SnapToFloor</c> aims the soles at, so the rendered plane meets the
        /// shoes that measurably stand under the nominal one instead of slicing
        /// through them (PR #12 aligned the constant and removed the old 0.03 m
        /// lift; canonical captures still showed 30% of foot rows up to 4 cm
        /// BELOW the nominal plane — the residual "floor is not even with the
        /// shoes" the tracker now closes).
        ///
        /// Per the session-controls-v2 owner feedback the room is now large and
        /// wall-less: one camera-following plane wearing the dancelab/lab_floor
        /// world-space checker, whose pattern is computed from world XZ, so it
        /// stays pinned to the floor while the quad follows the camera and the
        /// floor never ends inside the far clip.
        /// <c>DANCE_ROOM_INFINITE=0</c> is the kill switch that restores the
        /// old bounded floor plus walls (also floor-aligned). This is VISUAL
        /// ONLY: every placement boundary stays owned by RoutineDriver's room
        /// clamp constants, which are untouched. See REPORT.md for the
        /// walk-off-boundary follow-up the wider visual exposes.
        /// </summary>
        private readonly List<GameObject> roomOverlay = new List<GameObject>();

        // infinite-floor state: one persistent plane, repositioned (never
        // rebuilt) as the camera moves, plus its cached material
        private GameObject infiniteFloorGo;
        private bool infiniteFloorLogged;
        private static Material infiniteFloorMaterial;
        private static Shader infiniteFloorShader;

        // the plane spans twice the camera's far clip (1000 m) around the
        // camera, so its edges are never inside the frustum
        private const float InfiniteFloorMetres = 2400f;

        private void UpdateRoomOverlay()
        {
            if (driver == null)
            {
                return;
            }

            // the rendered floor sits on the MEASURED shoe-contact plane, not on
            // the static nominal constant alone (owner goal N9). The nominal
            // plane (driver.floorHeight, what SnapToFloor aims at) stays the
            // ceiling of the band; the tracker below may only pull the floor
            // DOWN to meet shoes that measurably stand under it. Canonical
            // capture evidence (place_w2restore_1081.log): 29.7% of grounded
            // foot rows sit BELOW y=0 in sustained multi-second runs (mean of
            // the negatives -0.0239 m, worst -0.0428 m, left1/left2/right1),
            // and a floor drawn hard at the nominal plane slices through the
            // toes for exactly those stretches — the residual "floor is not
            // even with the shoes". Where grounding holds perfectly the
            // measured plane equals the nominal one, the offset converges to
            // zero, and the render is identical to the old constant.
            var floorY = driver.floorHeight + TrackFloorContactOffset();

            if (EnvInt("DANCE_ROOM_INFINITE", 1) == 1)
            {
                UpdateInfiniteFloor(floorY);
                return;
            }

            UpdateBoundedRoom(floorY);
        }

        // --- floor-to-shoes contact tracker (owner goal N9) ----------------
        //
        // Samples the visible cast's rendered foot bones (GameCharacter.
        // LowestFootY, the same measurement the positioning log carries), takes
        // the MEDIAN contact plane, and eases the rendered floor onto it —
        // downward only, inside a bounded band, on the song clock so captures
        // reproduce it identically. Read-only over Lane D code: nothing here
        // writes a pose, a root or a placement channel.

        /// <summary>The eased offset of the rendered floor below the nominal
        /// plane, in metres; zero or negative.</summary>
        private float floorContactOffset;

        /// <summary>Song time of the last tracking sample, for the dt-based
        /// easing; NaN until the first sample lands.</summary>
        private double floorTrackSongTime = double.NaN;

        /// <summary>One-shot flag for the first measured-plane log.</summary>
        private bool floorTrackLogged;

        /// <summary>Reused sample buffer (at most one entry per cast member,
        /// capped at 8): the tracker allocates nothing per frame.</summary>
        private readonly float[] floorTrackSamples = new float[8];

        /// <summary>Seconds of song time over which the floor eases onto a new
        /// measured plane. Long enough that jumps, foot lifts and pose churn
        /// never drag it; short enough that a sustained stance correction the
        /// floor must meet happens within about a second of song time.</summary>
        private const float FloorTrackTauSeconds = 0.35f;

        /// <summary>How far below the nominal plane the rendered floor may
        /// follow the shoes, in metres. Covers the measured worst (-0.0428 m
        /// on canonical 1081, -0.0615 m on 1004) with headroom, and stops well
        /// short of any distance that would read as a sinking room.</summary>
        private const float FloorTrackMaxDropMetres = 0.07f;

        /// <summary>Samples farther than this below the nominal plane are
        /// teleport/airborne-latch glitches, not stance, and are rejected
        /// outright rather than chased.</summary>
        private const float FloorTrackSampleRejectMetres = 0.12f;

        /// <summary>Frames between samples. The floor is visual geometry; a
        /// quarter-second-of-frames cadence is imperceptible and keeps the
        /// hot path free of bone walks.</summary>
        private const int FloorTrackFrameInterval = 15;

        /// <summary>
        /// Advances the contact tracker (throttled, allocation-free) and
        /// returns the current eased floor offset relative to the nominal
        /// plane. Kill switch: <c>DANCE_FLOOR_TRACK=0</c> restores the old
        /// behaviour of drawing exactly at <c>driver.floorHeight</c>.
        /// </summary>
        private float TrackFloorContactOffset()
        {
            if (EnvInt("DANCE_FLOOR_TRACK", 1) == 0 || driver == null)
            {
                return 0f;
            }

            if (Time.frameCount % FloorTrackFrameInterval != 0)
            {
                return floorContactOffset;
            }

            var nominal = driver.floorHeight;
            var count = 0;
            foreach (var slot in driver.ensemble)
            {
                if (count >= floorTrackSamples.Length)
                {
                    break;
                }

                if (slot.member?.Instance == null || !slot.visible)
                {
                    continue;
                }

                var footY = slot.member.LowestFootY();
                if (float.IsNaN(footY))
                {
                    continue;
                }

                // a sample far below the nominal plane is the teleport/
                // airtime-glitch class, not a stance the floor should meet
                if (nominal - footY > FloorTrackSampleRejectMetres)
                {
                    continue;
                }

                floorTrackSamples[count++] = footY;
            }

            if (count == 0)
            {
                floorTrackSongTime = double.NaN;
                return floorContactOffset;
            }

            // the MEDIAN member plane: one dancer mid-jump or mid-correction
            // cannot drag the whole floor with her
            System.Array.Sort(floorTrackSamples, 0, count);
            var median = floorTrackSamples[count / 2];

            // downward only: the floor never rises above the nominal plane.
            // Positive excursions are jumps and foot lifts, which belong to
            // the dance, not to the contact plane.
            var target = Mathf.Clamp(median - nominal, -FloorTrackMaxDropMetres, 0f);

            // ease on the SONG clock, so a capture reproduces the same floor
            // regardless of render speed; a seek or wrap re-seeds instead of
            // gliding across the gap
            var songTime = driver.RoutineTime;
            if (double.IsNaN(floorTrackSongTime))
            {
                floorTrackSongTime = songTime;
                floorContactOffset = target;
            }
            else
            {
                var dt = (float)(songTime - floorTrackSongTime);
                floorTrackSongTime = songTime;
                if (dt < 0f || dt > 1f)
                {
                    // seeked or wrapped: land on the new plane at once rather
                    // than glide the floor across the whole gap
                    floorContactOffset = target;
                }
                else
                {
                    var glide = 1f - Mathf.Exp(-dt / FloorTrackTauSeconds);
                    floorContactOffset += (target - floorContactOffset) * glide;
                }
            }

            if (!floorTrackLogged && Mathf.Abs(floorContactOffset) > 0.001f)
            {
                floorTrackLogged = true;
                Debug.Log($"[dancelab] FLOOR_TRACK medianFootY={median:F4} " +
                          $"nominal={nominal:F4} offset={floorContactOffset:F4} " +
                          $"samples={count} band=[{-FloorTrackMaxDropMetres:F2},0]");
            }

            return floorContactOffset;
        }

        /// <summary>
        /// The large wall-less floor: one plane that follows the camera. The
        /// checker is procedural in world space (dancelab/lab_floor), so moving
        /// the quad cannot slide the pattern; the floor reads as one continuous
        /// surface to the horizon. Created once, then only repositioned - the
        /// old code destroyed and rebuilt the room every frame the camera moved.
        /// </summary>
        private void UpdateInfiniteFloor(float floorY)
        {
            var anchor = labCamera != null ? labCamera.transform.position : roomCentre;

            if (infiniteFloorGo == null)
            {
                // Resources.Load first: lab_floor lives under Resources/, which
                // every build packages, and Shader.Find alone can miss a shader
                // in a built player when nothing serialized references it
                var shader = Resources.Load<Shader>("lab_floor")
                             ?? Shader.Find("dancelab/lab_floor")
                             ?? FindRoomShader();
                if (shader == null)
                {
                    Debug.LogWarning("[dancelab] no room shader available, infinite floor skipped");
                    return;
                }

                infiniteFloorGo = GameObject.CreatePrimitive(PrimitiveType.Plane);
                infiniteFloorGo.name = "InfiniteFloor";
                infiniteFloorGo.transform.SetParent(roomRoot, false);
                infiniteFloorGo.transform.localScale =
                    new Vector3(InfiniteFloorMetres / 10f, 1f, InfiniteFloorMetres / 10f);
                var col = infiniteFloorGo.GetComponent<Collider>();
                if (col != null)
                {
                    Destroy(col);
                }

                infiniteFloorMaterial = GetInfiniteFloorMaterial(shader);
                var r = infiniteFloorGo.GetComponent<Renderer>();
                if (r != null && infiniteFloorMaterial != null)
                {
                    r.sharedMaterial = infiniteFloorMaterial;
                }
            }

            // follow the camera every frame: the shader's world-space pattern
            // makes the move invisible, and a stale position would eventually
            // put the plane's edge inside the frustum during long walk-offs
            infiniteFloorGo.transform.position = new Vector3(anchor.x, floorY, anchor.z);
            if (infiniteFloorMaterial != null && infiniteFloorMaterial.HasProperty("_CamPos"))
            {
                infiniteFloorMaterial.SetVector("_CamPos", anchor);
            }

            if (!infiniteFloorLogged)
            {
                infiniteFloorLogged = true;
                Debug.Log($"[dancelab] ROOM_FLOOR style=infinite floorY={floorY:F3} " +
                          $"size={InfiniteFloorMetres:F0} follows=camera walls=none " +
                          $"shader={(infiniteFloorMaterial != null ? infiniteFloorMaterial.shader.name : "none")}");
            }
        }

        /// <summary>
        /// The floor material, cached per shader. dancelab/lab_floor carries the
        /// settled checker shades, the dark horizon fade and the pixel-footprint
        /// filter as material properties; a fallback shader that lacks them just
        /// renders flat, which is why the colours are set defensively.
        /// </summary>
        private static Material GetInfiniteFloorMaterial(Shader shader)
        {
            if (infiniteFloorMaterial != null && infiniteFloorShader == shader)
            {
                return infiniteFloorMaterial;
            }

            var material = new Material(shader);
            void SetColor(string property, Color color)
            {
                if (material.HasProperty(property))
                {
                    material.SetColor(property, color);
                }
            }

            // the near-field shades are the old baked checker's own (235/214),
            // and the far colour matches the old room floor's tint so the
            // horizon recedes the same way the bounded room's did
            SetColor("_NearLight", new Color(235f / 255f, 235f / 255f, 235f / 255f, 1f));
            SetColor("_NearDark", new Color(214f / 255f, 214f / 255f, 214f / 255f, 1f));
            SetColor("_FarColor", new Color(0.16f, 0.16f, 0.18f, 1f));
            SetColor("_BaseColor", Color.white);
            SetColor("_Color", Color.white);

            infiniteFloorShader = shader;
            infiniteFloorMaterial = material;
            return material;
        }

        /// <summary>
        /// The kill-switch room (<c>DANCE_ROOM_INFINITE=0</c>): the old bounded
        /// floor plus far-side walls, now drawn at the same foot-contact height
        /// as the infinite floor. Rebuilt per call, as before.
        /// </summary>
        private void UpdateBoundedRoom(float floorY)
        {
            // the two room styles never share the screen: drop the infinite
            // plane before drawing the bounded room, so a mode flip cannot
            // leave both floors stacked (z-fighting)
            if (infiniteFloorGo != null)
            {
                Destroy(infiniteFloorGo);
                infiniteFloorGo = null;
                infiniteFloorLogged = false;
            }

            // the overlay draws the framed extents, not the placement clamp,
            // because the clamp is unbounded when the concert's own camera track
            // frames the dancers, which would collapse the floor to a NaN plane
            driver.GetFramedRoomBounds(out var min, out var max);
            var w = max.x - min.x;
            var d = max.z - min.z;
            if (w <= 0.01f || d <= 0.01f)
            {
                return;
            }

            while (roomOverlay.Count > 0)
            {
                var go = roomOverlay[roomOverlay.Count - 1];
                roomOverlay.RemoveAt(roomOverlay.Count - 1);
                if (go != null)
                {
                    Destroy(go);
                }
            }

            // the room floor and walls need a shader that ships in the player
            // build, so try the project's own list before giving up on them
            var shader = FindRoomShader();
            if (shader == null)
            {
                Debug.LogWarning("[dancelab] no room shader available, room overlay skipped");
                return;
            }
            var mat = new Material(shader);

            // the scene's directional light is intentionally dark, because the
            // characters carry the game's own toon shading, so the room uses an
            // unlit material that renders the same regardless of the lighting
            void Tint(Material target, Color color)
            {
                if (target.HasProperty("_BaseColor"))
                {
                    target.SetColor("_BaseColor", color);
                }
                if (target.HasProperty("_Color"))
                {
                    target.SetColor("_Color", color);
                }
            }

            // the floor is darker than the walls, so the room reads as a room
            // instead of one flat grey box
            Tint(mat, new Color(0.16f, 0.16f, 0.18f, 1f));
            var wallMat = new Material(mat);
            Tint(wallMat, new Color(0.34f, 0.34f, 0.38f, 1f));

            // the practice floor is a white and grey checkerboard, so a dancer's
            // place on the floor and the room's own scale are easy to read
            var cellsX = Mathf.CeilToInt(w);
            var cellsZ = Mathf.CeilToInt(d);
            var checkerMat = GetCheckerMaterial(shader, cellsX, cellsZ);
            var floorMat = checkerMat != null ? checkerMat : mat;
            Debug.Log($"[dancelab] ROOM_FLOOR shader={shader.name} checker={checkerMat != null} " +
                      $"cells=({cellsX},{cellsZ}) size=({w:F1},{d:F1})");

            GameObject Part(PrimitiveType type, Vector3 pos, Vector3 scale, Material material)
            {
                var go = GameObject.CreatePrimitive(type);
                go.transform.SetParent(roomRoot, false);
                go.transform.position = pos;
                go.transform.localScale = scale;
                var col = go.GetComponent<Collider>();
                if (col != null)
                {
                    Destroy(col);
                }
                var r = go.GetComponent<Renderer>();
                if (r != null)
                {
                    r.sharedMaterial = material;
                }
                roomOverlay.Add(go);
                return go;
            }

            var cx = (min.x + max.x) * 0.5f;
            var cz = (min.z + max.z) * 0.5f;
            // the walls are tall enough to read as a room from the audience
            // distance, which is a fraction of the room's own size
            var wallH = Mathf.Max(4f, d * 0.25f);
            // the floor is a plane, not a cube: the cube's mesh gives every face
            // its own slice of the texture atlas, which stretches the checker
            // into one giant square. a plane maps the whole texture across its
            // face, so the baked pattern lands at one square per metre.
            // it sits on the measured shoe-contact plane (driver.floorHeight +
            // TrackFloorContactOffset); the old 0.03 m lift put the rendered
            // floor above the dancers' feet, and the nominal constant alone
            // still sliced through shoes standing up to ~4 cm under it.
            var floor = Part(PrimitiveType.Plane, new Vector3(cx, floorY, cz),
                             new Vector3(w / 10f, 1f, d / 10f), floorMat);
            // a wall on the camera's side of the room sits between the camera and
            // the dancers and hides them, so only the far walls are drawn
            var camPos = labCamera != null ? labCamera.transform.position : Vector3.zero;
            if (camPos.x > min.x + 0.5f)
            {
                Part(PrimitiveType.Cube, new Vector3(min.x, wallH * 0.5f, cz), new Vector3(0.05f, wallH, d), wallMat);
            }
            if (camPos.x < max.x - 0.5f)
            {
                Part(PrimitiveType.Cube, new Vector3(max.x, wallH * 0.5f, cz), new Vector3(0.05f, wallH, d), wallMat);
            }
            if (camPos.z > min.z + 0.5f)
            {
                Part(PrimitiveType.Cube, new Vector3(cx, wallH * 0.5f, min.z), new Vector3(w, wallH, 0.05f), wallMat);
            }
            if (camPos.z < max.z - 0.5f)
            {
                Part(PrimitiveType.Cube, new Vector3(cx, wallH * 0.5f, max.z), new Vector3(w, wallH, 0.05f), wallMat);
            }
        }

        /// <summary>
        /// <summary>Frames the whole cast once for a song window, solving the static camera
        /// on the cast's spawn layout so the dance floor stays a fixed size. Called by
        /// the deterministic capture; the live positions are deliberately not measured,
        /// because a dancer who walks off mid-concert must not widen the room.</summary>
        public void FrameCastAcross(float fromTime, float toTime)
        {
            if (labCamera == null || driver == null || castMembers.Count == 0)
            {
                return;
            }

            Bounds grown = default;
            var any = false;
            foreach (var member in castMembers)
            {
                if (member.Instance == null)
                {
                    continue;
                }

                // the spawn mark, not the live mesh bounds: the mesh follows the
                // concert's own travel, which must not resize the dance floor
                var c = member.CurrentSlot + new Vector3(0f, 0.9f, 0f);
                var b = new Bounds(c, new Vector3(1.2f, 1.8f, 0.6f));
                if (!any)
                {
                    grown = b;
                    any = true;
                }
                else
                {
                    grown.Encapsulate(b);
                }
            }

            driver.StepTo(fromTime);
            if (!any)
            {
                return;
            }

            var center = grown.center;
            var halfWidth = grown.extents.x;
            var halfHeight = grown.extents.y;
            var depth = grown.size.z;
            labCamera.fieldOfView = 40f;
            var aspect = labCamera.aspect;
            if (aspect <= 0.1f)
            {
                aspect = 16f / 9f;
            }

            var tanVertical = Mathf.Tan(labCamera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            var tanHorizontal = tanVertical * aspect;
            var needed = Mathf.Max(halfWidth / tanHorizontal, halfHeight / tanVertical);
            var distance = Mathf.Max(2.0f, (needed + depth * 0.75f + 1.5f) / Mathf.Max(0.35f, zoomFactor));

            labCamera.transform.position =
                new Vector3(center.x, 1.9f, center.z + distance + depth * 0.5f);
            labCamera.transform.LookAt(new Vector3(center.x, 1.0f, center.z));
        }

        /// <summary>Finds the game install folder, honouring the run-time override.</summary>
        private string ResolveDataRoot()
        {
            return GameStageLocator.Resolve();
        }

        /// <summary>
        /// Builds a routine and its cast straight from the installed game files.
        /// The master database supplies the performers and their dresses, and the
        /// meta database supplies the body prefabs and motion clips on this disk.
        /// </summary>
        private bool BuildRuntimeRoutine(int musicId)
        {
            var persistentRoot = ResolveDataRoot();
            var metaPath = System.IO.Path.Combine(persistentRoot, "meta");
            if (!System.IO.File.Exists(metaPath))
            {
                Debug.LogWarning("[dancelab] no meta database in the install, runtime routine unavailable");
                return false;
            }

            using (var meta = GameMetaReader.MetaDb.Open(metaPath))
            {
                if (meta == null)
                {
                    return false;
                }

                var resolver = new RuntimeCastBuilder.InstallResolver(meta);
                Debug.Log($"[dancelab] install carries {resolver.BodyNameCount} body prefabs and " +
                          $"{resolver.MotionNameCount} live motion clips");

                // the install's own clip index is the list of concerts that can be
                // played, so the runtime knows what the game actually ships
                var concerts = GameCharacter.DiscoverConcerts(persistentRoot);
                Debug.Log($"[dancelab] install carries {concerts.Count} live concerts with motion");

                var worksheet = GameWorksheetReader.Read(meta, persistentRoot, musicId);
                var cast = RuntimeCastBuilder.Build(persistentRoot, musicId, 5, resolver, pendingSelection, worksheet.segments);
                if (cast == null || cast.members.Length == 0)
                {
                    return false;
                }

                runtimeCast = cast;
                runtimeMusicId = musicId;
                runtimeWorksheetOffsets = worksheet.offsets;
                runtimeWorksheetCamera = worksheet.camera;

                // a runtime routine plays the concert's first motion clip for every
                // performer, so the whole cast shares one timeline
                var routine = new Routine
                {
                    id = musicId + "_1st",
                    timelineHz = 60f,
                    castResource = "",
                    formationResource = "",
                };

                foreach (var member in cast.members)
                {
                    // the game schedules each performer's own clips from the
                    // worksheet, so the runtime routine follows that schedule
                    // instead of holding one clip for the whole timeline
                    var scheduled = member.segments;
                    if (scheduled == null || scheduled.Length == 0)
                    {
                        routine.segments.Add(new MotionSegment
                        {
                            clip = member.clip,
                            start = 0,
                            length = 0,
                            head = 0,
                            speed = 1f,
                            loop = false,
                            useSecondMotion = true
                        });
                    }
                    else
                    {
                        foreach (var seg in scheduled)
                        {
                            routine.segments.Add(seg);
                        }
                    }
                }

                routines.Add(routine);
                routineIndex = routines.Count - 1;
                runtimeRoutineReady = true;

                Debug.Log($"[dancelab] runtime routine for music {musicId} with {cast.members.Length} performers");
                foreach (var member in cast.members)
                {
                    Debug.Log($"[dancelab] runtime member {member.charaId} slot={member.slotGroup} " +
                              $"dress={member.dressId} clip={member.clip} body={member.bodyBundle}");
                }

                return true;
            }
        }

        /// <summary>
        /// Takes the launcher's pick: selection.json chooses the routine by music
        /// id and supplies the dressed cast; without it the env/default path runs.
        /// </summary>
        private void ApplyLauncherSelection()
        {
            var sel = LauncherBridge.LoadSelection();
            if (sel == null)
            {
                // without a selection.json, the install is still the source of
                // truth: DANCE_ROUTINE_ID names a concert, and the game files
                // build the routine instead of falling back to the shipped bank
                var envId = System.Environment.GetEnvironmentVariable("DANCE_ROUTINE_ID");
                if (!string.IsNullOrEmpty(envId))
                {
                    var musicPart = envId.Split('_')[0];
                    if (int.TryParse(musicPart, out var musicId) && BuildRuntimeRoutine(musicId))
                    {
                        Debug.Log($"[dancelab] env music {musicId} -> runtime routine from the install");
                        return;
                    }
                }
                return;
            }

            pendingSelection = sel;

            // the install is the source of truth for every concert, so the game
            // files build the routine first and the shipped files only step in
            // when the install cannot supply this concert
            if (BuildRuntimeRoutine(sel.music_id))
            {
                Debug.Log($"[dancelab] launcher music {sel.music_id} -> runtime routine from the install");
                return;
            }

            for (var i = 0; i < routines.Count; i++)
            {
                if (routines[i].id.StartsWith(sel.music_id + "_", System.StringComparison.Ordinal))
                {
                    routineIndex = i;
                    Debug.Log($"[dancelab] launcher selected music {sel.music_id} -> routine {routines[i].id}");
                    return;
                }
            }

            Debug.LogWarning($"[dancelab] launcher music {sel.music_id} has no routine in the bank");
        }

        /// <summary>
        /// Reads the startup overrides the headless wine runs use, so an official and a
        /// humanized pass can be captured without any keyboard input.
        /// </summary>
        private void ApplyStartupOverrides()
        {
            var style = System.Environment.GetEnvironmentVariable("DANCE_STYLE");
            if (!string.IsNullOrEmpty(style))
            {
                driver.style = style.ToLowerInvariant() == "humanized"
                    ? RoutineDriver.PlayStyle.Humanized
                    : RoutineDriver.PlayStyle.Official;
            }

            // DANCE_ZOOM scales the framed distance so headless captures can match
            // whatever scroll-wheel zoom is currently dialled in
            // DANCE_LIST_ASSETS dumps meta database asset names matching a fragment,
            // so outfit variants can be found in the local install instead of guessed
            var listFragment = System.Environment.GetEnvironmentVariable("DANCE_LIST_ASSETS");
            if (!string.IsNullOrEmpty(listFragment))
            {
                var listOut = System.Environment.GetEnvironmentVariable("DANCE_LIST_OUT");
                if (string.IsNullOrEmpty(listOut))
                {
                    listOut = System.IO.Path.Combine(
                        System.IO.Path.GetTempPath(), "dancelab_assets.txt");
                }

                var dataRoot = ResolveDataRoot();
                using (var db = GameMetaReader.MetaDb.Open(
                           System.IO.Path.Combine(dataRoot, "meta")))
                {
                    if (db != null)
                    {
                        var listLimit = 400;
                        var limitText = System.Environment.GetEnvironmentVariable("DANCE_LIST_LIMIT");
                        if (!string.IsNullOrEmpty(limitText))
                        {
                            int.TryParse(limitText, out listLimit);
                        }

                        var names = db.NamesContaining(listFragment, Mathf.Clamp(listLimit, 1, 20000));
                        System.IO.File.WriteAllLines(listOut, names);
                        Debug.Log($"[dancelab] listed {names.Count} assets matching {listFragment} to {listOut}");
                    }
                }
            }

            var zoom = System.Environment.GetEnvironmentVariable("DANCE_ZOOM");
            if (!string.IsNullOrEmpty(zoom) &&
                float.TryParse(zoom, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var zoomValue))
            {
                zoomFactor = Mathf.Clamp(zoomValue, 0.35f, 3f);
            }

            // viewer-facing default: mirrored-tutorial convention flips the frame so
            // the performer's left/right matches the viewer copying on screen; the M
            // key or DANCE_MIRROR=0 flips back to the raw concert orientation
            var mirror = System.Environment.GetEnvironmentVariable("DANCE_MIRROR");
            driver.mirror = true;
            if (!string.IsNullOrEmpty(mirror))
            {
                driver.mirror = mirror == "1" || mirror.ToLowerInvariant() == "true";
            }

            var start = System.Environment.GetEnvironmentVariable("DANCE_START");
            if (!string.IsNullOrEmpty(start) &&
                float.TryParse(start, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var secs))
            {
                driver.Seek(secs);
            }

            // formation=authored lets the concert's own stage track own the placement
            // entirely, which is what the dance practice room uses
            var modeBefore = driver.placementMode;
            var placement = System.Environment.GetEnvironmentVariable("DANCE_PLACEMENT");
            if (!string.IsNullOrEmpty(placement))
            {
                var lowered = placement.ToLowerInvariant();
                if (lowered == "authored")
                {
                    driver.placementMode = RoutineDriver.PlacementMode.AuthoredTrack;
                }
                else if (lowered == "lane")
                {
                    driver.placementMode = RoutineDriver.PlacementMode.FixedLane;
                }
                else if (lowered == "clip")
                {
                    driver.placementMode = RoutineDriver.PlacementMode.ClipRoot;
                }
                else
                {
                    driver.placementMode = RoutineDriver.PlacementMode.StaticSlot;
                }
            }
            else if (runtimeRoutineReady)
            {
                // settled product default: a concert built straight from the
                // install rehearses on the concert's own formation (dynamic
                // placement, even-row opening). the lane hold stays one
                // toggle away (key V, the in-app placement button), not the
                // silent fallback a bare exe launch used to land on.
                driver.placementMode = RoutineDriver.PlacementMode.AuthoredTrack;
            }

            if (driver.placementMode != modeBefore)
            {
                // the room anchors on the cast's opening arrangement in the mode
                // the player actually runs in, so the anchor is taken again
                // whenever the mode changes. it waits for the next pose, because
                // the opening arrangement is where the cast stands once that
                // mode's placement has been applied.
                roomAnchored = false;
                roomPoseBaseline = driver.PoseCount;
            }

            // The even-row opening is now the SETTLED rule for dynamic mode:
            // everyone starts evenly lined up left-to-right, then simply does
            // its choreography from there. DANCE_EVEN_OPENING=0 turns it back
            // off to the concert's own scattered authored opening. Read here,
            // before the centring offset is computed, so the seed respects it.
            var evenEnv = System.Environment.GetEnvironmentVariable("DANCE_EVEN_OPENING");
            if (!string.IsNullOrEmpty(evenEnv))
            {
                var loweredEven = evenEnv.Trim().ToLowerInvariant();
                if (loweredEven == "0" || loweredEven == "off" || loweredEven == "false")
                {
                    driver.evenOpeningLineup = false;
                }
            }

            // the concert's opening arrangement is put at the room's own centre,
            // so the cast starts in the middle of the room and then performs
            // its formation inside it. the shift comes from the arrangement the
            // concert authored, so no concert needs its own number.
            driver.ComputeRoomCentringOffset();

            // DANCE_CAM selects the framing: static holds a fixed frontal view,
            // dynamic follows the group, lockpan pans with the cast, concert
            // films the stage as recorded, free hands the view to the player
            var camEnv = System.Environment.GetEnvironmentVariable("DANCE_CAM");
            if (!string.IsNullOrEmpty(camEnv))
            {
                var lowered = camEnv.ToLowerInvariant();
                if (lowered == "lockpan")
                {
                    cameraMode = CameraMode.LockPan;
                }
                else if (lowered == "concert")
                {
                    cameraMode = CameraMode.Concert;
                }
                else if (lowered == "free")
                {
                    cameraMode = CameraMode.Free;
                }
                else if (lowered == "dynamic")
                {
                    cameraMode = CameraMode.Dynamic;
                }
                else
                {
                    cameraMode = CameraMode.Static;
                }
            }

            // DANCE_TILT seeds the dialled ABSOLUTE composed elevation directly
            // (owner goal N4): it IS the final angle every mode composes to, and
            // the same band the wheel works in [1, 89] degrees. Captures open at
            // a named elevation without input. Zero or absent leaves the tilt
            // disarmed (byte-identical no-op).
            var tiltEnv = System.Environment.GetEnvironmentVariable("DANCE_TILT");
            if (!string.IsNullOrEmpty(tiltEnv) &&
                float.TryParse(tiltEnv, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var tiltValue) &&
                Mathf.Abs(tiltValue) >= 0.001f)
            {
                screenTiltTargetDeg = Mathf.Clamp(
                    tiltValue, kMinScreenTiltDeg, kMaxScreenTiltDeg);
            }

            // test-only self-test hooks (DANCE_TOGGLE_SPAM / DANCE_SEEK_PROBE),
            // read once; unset by default so normal execution never sees them
            ParseSelfTestHooks();

            Debug.Log($"[dancelab] startup style={driver.style} mirror={driver.mirror} " +
                      $"routine={driver.routine.id} start={start} " +
                      $"placement={driver.placementMode} cam={cameraMode} " +
                      $"tiltDeg={(ScreenTiltArmed ? EffectiveScreenTiltDeg() : 0f):F1}");
        }

        /// <summary>
        /// Exports song jackets and character portraits beside the exe so UmaLauncher's
        /// UI can show them. Jacket art: live/jacket/jacket_icon_l_<music_id>.
        /// Character portraits: chara/chr<id>/chr_icon_<id>.
        /// </summary>
        private void DumpIcons()
        {
            try
            {
                var baseDir = AppDomain.CurrentDomain.BaseDirectory;
                var jacketDir = Path.Combine(baseDir, "jackets");
                var iconDir = Path.Combine(baseDir, "charicons");
                Directory.CreateDirectory(jacketDir);
                Directory.CreateDirectory(iconDir);

                var dataRoot = ResolveDataRoot();
                using var meta = GameMetaReader.MetaDb.Open(Path.Combine(dataRoot, "meta"));
                if (meta == null)
                {
                    Debug.LogError("[icons] meta db not found");
                    return;
                }

                // jackets from live_data music ids, one jacket per song

                // scan meta for all jacket rows live/jacket/jacket_icon_l_<mid>
                var jacketRows = new Dictionary<int, GameMetaReader.AssetRow>();
                for (var mid = 1000; mid < 1200; mid++)
                {
                    var name = $"live/jacket/jacket_icon_l_{mid}";
                    var row = meta.Lookup(name);
                    if (row != null) jacketRows[mid] = row;
                }

                var jackets = 0;
                foreach (var kv in jacketRows)
                {
                    var bundle = GameMetaReader.OpenBundle(kv.Value, dataRoot);
                    if (bundle == null) continue;
                    var tex = bundle.LoadAsset<Texture2D>($"jacket_icon_l_{kv.Key}");
                    if (tex == null) continue;
                    var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
                    Graphics.Blit(tex, rt);
                    var readable = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
                    RenderTexture.active = rt;
                    readable.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
                    readable.Apply();
                    RenderTexture.active = null;
                    RenderTexture.ReleaseTemporary(rt);
                    var png = readable.EncodeToPNG();
                    File.WriteAllBytes(Path.Combine(jacketDir, $"{kv.Key}.png"), png);
                    jackets++;
                    bundle.Unload(false);
                    UnityEngine.Object.Destroy(readable);
                }

                // character portraits
                var charaIds = new List<int>();

                for (var id = 1000; id < 1200; id++)
                {
                    var name = $"chara/chr{id}/chr_icon_{id}";
                    var row = meta.Lookup(name);
                    if (row == null) continue;
                    var bundle = GameMetaReader.OpenBundle(row, dataRoot);
                    if (bundle == null) continue;
                    var tex = bundle.LoadAsset<Texture2D>($"chr_icon_{id}");
                    if (tex == null)
                    {
                        bundle.Unload(false);
                        continue;
                    }
                    var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32);
                    Graphics.Blit(tex, rt);
                    var readable = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
                    RenderTexture.active = rt;
                    readable.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
                    readable.Apply();
                    RenderTexture.active = null;
                    RenderTexture.ReleaseTemporary(rt);
                    var png = readable.EncodeToPNG();
                    File.WriteAllBytes(Path.Combine(iconDir, $"{id}.png"), png);
                    charaIds.Add(id);
                    bundle.Unload(false);
                    UnityEngine.Object.Destroy(readable);
                }

                Debug.Log($"[icons] wrote {jackets} jackets and {charaIds.Count} character icons to {baseDir}");
            }
            catch (System.Exception e)
            {
                Debug.LogError($"[icons] dump failed: {e}");
            }
        }

        /// <summary>Reports where the rig actually sits in world space.</summary>
        private void ReportRigBounds()
        {
            var rend = dancer.GetComponentInChildren<Renderer>();
            if (rend == null)
            {
                Debug.Log("[dancelab] bounds: no renderer on the rig");
                return;
            }

            var b = rend.bounds;
            Debug.Log($"[dancelab] bounds min={b.min} max={b.max} center={b.center} " +
                      $"size={b.size}");

            var head = dancer.Find("Position/Hip/UpBody_Ctrl/Waist/Spine/Chest/Neck/Head");
            var hip = dancer.Find("Position/Hip");
            Debug.Log($"[dancelab] head={(head == null ? "null" : head.position.ToString())} " +
                      $"hip={(hip == null ? "null" : hip.position.ToString())}");
        }

        private void LoadLibrary()
        {
            var text = Resources.Load<TextAsset>("dance/library");
            var lib = JsonUtility.FromJson<LibraryBlob>(text.text);
            rigPaths = lib.rig.paths;
        }

        private void LoadBank()
        {
            routines = new List<Routine>();
            var assets = Resources.LoadAll<TextAsset>("dance");
            var names = new List<string>();
            foreach (var asset in assets)
            {
                if (asset.name.StartsWith("routine"))
                {
                    names.Add(asset.name);
                }
            }

            names.Sort((a, b) =>
            {
                int ia, ib;
                var oka = int.TryParse(a.Substring("routine".Length), out ia);
                var okb = int.TryParse(b.Substring("routine".Length), out ib);
                if (oka && okb)
                {
                    return ia.CompareTo(ib);
                }
                return string.CompareOrdinal(a, b);
            });

            foreach (var name in names)
            {
                var asset = Resources.Load<TextAsset>($"dance/{name}");
                var routine = JsonUtility.FromJson<Routine>(asset.text);
                if (routine != null && !string.IsNullOrEmpty(routine.id))
                {
                    routines.Add(routine);
                }
            }
        }

        /// <summary>Picks the routine named by DANCE_ROUTINE_ID, if one is loaded.</summary>
        private void SelectRoutineFromEnvironment()
        {
            var wanted = System.Environment.GetEnvironmentVariable("DANCE_ROUTINE_ID");
            if (string.IsNullOrEmpty(wanted))
            {
                return;
            }

            for (var i = 0; i < routines.Count; i++)
            {
                if (routines[i].id.Equals(wanted, System.StringComparison.OrdinalIgnoreCase))
                {
                    routineIndex = i;
                    return;
                }
            }

            Debug.LogWarning($"[dancelab] no routine with id '{wanted}'");
        }

        private AnimationClip[] CollectClips()
        {
            var list = new List<AnimationClip>();
            var assets = Resources.LoadAll<AnimationClip>("DanceAnim");
            list.AddRange(assets);
            return list.ToArray();
        }

        private static string Normalize(string name)
        {
            return (name ?? "").ToLowerInvariant();
        }

        private static string[] BuildRig(Transform root)
        {
            var libr = Resources.Load<TextAsset>("dance/library");
            var lib = JsonUtility.FromJson<LibraryBlob>(libr.text);
            foreach (var p in lib.rig.paths)
            {
                RigFactory.CreateChain(root, p);
            }
            return lib.rig.paths;
        }

        private void EnsureCamera(Transform subject)
        {
            if (labCamera == null)
            {
                var camGo = new GameObject("LabCamera");
                labCamera = camGo.AddComponent<Camera>();
                camGo.tag = "MainCamera";
            }

            FollowSubject(subject);
        }

        /// <summary>
        /// Keeps the camera on the dancer. The prefab places her away from the origin,
        /// so the camera aims at her rendered bounds rather than at the scene origin.
        /// </summary>
        private void FollowSubject(Transform subject)
        {
            var focus = subject.position + new Vector3(0f, 0.9f, 0f);
            var smr = GetComponentInChildren<SkinnedMeshRenderer>();
            if (smr != null)
            {
                focus = smr.bounds.center;
            }

            labCamera.transform.position = focus + new Vector3(0f, 0.2f, -3.2f);
            cameraAimPoint = focus;
            labCamera.transform.LookAt(cameraAimPoint);
            ApplyScreenTilt();
            cameraFocus = new Vector3(focus.x, 0f, focus.z);
        }

        private int lastScreenWidth = -1;
        private int lastScreenHeight = -1;

        private void OnDestroy()
        {
            PositioningDebugLog.Close();
        }

        // ---- startup window sizing ------------------------------------
        //
        // The owner runs the released player by double-clicking it next to
        // UmaLauncher.exe; nothing passes -screen-width/-screen-height then,
        // so the player would open at whatever ProjectSettings carries (a
        // small box) instead of the display it is actually on. These helpers
        // bring the window up at the primary display's native resolution,
        // maximised-windowed, while leaving every externally pinned size
        // (the capture rig, an explicit launch argument) untouched.

        /// <summary>True when the command line already pins the window size.</summary>
        private static bool CommandLineSpecifiesResolution()
        {
            foreach (var arg in System.Environment.GetCommandLineArgs())
            {
                if (arg.StartsWith("-screen-width", StringComparison.OrdinalIgnoreCase) ||
                    arg.StartsWith("-screen-height", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>True when a capture harness asked for a fixed-size run.</summary>
        private static bool CaptureHarnessActive()
        {
            return !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("DANCE_SHOT_DIR")) ||
                   !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("DANCE_CAP_LEN"));
        }

        /// <summary>
        /// Opens the window at the primary display's native resolution,
        /// maximised-windowed. On Windows "maximised-windowed" is not a Unity
        /// FullScreenMode (MaximizedWindow is macOS-only), so the buffer is
        /// set to native through Screen.SetResolution and the real maximise
        /// comes from user32 ShowWindow on the player's own window. Falls
        /// back to plain windowed when the display reports no usable size,
        /// so a weird monitor config never leaves the player windowless.
        /// DANCE_NATIVE_RES=0 disables the whole path (kill-switch per the
        /// settled-behaviour rule: settled behaviour ships ON, env disables).
        /// </summary>
        private void ApplyNativeResolution()
        {
            Screen.fullScreenMode = FullScreenMode.Windowed;

            if (System.Environment.GetEnvironmentVariable("DANCE_NATIVE_RES") == "0")
            {
                return;
            }

            try
            {
                var nativeW = Display.main.systemWidth;
                var nativeH = Display.main.systemHeight;
                if (nativeW <= 0 || nativeH <= 0)
                {
                    return;
                }

                if (Screen.width != nativeW || Screen.height != nativeH)
                {
                    Screen.SetResolution(nativeW, nativeH, FullScreenMode.Windowed);
                }

                var maximised = "n/a";
                if (Application.platform == RuntimePlatform.WindowsPlayer ||
                    Application.platform == RuntimePlatform.WindowsEditor)
                {
                    maximised = WindowsMaximizePlayerWindow() ? "yes" : "no";
                    if (!s_maximizeSucceeded &&
                        System.Environment.GetEnvironmentVariable("DANCE_MAXIMIZE_RETRY") != "0")
                    {
                        // The one-shot call in Awake can lose a race with the
                        // shell: Screen.SetResolution posts the resize, and a
                        // window that is still settling ignores SW_MAXIMIZE,
                        // leaving the owner a small window on a plain
                        // double-click launch. Retry briefly on later frames
                        // instead of shipping that silently. The capture rig
                        // never reaches here (its gate skips this whole
                        // path), and DANCE_MAXIMIZE_RETRY=0 is the kill-switch.
                        StartCoroutine(RetryMaximizePlayerWindow());
                        maximised = "deferred";
                    }
                }
                Debug.Log($"[dancelab] window opened at native {nativeW}x{nativeH}, maximised={maximised}");
            }
            catch (Exception error)
            {
                Debug.LogWarning($"[dancelab] native resolution setup failed, staying windowed: {error.Message}");
            }
        }

        // ---- win32 maximise (windows player/editor only) ----------------

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int commandShow);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentProcessId();

        private const int SwMaximize = 3; // win32 SW_MAXIMIZE

        private static IntPtr s_playerMainWindow;

        /// <summary>Set once ShowWindow(SW_MAXIMIZE) has actually been delivered.</summary>
        private static bool s_maximizeSucceeded;

        /// <summary>
        /// Re-applies the maximise request on later frames until it lands.
        /// Awake can call ShowWindow before the shell window is ready to
        /// accept it; retrying through the next few rendered frames turns a
        /// silent race loss into a settled default without touching any
        /// frame the capture rig cares about. Stops as soon as the request
        /// succeeds, and never engages fullscreen - only SW_MAXIMIZE.
        /// </summary>
        private IEnumerator RetryMaximizePlayerWindow()
        {
            // ~1s at 60fps worst case: the window exists by the second frame
            for (var attempt = 0; attempt < 60 && !s_maximizeSucceeded; attempt++)
            {
                yield return null;
                if (!s_maximizeSucceeded && (s_playerMainWindow == IntPtr.Zero || IsWindowVisible(s_playerMainWindow)))
                {
                    WindowsMaximizePlayerWindow();
                }
            }
        }

        /// <summary>
        /// Finds the player's own top-level window (same process id, visible)
        /// and asks the OS to maximise it. Returns whether the request was
        /// delivered; a silent no-op off Windows or when no window matches.
        /// The reported truth is ShowWindow's own return, not a style read-back:
        /// the WS_MAXIMIZE bit can lag one message-loop tick behind the call.
        /// </summary>
        private static bool WindowsMaximizePlayerWindow()
        {
            try
            {
                var pid = GetCurrentProcessId();
                var found = IntPtr.Zero;
                EnumWindows((hWnd, _) =>
                {
                    GetWindowThreadProcessId(hWnd, out var ownerPid);
                    if (ownerPid == pid && IsWindowVisible(hWnd))
                    {
                        found = hWnd;
                        return false; // stop enumerating
                    }
                    return true;
                }, IntPtr.Zero);

                if (found == IntPtr.Zero)
                {
                    // no visible top-level window of this process YET - the
                    // shell may still be creating it; the caller's retry loop
                    // re-asks on later frames
                    return false;
                }
                s_playerMainWindow = found;
                var delivered = ShowWindow(found, SwMaximize);
                if (delivered)
                {
                    s_maximizeSucceeded = true;
                }
                return delivered;
            }
            catch (Exception)
            {
                // maximise is a convenience; a failure must never cost the window
                return false;
            }
        }

        /// <summary>
        /// F11 cycles the window state: ordinary windowed -> borderless
        /// fullscreen window -> exclusive fullscreen -> ordinary windowed.
        /// The startup path lands on maximised-windowed; this keeps both
        /// fullscreen modes and the plain window reachable from the keyboard
        /// exactly as before, with the borderless step added between them.
        /// </summary>
        private void ToggleWindowMode()
        {
            switch (Screen.fullScreenMode)
            {
                case FullScreenMode.Windowed:
                    Screen.fullScreenMode = FullScreenMode.FullScreenWindow;
                    break;
                case FullScreenMode.FullScreenWindow:
                    Screen.fullScreenMode = FullScreenMode.ExclusiveFullScreen;
                    break;
                default:
                    Screen.fullScreenMode = FullScreenMode.Windowed;
                    break;
            }
            Debug.Log($"[dancelab] window mode -> {Screen.fullScreenMode} ({Screen.width}x{Screen.height})");
        }

        private void Update()
        {
            // test-only probe tick: idles out to one boolean test per frame
            // unless DANCE_TOGGLE_SPAM / DANCE_SEEK_PROBE named work
            TickVerificationProbes();

            // the room follows the window, so a resize re-measures it
            if (Screen.width != lastScreenWidth || Screen.height != lastScreenHeight)
            {
                lastScreenWidth = Screen.width;
                lastScreenHeight = Screen.height;
                RefreshRoomBounds();
                Debug.Log($"[dancelab] window {lastScreenWidth}x{lastScreenHeight}");
            }

            if (Input.GetKeyDown(KeyCode.RightArrow) && routines != null)
            {
                routineIndex = (routineIndex + 1) % routines.Count;
                SelectRoutine();
            }
            if (Input.GetKeyDown(KeyCode.LeftArrow) && routines != null)
            {
                routineIndex = (routineIndex - 1 + routines.Count) % routines.Count;
                SelectRoutine();
            }
            if (Input.GetKeyDown(KeyCode.M))
            {
                driver.mirror = !driver.mirror;
            }
            if (Input.GetKeyDown(KeyCode.F11))
            {
                ToggleWindowMode();
            }
            if (Input.GetKeyDown(KeyCode.H))
            {
                driver.style = driver.style == RoutineDriver.PlayStyle.Official
                    ? RoutineDriver.PlayStyle.Humanized
                    : RoutineDriver.PlayStyle.Official;
            }
            if (Input.GetKeyDown(KeyCode.C))
            {
                ToggleCameraMode();
            }
            if (Input.GetKeyDown(KeyCode.V))
            {
                TogglePlacementMode();
            }
            if (Input.GetKeyDown(KeyCode.Space))
            {
                driver.paused = !driver.paused;
            }

            // the music follows the routine clock rather than driving it: the
            // audio is nudged back onto the dance's own song time whenever the
            // two drift apart.
            if (musicPlayer != null && driver != null)
            {
                musicPlayer.SetPaused(driver.paused);
                // the transport rate couples to the music's pitch: slowing the
                // dance lowers the pitch instead of time-stretching the track
                musicPlayer.ApplyPlaybackRate(driver.rate);
                if (!driver.paused && !driver.holdForMusic && !captureDriving)
                {
                    musicPlayer.SyncTo(driver.RoutineTime);
                }

                if (musicPlayer.Clip != null && Time.frameCount % 30 == 0)
                {
                    Debug.Log($"[dancelab] SYNC routine={driver.RoutineTime:F3} " +
                              $"audio={musicPlayer.AudioTime:F3} " +
                              $"source={musicPlayer.SourceTime:F3} " +
                              $"playing={musicPlayer.Playing} " +
                              $"drift={musicPlayer.DriftAgainst(driver.RoutineTime):F3} " +
                              $"resnaps={musicPlayer.ResnapCount} worst={musicPlayer.WorstResnapDrift:F3} " +
                              $"pitch={musicPlayer.SourcePitch:F2} " +
                              $"aligned={musicPlayer.AlignedWith(driver.RoutineTime)}");
                }
            }
            // REBALANCED BINDING: the plain wheel dials the ABSOLUTE composed
            // elevation (owner goal N4) - a persistent pitch that replaces the
            // framing mode's native angle in every mode, surviving mode
            // switches - and SHIFT+wheel keeps the old zoom duty on
            // zoomFactor. The wheel used to own zoom alone; the owner asked for
            // the tilt on scroll, so tilt took the plain axis and zoom moved
            // under the modifier. DANCE_ZOOM still seeds zoomFactor at startup
            // for headless captures.
            var wheel = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(wheel) > 0.0001f)
            {
                if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                {
                    if (cameraMode == CameraMode.Free && freeSeeded)
                    {
                        // in the free view the modifier dolly belongs to the
                        // orbit itself: zoomFactor drives no framing here, so
                        // folding it instead would lose the gesture entirely.
                        // the sign follows the historic binding (wheel up pulls
                        // back) so muscle memory survives the move
                        freeDistance = Mathf.Clamp(
                            freeDistance + wheel * kFreeDollyMetresPerWheelUnit,
                            kFreeMinDistance, kFreeMaxDistance);
                    }
                    else
                    {
                        zoomFactor = Mathf.Clamp(zoomFactor - wheel * 0.35f, 0.35f, 3f);
                    }
                }
                else
                {
                    // the plain wheel steps the ABSOLUTE composed-elevation
                    // target: the first notch baselines from where the lens
                    // already is (no snap), later notches move the final angle
                    StepScreenTiltTarget(wheel);
                }
            }
            if (Input.GetKeyDown(KeyCode.R))
            {
                driver.Seek(0.0);
            }

            TickSelfTestHooks();
        }

        // -------------------------------------------------------------------
        // Self-test verification hooks for owner subgoals N2/N6/N12. Both are
        // TEST-ONLY: unset by default, parsed once at startup (two environment
        // lookups total), and idle-zero cost per frame outside an active probe
        // — the tick returns on one enum test when no hook is armed. Wine
        // cannot inject input, so these stand in for the hands:
        //
        //   DANCE_TOGGLE_SPAM=N   invoke TogglePlacementMode() N times spaced
        //                         ~5 frames apart once RoutineTime reaches
        //                         ~5 s, logging after each settled flip:
        //                             [toggle-probe] i=<idx> mode=<mode> slots=<...>
        //                         N>=6 lets the manager diff even-vs-odd press
        //                         counts and inter-flip drift -> idempotency
        //                         proof (N2).
        //   DANCE_SEEK_PROBE=t1,t2,...
        //                         seek to each listed time through the SAME
        //                         entry point the scrubber's writeValue closure
        //                         uses (driver.Seek), wait for two settled
        //                         poses (timeout fallback when the transport
        //                         stops posing), then log the rendered body/root
        //                         coords per slot and the placement rule's own
        //                         predicted spots at the logged time:
        //                             [seek-probe] pass=<p> t=<target> at=<actual> slots=<...>
        //                             [seek-probe] pass=<p> t=<target> predicted=<...>
        //                         rendered-vs-predicted == "respects the
        //                         position we calculated" (N6).
        //
        // Phase order in ONE session (never interleaved, so no reading mixes
        // a half-finished operation):
        //   seek knob only        -> seek pass in the session's initial mode
        //   both knobs            -> seek pass A (initial mode), then the
        //                            toggle spam, then seek pass B (flipped
        //                            mode): the seeks run in BOTH modes
        //   spam knob only        -> the toggle spam alone
        // Skip silently when unset; never alter non-self-test execution.
        // -------------------------------------------------------------------
        private const float kToggleProbeStartSecond = 5f;
        private const int kToggleProbeGapFrames = 5;

        /// <summary>Poses awaited after a flip/seek before its reading is logged.</summary>
        private const int kProbeSettlePoses = 2;

        /// <summary>
        /// Fallback when the transport stops posing entirely (music hold,
        /// pause): the probe still reports instead of stalling forever.
        /// </summary>
        private const int kProbeSettleTimeoutFrames = 90;

        private enum SelfTestPhase { None, SeekA, Toggle, SeekB }

        private SelfTestPhase selfTestPhase;
        private readonly List<float> seekProbeTimes = new List<float>();
        private bool selfTestHooksParsed;

        // one seek pass is active at a time
        private bool seekPassActive;
        private int seekPassCursor;
        private float seekPassTargetTime;
        private string seekPassLabel = "";
        private int seekPoseBaseline = -1;
        private int seekSinceFrame;

        // toggle spam bookkeeping
        private int toggleSpamPending;
        private int toggleSpamDone;
        private bool toggleGatePassed;
        private int togglePoseBaseline = -1;
        private int toggleSinceFrame;

        /// <summary>Reads both hook knobs once, at startup. Unset = silent no-op.</summary>
        private void ParseSelfTestHooks()
        {
            // ApplyStartupOverrides() runs more than once across the boot; the
            // probe schedule is parsed exactly once so a second pass cannot
            // double the queue
            if (selfTestHooksParsed)
            {
                return;
            }

            selfTestHooksParsed = true;

            var seekRaw = System.Environment.GetEnvironmentVariable("DANCE_SEEK_PROBE");
            if (!string.IsNullOrEmpty(seekRaw))
            {
                foreach (var part in seekRaw.Split(','))
                {
                    if (float.TryParse(part.Trim(),
                            System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture,
                            out var t) && t >= 0f)
                    {
                        seekProbeTimes.Add(t);
                    }
                }
            }

            var spamOn = false;
            var spamRaw = System.Environment.GetEnvironmentVariable("DANCE_TOGGLE_SPAM");
            if (!string.IsNullOrEmpty(spamRaw) &&
                int.TryParse(spamRaw, out var n) && n > 0)
            {
                toggleSpamPending = n;
                spamOn = true;
            }

            if (spamOn)
            {
                selfTestPhase = seekProbeTimes.Count > 0
                    ? SelfTestPhase.SeekA
                    : SelfTestPhase.Toggle;
            }
            else if (seekProbeTimes.Count > 0)
            {
                selfTestPhase = SelfTestPhase.SeekA;
            }

            if (selfTestPhase != SelfTestPhase.None)
            {
                Debug.Log($"[dancelab] selftest armed: seekTimes={seekProbeTimes.Count} " +
                          $"spamFlips={toggleSpamPending} phase={selfTestPhase}");
            }
        }

        /// <summary>Advances the armed probe phase. Idle-zero when none is armed.</summary>
        private void TickSelfTestHooks()
        {
            if (selfTestPhase == SelfTestPhase.None || driver == null)
            {
                return;
            }

            if (selfTestPhase == SelfTestPhase.SeekA || selfTestPhase == SelfTestPhase.SeekB)
            {
                if (!seekPassActive)
                {
                    // the cast must exist and be posed before a seek means anything
                    if (selfTestPhase == SelfTestPhase.SeekA && driver.PoseCount <= 0)
                    {
                        return;
                    }

                    BeginSeekPass(selfTestPhase == SelfTestPhase.SeekA ? "seekA" : "seekB");
                }

                if (seekPoseBaseline < 0)
                {
                    if (seekPassCursor >= seekProbeTimes.Count)
                    {
                        EndSeekPass();
                        return;
                    }

                    seekPassTargetTime = seekProbeTimes[seekPassCursor];
                    seekPassCursor++;
                    DriverSeekScrubberPath(seekPassTargetTime);
                    seekPoseBaseline = driver.PoseCount;
                    seekSinceFrame = Time.frameCount;
                    return;
                }

                if (SettleReached(seekPoseBaseline, seekSinceFrame))
                {
                    FinishSeekReading();
                    seekPoseBaseline = -1;
                }

                return;
            }

            // toggle spam phase
            if (!toggleGatePassed)
            {
                if (driver.RoutineTime >= kToggleProbeStartSecond)
                {
                    toggleGatePassed = true;
                    toggleSinceFrame = Time.frameCount;
                }

                return;
            }

            if (togglePoseBaseline < 0)
            {
                if (Time.frameCount - toggleSinceFrame < kToggleProbeGapFrames)
                {
                    return;
                }

                TogglePlacementMode();
                togglePoseBaseline = driver.PoseCount;
                toggleSinceFrame = Time.frameCount;
                return;
            }

            if (SettleReached(togglePoseBaseline, toggleSinceFrame))
            {
                // the routine time rides along so the manager can align the
                // per-press readings against song time across the spam window
                LogPlacementProbe(
                    $"[toggle-probe] i={toggleSpamDone} t={driver.RoutineTime:F3}");
                toggleSpamDone++;
                toggleSpamPending--;
                togglePoseBaseline = -1;

                if (toggleSpamPending <= 0)
                {
                    selfTestPhase = seekProbeTimes.Count > 0
                        ? SelfTestPhase.SeekB
                        : SelfTestPhase.None;
                }
            }
        }

        /// <summary>Two settled poses, or the timeout when posing stopped entirely.</summary>
        private bool SettleReached(int poseBaseline, int sinceFrame)
        {
            return driver.PoseCount >= poseBaseline + kProbeSettlePoses ||
                   Time.frameCount - sinceFrame >= kProbeSettleTimeoutFrames;
        }

        private void BeginSeekPass(string label)
        {
            seekPassActive = true;
            seekPassLabel = label;
            seekPassCursor = 0;
            seekPoseBaseline = -1;
        }

        private void EndSeekPass()
        {
            seekPassActive = false;
            Debug.Log($"[seek-probe] pass={seekPassLabel} done");

            if (selfTestPhase == SelfTestPhase.SeekA)
            {
                selfTestPhase = toggleSpamPending > 0
                    ? SelfTestPhase.Toggle
                    : SelfTestPhase.None;
            }
            else
            {
                selfTestPhase = SelfTestPhase.None;
            }

            if (selfTestPhase == SelfTestPhase.None)
            {
                Debug.Log("[dancelab] selftest complete");
            }
        }

        /// <summary>The transport bar's slider writes through v => d.Seek(v).</summary>
        private void DriverSeekScrubberPath(float t)
        {
            // identical entry point to the real scrubber, so the probe measures
            // the actual seek path rather than a parallel implementation
            driver.Seek(t);
        }

        /// <summary>Logs the settled rendering, then the placement rule's prediction at it.</summary>
        private void FinishSeekReading()
        {
            // the PREDICTION is read at the ACTUAL logged time, not the seek
            // target: playback keeps stepping after the seek lands, so a
            // rendered-vs-predicted diff only proves "honours the computed
            // position" when both sides name the same timestamp
            var at = (float)driver.RoutineTime;
            LogPlacementProbe($"[seek-probe] pass={seekPassLabel} t={seekPassTargetTime:F3} at={at:F3}");
            Debug.Log($"[seek-probe] pass={seekPassLabel} t={seekPassTargetTime:F3} predicted=" +
                      string.Join("|", driver.PredictedSlotPositions(at)));
        }

        /// <summary>Logs the rendered body and root world coords of every ensemble slot.</summary>
        private void LogPlacementProbe(string prefix)
        {
            var parts = new List<string>(driver.ensemble.Count);
            foreach (var slot in driver.ensemble)
            {
                var member = slot.member;
                if (member?.Instance == null)
                {
                    continue;
                }

                Vector3 body, footL, footR, clipRoot;
                member.MeasureRenderedPose(out body, out footL, out footR, out clipRoot);
                var root = member.BindRoot != null ? member.BindRoot.position : Vector3.zero;
                parts.Add($"{slot.slotGroup ?? "?"}" +
                          $"=body({body.x:F3},{body.y:F3},{body.z:F3})" +
                          $"/root({root.x:F3},{root.y:F3},{root.z:F3})");
            }

            Debug.Log($"{prefix} mode={driver.placementMode} slots=" + string.Join("|", parts));
        }

        /// <summary>
        /// The authored space height at a frame: the last key at or before the
        /// frame whose tracked-character position carries a non-zero height.
        /// Keys authored in the floor space store zero and change nothing.
        /// </summary>
        private static float KeyHeightAt(System.Collections.Generic.List<CameraPositionKey> keys, int frame)
        {
            var height = 0f;
            var lastCarrying = -1;
            for (var i = 0; i < keys.Count; i++)
            {
                var key = keys[i];
                if (key.frame > frame)
                {
                    break;
                }
                // the tracked character's height at this key is the authored
                // space height; the camera position is authored relative to
                // it, so dropping it puts the shot on the lab floor
                if (key.charaPos != Vector3.zero)
                {
                    height = key.charaPos.y;
                    lastCarrying = i;
                }
                // a later absolute key (base 0) whose charaPos is zero starts
                // a new space at floor height, ending the previous space
                else if (key.charaRelativeBase == 0 && lastCarrying >= 0)
                {
                    height = 0f;
                    lastCarrying = -1;
                }
            }
            return height;
        }

        /// <summary>
        /// The authored space height at a frame for look-at keys, which use the
        /// same tracked-character convention as position keys.
        /// </summary>
        private static float KeyHeightAt(System.Collections.Generic.List<CameraLookAtKey> keys, int frame)
        {
            var height = 0f;
            foreach (var key in keys)
            {
                if (key.frame > frame)
                {
                    break;
                }
                // same rule as position keys: the last carrying charaPos sets
                // the authored space height
                if (key.charaPos != Vector3.zero)
                {
                    height = key.charaPos.y;
                }
            }
            return height;
        }

        /// <summary>
        /// Drives the camera along the game's authored track: the track's own
        /// position and look-at values are world points, so the camera travels
        /// the path the game authored instead of the performers being dragged
        /// across the room to fake it.
        /// </summary>
        /// <returns>Whether the camera track was applied.</returns>
        private bool ApplyAuthoredCamera()
        {
            var track = driver?.cameraTrack;
            if (track == null || !track.HasData || labCamera == null)
            {
                return false;
            }

            var frame = Mathf.RoundToInt((float)(driver.RoutineTime * 60.0));
            // a character-relative key is measured from the tracked dancer's
            // live world position, not from the key's frozen charaPos
            System.Func<int, UnityEngine.Vector3> anchor = slot =>
                slot >= 0 && slot < castMembers.Count && castMembers[slot] != null
                    ? castMembers[slot].transform.position
                    : UnityEngine.Vector3.zero;
            if (!track.EvaluatePosition(frame, anchor, out var position))
            {
                return false;
            }

            if (track.EvaluateLookAt(frame, anchor, out var target))
            {
                // the tracked character's height at this frame is the authored
                // space height; position keys carry it in charaPos, look-at
                // keys only in the stage sections, so the position track is
                // the source of truth for both
                var drop = KeyHeightAt(track.positions, frame);
                // the authored camera rides at stage-foot level; after dropping the
                // stage to the lab floor that lands on or below the floor, which
                // frames nothing but legs. elevate to a usable viewing height above
                // the floor while keeping the authored x/z travel and lens.
                var camY = Mathf.Max(position.y - drop, 2.5f);
                var tgtY = Mathf.Max(target.y - drop, 0f);
                var floorPos = new Vector3(position.x, camY, position.z);
                var floorTarget = new Vector3(target.x, tgtY, target.z);
                labCamera.transform.position = floorPos;
                cameraAimPoint = floorTarget;
                labCamera.transform.LookAt(cameraAimPoint);
                // the persistent tilt stacks on the authored shot too; it is
                // armed everywhere, it simply needs a pivot to orbit, and a
                // look-at key supplies one
                ApplyScreenTilt();
            }
            else
            {
                var drop = KeyHeightAt(track.positions, frame);
                var camY = Mathf.Max(position.y - drop, 2.5f);
                labCamera.transform.position = new Vector3(position.x, camY, position.z);
            }

            if (track.EvaluateFov(frame, out var fov))
            {
                // the authored lens is what the concert was framed with; at
                // lab-floor scale a narrow telephoto lens crops the performers,
                // so keep the lens wide enough to frame a full body even when
                // the camera sits close to the stage
                labCamera.fieldOfView = Mathf.Clamp(fov, 60f, 90f);
            }

            if (Time.frameCount % 30 == 0)
            {
                var dropLog = KeyHeightAt(track.positions, frame);
                Debug.Log($"[dancelab] CAM f={frame} pos={position.x:F2},{position.y - dropLog:F2},{position.z:F2} tgt={target.x:F2},{target.y - dropLog:F2},{target.z:F2}");
                foreach (var slot in driver.ensemble)
                {
                    var m = slot.member?.Instance?.transform;
                    if (m != null)
                    {
                        var br = slot.member?.BindRoot;
                        var rootLocal = br != null ? br.localPosition : UnityEngine.Vector3.zero;
                        Debug.Log($"[dancelab] MEM {slot.slotGroup} world={m.position.x:F2},{m.position.y:F2},{m.position.z:F2} rootLocal={rootLocal.x:F2},{rootLocal.y:F2},{rootLocal.z:F2}");
                    }
                }
            }

            // the room follows the camera, so the dance floor is measured
            // against what the concert's own shot actually shows; the look-at
            // target is floor-relative (authored height already dropped)
            cameraFocus = new Vector3(target.x, 0f, target.z);
            RefreshRoomBounds();
            return true;
        }

        /// <summary>
        /// Keeps the camera on the cast while the concert's own track moves them
        /// around the stage, and writes where each performer actually ended up so
        /// the placement can be measured rather than eyeballed.
        /// </summary>
        private void LateUpdate()
        {
            // publishes the toon-shader globals the game's materials sample
            // every frame; without them characters render black silhouettes.
            GlobalShade.Publish(labCamera);

            if (driver == null || castMembers == null || castMembers.Count == 0)
            {
                return;
            }

            // ONE dispatch chain: exactly one writer owns the camera per frame.
            //
            // the free view belongs to the player: neither the concert's own
            // track nor any auto-fit may write the camera while it runs, which
            // is what keeps nothing fighting the user's viewpoint
            if (cameraMode == CameraMode.Free)
            {
                UpdateFreeCamera();
            }
            // the concert's own camera track drives the view, so the camera's
            // travel stays camera travel instead of showing up as the dancers
            // sliding across the room
            else if (cameraMode == CameraMode.Concert && ApplyAuthoredCamera())
            {
                return;
            }
            // the dynamic view follows the group, so a formation change reads
            // as the camera pulling back rather than a jump cut
            else if (cameraMode == CameraMode.Dynamic)
            {
                AimCameraDynamically();
            }
            // the lined-up view is framed on the line plus each dancer's own
            // walk, so it has to be re-aimed as the walk happens. it stays a
            // fixed frontal view: the framing grows to hold everyone, it does
            // not pan after anyone
            else if (driver.placementMode == RoutineDriver.PlacementMode.AuthoredTrack ||
                driver.placementMode == RoutineDriver.PlacementMode.FixedLane ||
                cameraMode == CameraMode.LockPan)
            {
                AimCameraAtCast();
            }

            // the placement log samples often enough that the per frame trace can
            // show when two dancers are actually near each other
            var placeEvery = System.Environment.GetEnvironmentVariable("DANCE_PLACE_EVERY");
            var placeStep = string.IsNullOrEmpty(placeEvery) ? 15 : Mathf.Max(1, int.Parse(placeEvery));
            if (Time.frameCount % placeStep != 0)
            {
                return;
            }


            // the concert's camera keys carry the tracked character's world
            // position, which is the ground truth for where she stood. the
            // composed spot is the clip's own root plus the formation, so the
            // two are compared here.
            if (driver.cameraTrack != null && driver.cameraTrack.HasData)
            {
                CameraTrack.CameraAnchor anchor;
                var frame = Mathf.RoundToInt((float)driver.RoutineTime * (driver.routine != null ? driver.routine.timelineHz : 60f));
                if (driver.cameraTrack.LatestAnchor(frame, out anchor) && anchor.slot >= 0 && anchor.slot < driver.ensemble.Count)
                {
                    var tracked = driver.ensemble[anchor.slot];
                    if (tracked?.member?.BindRoot != null)
                    {
                        var world = tracked.member.BindRoot.position;
                        var truth = anchor.charaPos;
                        truth.y -= driver.stageHeightOffset;
                        var err = Vector3.Distance(new Vector3(world.x, 0f, world.z), new Vector3(truth.x, 0f, truth.z));
                        Debug.Log($"[dancelab] ANCHOR f={anchor.frame} slot={tracked.slotGroup} " +
                                  $"world=({world.x:F3},{world.z:F3}) truth=({truth.x:F3},{truth.z:F3}) err={err:F3} " +
                                  $"host=({tracked.member.CurrentSlot.x:F3},{tracked.member.CurrentSlot.z:F3}) " +
                                  $"rootLocal=({tracked.member.BindRoot.localPosition.x:F3},{tracked.member.BindRoot.localPosition.z:F3}) " +
                                  $"corr=({tracked.member.RootCorrection.x:F3},{tracked.member.RootCorrection.z:F3})");
                    }
                }
            }

            var sb = new System.Text.StringBuilder("[dancelab] PLACE");
            foreach (var slot in driver.ensemble)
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

                var c = smr.bounds.center;
                var vp = labCamera.WorldToViewportPoint(c);
                var root = slot.member.BindRoot != null ? slot.member.BindRoot.position : c;
                var rv = labCamera.WorldToViewportPoint(root);
                var footY = slot.member.LowestFootY();
                var slotPos = slot.member.CurrentSlot;
                sb.Append($" {slot.slotGroup}=({c.x:F2},{c.z:F2}|s{slotPos.x:F2},{slotPos.z:F2}|vp{vp.x:F3}");
                // the root's viewport point shows whether the clamp holds at the
                // skeleton level or only the mesh bounds stay inside
                sb.Append($"|rvp{rv.x:F3}");
                // the foot line shows whether she stands on the floor or sinks into it
                sb.Append($"|fy{(float.IsNaN(footY) ? 0f : footY):F2}");
                // the concert's own switch says whether this performer is on stage
                sb.Append(slot.visible ? "|shown" : "|hidden");
            }
            sb.Append($" t={driver.RoutineTime:F2}");
            Debug.Log(sb.ToString());
        }

        private void SelectRoutine()
        {
            var table = CollectClips();
            driver.Configure(routines[routineIndex], table, dancer, rigPaths);
        }

        // ------------------------------------------------------------------
        // transport HUD. Every control is a declarative item gathered from
        // LIVE state each frame; the renderer measures the items, flows them
        // into one bottom-anchored bar, and derives all geometry from a
        // single unit `u` tied to screen height. Nothing is pixel-hardcoded,
        // so the bar rescales on any window size, and ADDING A SETTING IS
        // ONE LINE in BuildHudItems() - no layout math touches it.
        // ------------------------------------------------------------------

        private bool guiHidden;
        private bool hudPinned;
        private bool hudPinChecked;
        private float hudAlpha = 0f;
        private bool hudIntroStarted;
        private float hudIntroUntil;
        private bool hudDebugLogged;
        private GUIStyle hudTextStyle, hudButtonStyle, hudChipOnStyle, hudChipOffStyle, hudBarStyle, hudHandleStyle, hudHandlePinnedStyle;
        private Texture2D hudBarTex, hudBtnTex, hudBtnDownTex, hudChipOnTex, hudChipOffTex, hudHandleTex;
        private Font hudFont;
        private int hudStylesWidth = -1, hudStylesHeight = -1;
        private int hudFontSize = 13;

        /// <summary>
        /// Runtime texture cache for the HUD chrome, keyed by purpose plus
        /// pixel size. Cleared and destroyed whenever the screen size
        /// changes, so the set stays bounded to what one layout can ask for.
        /// Everything the bar paints comes from these generated faces and the
        /// resolved font - no external assets.
        /// </summary>
        private readonly Dictionary<string, Texture2D> hudTexCache = new Dictionary<string, Texture2D>();

        /// <summary>
        /// The transport bar never claims more than this share of the screen
        /// width: the settled shape is a bar that lives on the LOWER HALF of
        /// the display. A fraction, not pixels, so it holds at every
        /// resolution and window shape.
        /// </summary>
        private const float kHudMaxBarWidthFrac = 0.46f;

        /// <summary>
        /// Base flex units one slider weight asks for: the scrubber (weight
        /// 3) wants three times the speed slider's (weight 1) track, plus its
        /// readout. Multiplied by the glyph size, so the ask scales with the
        /// window instead of being a pixel constant.
        /// </summary>
        private const float kHudSliderBaseUnits = 5f;

        /// <summary>True while a custom slider is being dragged (its hit id).</summary>
        private int hudSliderHotId = 0;

        private static readonly Color HudInk = new Color(0.925f, 0.93f, 0.945f, 1f);
        private static readonly Color HudDim = new Color(0.63f, 0.635f, 0.665f, 1f);
        private static readonly Color HudAccent = new Color(0.92f, 0.33f, 0.47f, 1f);
        private static readonly Color HudAccentBright = new Color(1f, 0.5f, 0.62f, 1f);
        private static readonly Color HudTrackBg = new Color(0.02f, 0.022f, 0.03f, 0.92f);
        private static readonly Color HudThumbInk = new Color(0.88f, 0.89f, 0.92f, 1f);

        /// <summary>How long the transport bar stays pinned-open once playback starts.</summary>
        private const float HudIntroSeconds = 6f;

        /// <summary>
        /// The authoritative per-song length for the time scrubber (owner N11):
        /// the ACTUAL concert length, measured from the decoded instrumental
        /// bank the player really plays (InstrumentalPlayer.ClipLength), falling
        /// back to the routine schedule's own end while the bank is still
        /// decoding. RoutineDriver.Duration reports where the WORKSHEET
        /// segments end, which measurably diverges from the audio: song 1004's
        /// bank is 126.61 s while its segments end at 122.67 s, and song 1081's
        /// bank is 126.01 s against a 128.28 s schedule end - in both cases the
        /// scrubber's full extent disagreed with the song the learner hears.
        /// Read LIVE every frame (BuildHudItems rebuilds the item set from
        /// current state), and StartMusic builds a fresh InstrumentalPlayer per
        /// SelectRoutine, so a song switch can never carry the previous song's
        /// maxValue over.
        /// </summary>
        private float ScrubDuration
        {
            get
            {
                var bankLen = musicPlayer != null ? musicPlayer.ClipLength : 0f;
                var schedLen = driver != null ? driver.Duration : 0f;
                return Mathf.Max(bankLen > 0f ? bankLen : 0f, schedLen);
            }
        }

        private enum HudKind { Text, Button, Chip, Slider }

        private struct HudItem
        {
            public HudKind kind;
            public string label;                 // button/chip caption, text sample for sliders
            public float value, minValue, maxValue, weight;
            public string valueSample;           // widest expected slider readout ("1.00x")
            public bool on;                      // chip highlight state
            public Action onClick;               // button/chip action
            public Func<float> readValue;        // live numeric source (sliders)
            public Action<float> writeValue;     // numeric sink (sliders)
            public Func<string> textFn;          // live text source (readouts)
        }

        /// <summary>
        /// One UI unit: 1.0 at 720p, scaling with the window. Derived from BOTH
        /// dimensions — the geometric mean of width/1280 and height/720 — so an
        /// ultrawide or unusually narrow window scales the bar with its own size
        /// instead of pinning the unit to height alone (a 3440x1440 ultrawide is
        /// only 2.0x the height unit but ~2.7x wider; height-only left the bar
        /// looking cramped and the handle undersized on such displays). Clamped
        /// to keep text legible at tiny windows and not cartoonishly large on
        /// giant ones.
        /// </summary>
        private float UiUnit
        {
            get
            {
                var byWidth = Screen.width / 1280f;
                var byHeight = Screen.height / 720f;
                return Mathf.Clamp(Mathf.Sqrt(byWidth * byHeight), 0.75f, 2.25f);
            }
        }

        private static Texture2D SolidTex(Color c)
        {
            var t = new Texture2D(1, 1) { hideFlags = HideFlags.DontSave };
            t.SetPixel(0, 0, c);
            t.Apply();
            return t;
        }

        /// <summary>
        /// A white filled face with rounded corners, painted procedurally so
        /// every slider skin element comes from generated pixels - no external
        /// assets. Painted WHITE because GUI.color tints whatever is drawn
        /// with it, so one cached face serves every colour state (track, fill,
        /// thumb, hover). Sizes round up so a sub-pixel ask still gets a face.
        /// </summary>
        private Texture2D RoundedFace(int w, int h, int radius)
        {
            w = Mathf.Max(1, w);
            h = Mathf.Max(1, h);
            var key = $"r{w}x{h}c{radius}";
            Texture2D cached;
            if (hudTexCache.TryGetValue(key, out cached))
            {
                return cached;
            }

            radius = Mathf.Min(radius, Mathf.Min(w, h) / 2);
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.DontSave };
            var white = new Color(1f, 1f, 1f, 1f);
            var clear = new Color(0f, 0f, 0f, 0f);
            var r = Mathf.Max(radius, 0);
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    // signed distance from the corner circle's centre; inside
                    // the rounded rect means the pixel lies within the radius
                    // of some interior point, tested per corner band
                    var inside = true;
                    if (r > 0)
                    {
                        var cx = x < r ? r : (x >= w - r ? w - 1 - r : x);
                        var cy = y < r ? r : (y >= h - r ? h - 1 - r : y);
                        // only the corner quadrants get the arc test
                        if ((x < r && y < r) || (x >= w - r && y < r) ||
                            (x < r && y >= h - r) || (x >= w - r && y >= h - r))
                        {
                            var dx = x - cx;
                            var dy = y - cy;
                            inside = dx * dx + dy * dy <= (r + 0.4f) * (r + 0.4f);
                        }
                    }
                    tex.SetPixel(x, y, inside ? white : clear);
                }
            }
            tex.Apply();
            hudTexCache[key] = tex;
            return tex;
        }

        /// <summary>Clears and destroys every generated HUD face (screen changed).</summary>
        private void ClearHudTextures()
        {
            foreach (var kv in hudTexCache)
            {
                if (kv.Value != null)
                {
                    Destroy(kv.Value);
                }
            }
            hudTexCache.Clear();
        }

        /// <summary>
        /// Fallback chain for the HUD font: the imgui skin, then unity's own
        /// builtins. Returns the first candidate that measures non-empty text;
        /// a null-returning or zero-measuring font fails the chain instead of
        /// silently painting every label invisible.
        /// </summary>
        private Font ResolveHudFont()
        {
            var candidates = new List<Font>();
            try
            {
                if (GUI.skin != null && GUI.skin.font != null) candidates.Add(GUI.skin.font);
            }
            catch (Exception) { /* platform skin unavailable */ }
            try
            {
                var legacy = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (legacy != null) candidates.Add(legacy);
            }
            catch (Exception) { /* builtin absent on this player */ }
            try
            {
                var arial = Resources.GetBuiltinResource<Font>("Arial.ttf");
                if (arial != null) candidates.Add(arial);
            }
            catch (Exception) { /* builtin absent on this player */ }

            foreach (var f in candidates)
            {
                if (HudFontMeasures(f)) return f;
            }
            return candidates.Count > 0 ? candidates[0] : null;
        }

        /// <summary>True when the font rasterises a probe string to real pixels.</summary>
        private bool HudFontMeasures(Font f)
        {
            if (f == null) return false;
            try
            {
                var probe = new GUIStyle { font = f, fontSize = 16 };
                var size = probe.CalcSize(new GUIContent("Hj"));
                return size.x >= 1f && size.y >= 1f;
            }
            catch (Exception) { return false; }
        }

        private string HudFontProbe(Font f)
        {
            try
            {
                var probe = new GUIStyle { font = f, fontSize = 16 };
                var size = probe.CalcSize(new GUIContent("Hj"));
                return $"{size.x:F1}x{size.y:F1}px";
            }
            catch (Exception e) { return $"error:{e.Message}"; }
        }

        private void EnsureHudStyles()
        {
            if (hudStylesWidth == Screen.width && hudStylesHeight == Screen.height &&
                hudBarStyle != null)
            {
                return;
            }
            // every generated face below is sized against THIS resolution;
            // a stale set from the old one would paint crisp-once shapes at
            // the wrong scale, so the cache turns over with the layout
            ClearHudTextures();
            hudStylesWidth = Screen.width;
            hudStylesHeight = Screen.height;

            // A platform whose imgui skin carries no USABLE font (windows GL
            // hands back a skin font that measures zero-sized) would leave
            // every label painted invisible while the rects still look like a
            // working UI. Resolve through the fallback chain and keep the
            // FIRST candidate that actually measures text, not the first
            // non-null one.
            if (hudFont == null || !HudFontMeasures(hudFont))
            {
                var previous = hudFont;
                hudFont = ResolveHudFont();
                if (previous != null && hudFont != null && hudFont != previous)
                {
                    Debug.Log($"[hud] skin font unusable (measured {(previous != null ? HudFontProbe(previous) : "null")}), fell back to '{hudFont.name}'");
                }
            }
            if (hudBarTex == null)
            {
                hudBarTex = SolidTex(new Color(0.063f, 0.067f, 0.078f, 0.94f));
                hudBtnTex = SolidTex(new Color(0.157f, 0.165f, 0.196f, 1f));
                hudBtnDownTex = SolidTex(new Color(0.235f, 0.247f, 0.29f, 1f));
                hudChipOnTex = SolidTex(new Color(0.204f, 0.216f, 0.259f, 1f));
                hudChipOffTex = SolidTex(new Color(0.133f, 0.137f, 0.161f, 1f));
                hudHandleTex = SolidTex(new Color(0.09f, 0.094f, 0.11f, 0.9f));
            }

            // floor the glyph size so labels stay legible even on tiny windows;
            // every rect below is derived from THIS number, never from raw units
            hudFontSize = Mathf.Max(13, Mathf.RoundToInt(12.5f * UiUnit));
            var fs = hudFontSize;
            var ink = new Color(0.91f, 0.914f, 0.925f, 1f);
            var dim = new Color(0.59f, 0.596f, 0.627f, 1f);

            hudTextStyle = new GUIStyle { font = hudFont, fontSize = fs, alignment = TextAnchor.MiddleLeft };
            hudTextStyle.normal.textColor = ink;

            hudButtonStyle = new GUIStyle { font = hudFont, fontSize = fs, alignment = TextAnchor.MiddleCenter };
            hudButtonStyle.normal.background = hudBtnTex;
            hudButtonStyle.normal.textColor = ink;
            hudButtonStyle.active.background = hudBtnDownTex;
            hudButtonStyle.active.textColor = ink;
            hudButtonStyle.hover.background = hudBtnDownTex;
            hudButtonStyle.hover.textColor = ink;

            hudChipOnStyle = new GUIStyle { font = hudFont, fontSize = fs, alignment = TextAnchor.MiddleCenter };
            hudChipOnStyle.normal.background = hudChipOnTex;
            hudChipOnStyle.normal.textColor = ink;
            hudChipOnStyle.active.background = hudBtnDownTex;
            hudChipOnStyle.active.textColor = ink;

            hudChipOffStyle = new GUIStyle { font = hudFont, fontSize = fs, alignment = TextAnchor.MiddleCenter };
            hudChipOffStyle.normal.background = hudChipOffTex;
            hudChipOffStyle.normal.textColor = dim;
            hudChipOffStyle.active.background = hudBtnDownTex;
            hudChipOffStyle.active.textColor = ink;

            hudBarStyle = new GUIStyle { font = hudFont, fontSize = fs };
            hudBarStyle.normal.background = hudBarTex;
            hudBarStyle.normal.textColor = ink;

            // the idle handle chip. The solid background is deliberate: on a
            // platform whose skin font resolves to nothing usable, the glyph
            // itself can fail to paint, and a background-only chip still shows
            // the owner WHERE the transport lives. Ink is full-strength white
            // so the glyph reads clearly against the dark chip.
            hudHandleStyle = new GUIStyle(hudButtonStyle);
            hudHandleStyle.alignment = TextAnchor.MiddleCenter;
            hudHandleStyle.padding = new RectOffset(0, 0, 0, 0);
            hudHandleStyle.margin = new RectOffset(0, 0, 0, 0);
            hudHandleStyle.stretchHeight = true;
            hudHandleStyle.stretchWidth = true;
            hudHandleStyle.normal.background = hudHandleTex;
            hudHandleStyle.hover.background = hudBtnDownTex;
            hudHandleStyle.active.background = hudBtnDownTex;
            hudHandleStyle.normal.textColor = new Color(0.96f, 0.965f, 0.975f, 1f);
            hudHandleStyle.hover.textColor = new Color(1f, 1f, 1f, 1f);
            hudHandleStyle.active.textColor = new Color(1f, 1f, 1f, 1f);

            hudHandlePinnedStyle = new GUIStyle(hudHandleStyle);
            hudHandlePinnedStyle.normal.background = hudChipOnTex;
            hudHandlePinnedStyle.normal.textColor = new Color(0.82f, 0.86f, 0.95f, 1f);
        }

        private void OnGUI()
        {
            // headless captures set DANCE_HIDE_GUI so the transport panel does not land in the frames
            if (System.Environment.GetEnvironmentVariable("DANCE_HIDE_GUI") == "1")
            {
                return;
            }

            if (Input.GetKeyDown(KeyCode.Tab))
            {
                guiHidden = !guiHidden;
                hudPinned = false;
            }
            if (guiHidden)
            {
                return;
            }

            DrawTransportHud();
        }

        /// <summary>Live control set: one entry per setting, sourced from current state.</summary>
        private List<HudItem> BuildHudItems()
        {
            var items = new List<HudItem>(8);
            if (driver == null)
            {
                items.Add(new HudItem { kind = HudKind.Text, textFn = () => "loading" });
                return items;
            }

            var d = driver;
            items.Add(new HudItem
            {
                kind = HudKind.Button,
                label = d.paused ? "play" : "pause",
                onClick = TogglePause,
            });
            // the readout's full extent IS the scrubber's maxValue, so the
            // clock denominator and the track share one authority (N11): the
            // actual concert length, re-read live every frame
            items.Add(new HudItem
            {
                kind = HudKind.Text,
                textFn = () =>
                {
                    var t = (float)d.RoutineTime;
                    var dur = Mathf.Max(ScrubDuration, 0.001f);
                    return $"{(int)t / 60}:{(int)(t % 60):02} / {(int)dur / 60}:{(int)(dur % 60):02}";
                },
            });
            // The write is clamped to the schedule's own end: RoutineDriver.Seek
            // folds any value past Duration back around with Mathf.Repeat
            // (RoutineDriver.cs, Seek), so a scrub targeting the music-only
            // tail would otherwise teleport the clock to the song's start.
            // Upstream ownership of seek-past-end semantics sits elsewhere;
            // this binding reports the divergence instead of tripping it.
            items.Add(new HudItem
            {
                kind = HudKind.Slider,
                readValue = () => (float)d.RoutineTime,
                writeValue = v => d.Seek(Mathf.Min(v, Mathf.Max(d.Duration, 0.001f))),
                minValue = 0f,
                maxValue = Mathf.Max(ScrubDuration, 0.001f),
                weight = 3f,
            });
            items.Add(new HudItem
            {
                kind = HudKind.Slider,
                readValue = () => d.rate,
                writeValue = v => d.rate = v,
                minValue = 0.25f,
                maxValue = 2f,
                weight = 1f,
                label = "x",
                valueSample = "1.00x",
            });
            // the camera chip names the ACTIVE framing - static, dynamic or
            // free - and each click cycles to the next; key C runs the same
            // cycle. The highlight keeps its settled meaning: lit while the
            // cast-following or player-driven view is engaged, dim on the fixed
            // frontal default.
            var camLabel = cameraMode == CameraMode.Static
                ? "static"
                : cameraMode == CameraMode.Free
                    ? "free"
                    : "dynamic";
            items.Add(new HudItem
            {
                kind = HudKind.Chip,
                label = camLabel,
                on = cameraMode != CameraMode.Static,
                onClick = ToggleCameraMode,
            });
            // the placement chip NAMES THE ACTIVE MODE - 'authored' is the
            // concert's own formation staging (AuthoredTrack), 'lanes' is the
            // lined-up XY-locked learning layout (FixedLane) - and one click
            // flips between exactly those two. Label/readout only: the flip
            // itself runs the same toggle function key V uses, whose semantics
            // are owned elsewhere.
            var placementLabel = d.placementMode == RoutineDriver.PlacementMode.FixedLane
                ? "lanes"
                : "authored";
            items.Add(new HudItem
            {
                kind = HudKind.Chip,
                label = placementLabel,
                on = true,
                onClick = TogglePlacementMode,
            });
            return items;
        }

        private void DrawTransportHud()
        {
            EnsureHudStyles();

            // verification knob: DANCE_HUD_PIN=1 forces the bar open so a
            // headless capture can frame it without simulating a hover
            if (!hudPinChecked)
            {
                hudPinChecked = true;
                if (System.Environment.GetEnvironmentVariable("DANCE_HUD_PIN") == "1")
                {
                    hudPinned = true;
                    hudAlpha = 1f;
                }
            }

            // first-run default: playback starting pins the bar open for a few
            // seconds so the transport is discovered without anyone knowing to
            // hover the corner; afterwards the usual hover/pin rules take over
            // and the bar folds back to its handle
            if (!hudIntroStarted && driver != null && !driver.holdForMusic &&
                driver.RoutineTime > 0.01)
            {
                hudIntroStarted = true;
                hudIntroUntil = Time.unscaledTime + HudIntroSeconds;
                Debug.Log($"[hud] first-run intro: transport bar pinned open for {HudIntroSeconds:0}s");
            }
            var introActive = hudIntroStarted && Time.unscaledTime < hudIntroUntil;

            // every rect derives from the SAME glyph height the labels use,
            // so no element can ever be smaller than the text inside it
            var fs = hudFontSize;
            var margin = 0.9f * fs;
            // tightened rhythm: a shorter bar reads better at the same glyph
            // size, so the padding and gaps come in half a notch while every
            // value stays a multiple of the ONE unit
            var barH = 2.4f * fs;
            var gap = 0.45f * fs;
            var padX = 0.55f * fs;

            if (!hudDebugLogged)
            {
                hudDebugLogged = true;
                Debug.Log($"[hud] ready {Screen.width}x{Screen.height} unit={UiUnit:F2} fs={fs} " +
                          $"font={(hudFont != null ? hudFont.name : "NONE")} probe={HudFontProbe(hudFont)} " +
                          $"barH={barH:F1} margin={margin:F1}");
            }
            if (System.Environment.GetEnvironmentVariable("DANCE_HUD_DEBUG") == "1" && Time.frameCount % 300 == 0)
            {
                Debug.Log($"[hud] Screen={Screen.width}x{Screen.height} u={UiUnit:F2} fs={fs} margin={margin:F1} barH={barH:F1} alpha={hudAlpha:F2} pinned={hudPinned} intro={introActive} hidden={guiHidden}");
            }

            var items = BuildHudItems();

            // ---- measure: fixed items by their text, sliders ask for a SHARE ----
            //
            // The settled shape rule (owner N1): the bar sits comfortably
            // inside the LOWER HALF of the screen width. The old layout gave
            // the sliders every pixel left over (flexPool = availW - rest),
            // which stretched the bar to ~98% of the display at any
            // resolution. Now the sliders first ASK for a weight-proportional
            // share of a FIXED budget (track ~= weight * kHudSliderBaseUnits
            // glyphs, plus the readout), and only when that ask exceeds the
            // budget do they compress proportionally toward a legibility
            // floor. Leftover space stays empty: the bar is as long as its
            // contents, never as long as the screen.
            float fixedW = 0f;
            var flexMin = new List<float>();
            var flexWant = new List<float>();
            foreach (var it in items)
            {
                switch (it.kind)
                {
                    case HudKind.Text:
                        fixedW += hudTextStyle.CalcSize(new GUIContent(it.textFn != null ? it.textFn() : it.label)).x + 2f * padX;
                        break;
                    case HudKind.Button:
                    case HudKind.Chip:
                        fixedW += hudButtonStyle.CalcSize(new GUIContent(it.label)).x + 2.2f * padX;
                        break;
                    case HudKind.Slider:
                        float valW = HudValueWidth(it, fs);
                        // the ASK: weight-proportional track, in glyph units
                        flexWant.Add(it.weight * kHudSliderBaseUnits * fs + valW);
                        // the FLOOR: still glyph-derived, still weight-scaled,
                        // so a tiny window degrades gracefully instead of
                        // clipping or overlapping labels
                        flexMin.Add(Mathf.Max(3.2f * fs * it.weight, 3f * fs) + valW);
                        break;
                }
            }

            // ---- handle: a legible, always-visible chip with a real glyph ----
            //
            // The old idle state was a 3.6u x 2.4u rect of 28%-alpha dots -
            // about 13x10 pixels at 1080p, invisible against stage footage
            // and impossible to hit. The handle is now a solid dark chip with
            // its own background texture, so it stays visible even on a
            // platform whose font resolves to nothing, and its hit rect is
            // padded so hover and click always land. The glyph is plain
            // ASCII so every font in the fallback chain can paint it.
            const string handleGlyph = ">>";
            var handleTextSize = hudButtonStyle.CalcSize(new GUIContent(handleGlyph));
            var handleW = handleTextSize.x + 1.6f * padX;
            var handleH = 1.8f * fs;
            var handle = new Rect(margin, Screen.height - margin - handleH, handleW, handleH);
            var hitSlop = 0.4f * fs;
            var handleHit = new Rect(handle.x - hitSlop, handle.y - hitSlop,
                                     handle.width + 2f * hitSlop, handle.height + 2f * hitSlop);

            var availW = Screen.width - 2f * margin;
            float gapsW = gap * Mathf.Max(1, items.Count);
            float nonFlexW = handleW + gapsW + fixedW;

            float totalFlexWant = 0f, totalFlexMin = 0f;
            foreach (var fm in flexMin) totalFlexMin += fm;
            foreach (var fw in flexWant) totalFlexWant += fw;

            // The content budget: never more than the settled share of the
            // screen, never less than the fixed controls + slider floors
            // need to stay legible. A window narrower than the floor simply
            // shows the floor (graceful degrade), which only happens far
            // below 720p-class sizes.
            float budget = Mathf.Max(nonFlexW + totalFlexMin,
                                     Mathf.Min(availW, kHudMaxBarWidthFrac * Screen.width));
            float flexPool = Mathf.Max(0f, budget - nonFlexW);

            // Allocation: every slider takes its wanted share first; when the
            // wants outrun the pool, all sliders give ground TOGETHER, their
            // slack compressed by one uniform factor toward the floor. Weight
            // stays respected because both ends of every slider's range are
            // weight-proportional. Leftover room past the wants stays EMPTY.
            var flexW = new List<float>();
            {
                int i = 0;
                foreach (var it in items)
                {
                    if (it.kind != HudKind.Slider) continue;
                    float want = flexWant[i], floor = flexMin[i];
                    float share;
                    if (totalFlexWant <= flexPool)
                    {
                        share = want;
                    }
                    else
                    {
                        float minSum = totalFlexMin;
                        float slackSum = totalFlexWant - minSum;
                        float t = slackSum > 1e-4f ? (flexPool - minSum) / slackSum : 0f;
                        t = Mathf.Clamp01(t);
                        share = Mathf.Max(floor, floor + (want - floor) * t);
                    }
                    flexW.Add(share);
                    i++;
                }
            }

            // ---- bar rect: bottom-left, hugging content up to the margin ----
            // The bar reserves the handle's strip as its leading segment, so
            // the chip never sits on top of a control and the collapse click
            // target is always the thing that looks like a button. Its length
            // is the CONTENT's length - capped at the settled share of the
            // screen - never the remaining screen width.
            float contentW = nonFlexW;
            foreach (var fw in flexW) contentW += fw;
            contentW = Mathf.Min(contentW, availW);
            var bar = new Rect(margin, Screen.height - margin - barH, contentW, barH);

            // ---- reveal: handle always painted; bar on hover, pin or intro ----
            var mouse = Event.current.mousePosition;
            bool expanded = hudAlpha > 0.55f;
            var zone = expanded ? bar : handleHit;
            bool hover = zone.Contains(mouse) || (expanded && handleHit.Contains(mouse));
            // the first-run intro holds the bar open on its own, so playback
            // discovery never depends on anyone knowing to hover the corner
            float target = (hudPinned || hover || introActive) ? 1f : 0f;
            hudAlpha = Mathf.MoveTowards(hudAlpha, target, Time.unscaledDeltaTime * 6f);

            if (Event.current.type == EventType.MouseDown && Event.current.button == 0 && handleHit.Contains(mouse))
            {
                // click guarantees the toggle in both directions: collapsed ->
                // pinned open (and straight past the expansion threshold),
                // open -> folded back to the handle
                hudPinned = !hudPinned;
                if (hudPinned)
                {
                    hudAlpha = Mathf.Max(hudAlpha, 0.6f);
                }
                Event.current.Use();
            }

            // ---- collapsed: the handle chip IS the visible transport ----
            if (hudAlpha <= 0.02f)
            {
                GUI.Label(handle, handleGlyph, hudHandleStyle);
                return;
            }

            // ---- bar backdrop, faded in ----
            var barCol = new Color(1f, 1f, 1f, hudAlpha);
            var prevBg = GUI.contentColor;
            GUI.color = barCol;
            GUI.Box(bar, GUIContent.none, hudBarStyle);
            GUI.color = prevBg;

            // ---- flow items left-to-right inside the bar, past the handle ----
            var inner = new Rect(bar.x + handleW + gap, bar.y,
                                 bar.width - handleW - gap - padX, barH);
            float x = inner.x;
            var rowH = barH - 1.0f * fs;
            var ry = bar.y + 0.5f * fs;
            int fi = 0;
            foreach (var it in items)
            {
                float w;
                switch (it.kind)
                {
                    case HudKind.Text:
                        w = hudTextStyle.CalcSize(new GUIContent(it.textFn != null ? it.textFn() : it.label)).x + 2f * padX;
                        break;
                    case HudKind.Button:
                    case HudKind.Chip:
                        w = hudButtonStyle.CalcSize(new GUIContent(it.label)).x + 2.2f * padX;
                        break;
                    default:
                        w = flexW[fi++];
                        break;
                }
                w = Mathf.Min(w, Mathf.Max(0f, inner.x + inner.width - x));
                var r = new Rect(x, ry, w, rowH);

                switch (it.kind)
                {
                    case HudKind.Text:
                        GUI.Label(r, it.textFn != null ? it.textFn() : it.label, hudTextStyle);
                        break;
                    case HudKind.Button:
                        if (GUI.Button(r, it.label, hudButtonStyle) && it.onClick != null) it.onClick();
                        break;
                    case HudKind.Chip:
                        if (GUI.Button(r, it.label, it.on ? hudChipOnStyle : hudChipOffStyle) && it.onClick != null) it.onClick();
                        break;
                    case HudKind.Slider:
                        DrawCustomSlider(it, fi - 1, r, rowH, fs, padX);
                        break;
                }
                x += w + gap;
            }

            // handle last, painted on top of the bar: same chip look in every
            // state, and clicking it folds the bar back down
            GUI.Label(handle, handleGlyph, hudHandlePinnedStyle);
        }

        /// <summary>Width reserved beside a slider track for its live readout.</summary>
        private float HudValueWidth(HudItem it, int fs)
        {
            return string.IsNullOrEmpty(it.valueSample)
                ? 0f
                : hudTextStyle.CalcSize(new GUIContent(it.valueSample)).x + 0.5f * fs;
        }

        /// <summary>
        /// Custom-drawn slider skin (owner N5): rounded track, accent fill up
        /// to the thumb, pill thumb, brightened under hover and drag. All
        /// faces come from RoundedFace - generated pixels, no external
        /// assets - and every dimension derives from the glyph size. Dragging
        /// sets the value continuously and a press anywhere on the track
        /// jumps the thumb there. If anything in the custom path fails, the
        /// control degrades to a plain HUD-styled HorizontalSlider rather
        /// than taking OnGUI down mid-frame.
        /// </summary>
        private void DrawCustomSlider(HudItem it, int sliderIndex, Rect r, float rowH, int fs, float padX)
        {
            float valW = HudValueWidth(it, fs);
            var track = new Rect(r.x, r.y + (rowH - fs) * 0.5f,
                                 Mathf.Max(2f * fs, r.width - valW), fs);
            float cur = it.readValue != null ? it.readValue() : it.minValue;
            float span = Mathf.Max(1e-4f, it.maxValue - it.minValue);

            // graceful fallback: never crash OnGUI on a platform where the
            // generated faces fail (context loss, zero-size window edge cases)
            Texture2D trackFace = null, thumbFace = null;
            try
            {
                var trackH = Mathf.Max(3, Mathf.RoundToInt(0.5f * fs));
                var thW = Mathf.Max(4, Mathf.RoundToInt(0.8f * fs));
                var thH = Mathf.Max(trackH + 2, Mathf.RoundToInt(1.15f * fs));
                trackFace = RoundedFace(Mathf.Max(2, Mathf.RoundToInt(track.width)), trackH, trackH / 2);
                thumbFace = RoundedFace(thW, thH, thW / 2);
                if (trackFace == null || thumbFace == null) throw new InvalidOperationException("hud face missing");
            }
            catch (Exception)
            {
                cur = GUI.HorizontalSlider(new Rect(r.x, r.y + (rowH - fs) * 0.5f,
                                                    Mathf.Max(2f * fs, r.width - valW), fs),
                                           cur, it.minValue, it.maxValue);
                if (it.writeValue != null && Mathf.Abs(cur - (it.readValue != null ? it.readValue() : it.minValue)) > 1e-4f)
                {
                    it.writeValue(cur);
                }
                if (!string.IsNullOrEmpty(it.valueSample))
                {
                    GUI.Label(new Rect(track.xMax + 0.2f * fs, r.y, valW, rowH),
                              $"{cur:0.00}{it.label}", hudTextStyle);
                }
                return;
            }

            var ev = Event.current;
            int id = GUIUtility.GetControlID(9000 + sliderIndex, FocusType.Passive);
            var hitSlop = 0.25f * fs;
            var hit = new Rect(track.x, track.y - hitSlop, track.width, track.height + 2f * hitSlop);
            bool hovered = hit.Contains(ev.mousePosition);

            Action<float> commit = nv =>
            {
                nv = Mathf.Clamp(nv, it.minValue, it.maxValue);
                if (it.writeValue != null) it.writeValue(nv);
            };

            if (ev.type == EventType.MouseDown && ev.button == 0 && hovered)
            {
                hudSliderHotId = id;
                var frac = Mathf.Clamp01((ev.mousePosition.x - track.x) / Mathf.Max(1f, track.width));
                commit(it.minValue + frac * span);
                ev.Use();
            }
            else if (hudSliderHotId == id)
            {
                if (ev.type == EventType.MouseDrag)
                {
                    var frac = Mathf.Clamp01((ev.mousePosition.x - track.x) / Mathf.Max(1f, track.width));
                    commit(it.minValue + frac * span);
                    ev.Use();
                }
                else if (ev.type == EventType.MouseUp)
                {
                    hudSliderHotId = 0;
                    ev.Use();
                }
                // other event types fall through to the paint pass below;
                // mouse motion already drives a Repaint on its own
            }

            bool engaged = hudSliderHotId == id || hovered;
            float shown = Mathf.Clamp(cur, it.minValue, it.maxValue);
            float progress = Mathf.Clamp01((shown - it.minValue) / span);

            // ---- paint: track bed, accent fill, pill thumb ----
            var prevCol = GUI.color;
            GUI.color = HudTrackBg;
            GUI.DrawTexture(new Rect(track.x, track.y + (track.height - trackFace.height) * 0.5f,
                                     trackFace.width, trackFace.height), trackFace);

            // the fill paints only the travelled share of the pill: drawing
            // the sub-range keeps the corner rounding true instead of
            // squashing the whole face into a sliver at low progress
            var fillFrac = progress * (double)trackFace.width / track.width;
            if (fillFrac > 0.0 && track.width >= 1f)
            {
                var fillRight = Mathf.Min(track.xMax, track.x + progress * track.width);
                GUI.color = engaged ? HudAccentBright : HudAccent;
                GUI.DrawTextureWithTexCoords(
                    new Rect(track.x, track.y + (track.height - trackFace.height) * 0.5f,
                             Mathf.Max(0f, fillRight - track.x), trackFace.height),
                    trackFace, new Rect(0f, 0f, (float)fillFrac, 1f));
            }

            var thX = track.x + progress * Mathf.Max(0f, trackFace.width - thumbFace.width)
                      + 0f;
            var thY = track.y + (track.height - thumbFace.height) * 0.5f;
            GUI.color = engaged ? Color.white : HudThumbInk;
            GUI.DrawTexture(new Rect(thX, thY, thumbFace.width, thumbFace.height), thumbFace);
            GUI.color = prevCol;

            if (!string.IsNullOrEmpty(it.valueSample))
            {
                GUI.Label(new Rect(track.xMax + 0.2f * fs, r.y, valW, rowH),
                          $"{shown:0.00}{it.label}", hudTextStyle);
            }
        }

        // ------------------------------------------------------------------
        // TEST-ONLY VERIFICATION HOOKS (wine rig cannot inject input)
        //
        // Both scripts below are OFF unless their env var names the work;
        // with no env set the per-frame cost is one boolean field test and
        // ONE startup string lookup each (parsed once, cached, never again).
        // Each hook disarms itself after its single pass, so ordinary frames
        // stop paying even after a probe run. No behaviour, layout or
        // semantics change ships behind these knobs.
        //
        //   DANCE_TOGGLE_SPAM=N   Once routine time passes ~5 s during
        //       playback, invokes TogglePlacementMode() N times spaced ~5
        //       frames apart, logging "[toggle-probe] i=<n> mode=<m>
        //       slots=(per-slot x,z)" after each settles.
        //
        //   DANCE_SEEK_PROBE=t1,t2,...
        //       At each listed routine time drives the clock through the
        //       SAME Seek path the scrubber's writeValue calls
        //       (driver.Seek), waits two settled poses, then logs
        //       "[seek-probe] t=<t> actual=<routineTime> rendered=(per-slot
        //       hip x,y,z)" AND "predicted=(placement-rule stage coords:
        //       formation.Evaluate(slotGroup, t))". When the list ends the
        //       placement mode flips ONCE and the list replays, so every
        //       probe also fires after a mode flip. Predicted values come
        //       from the public FormationPlayer surface (stage space, the
        //       placement rule's formation term); rendered values come from
        //       the dancer's own measured core centre.
        // ------------------------------------------------------------------

        private bool probeEnvParsed;
        private bool probeSpamDone;
        private bool probeSpamStarted;
        private bool probeSpamSettleLogging;
        private int probeSpamLeft;
        private int probeSpamCount;
        private int probeSpamWait;
        private bool probeSeekDone;
        private float[] probeSeekTimes = Array.Empty<float>();
        private int probeSeekIndex;
        private int probeSeekWait;
        private bool probeSeekModeFlipped;

        /// <summary>Parses both probe env vars exactly once.</summary>
        private void ParseProbeEnv()
        {
            probeEnvParsed = true;
            try
            {
                var spam = System.Environment.GetEnvironmentVariable("DANCE_TOGGLE_SPAM");
                int n;
                if (!string.IsNullOrEmpty(spam) && int.TryParse(spam, out n) && n > 0)
                {
                    probeSpamLeft = n;
                    Debug.Log($"[probe] toggle-spam armed: {n} toggles starting at t>=5s");
                }

                var seek = System.Environment.GetEnvironmentVariable("DANCE_SEEK_PROBE");
                if (!string.IsNullOrEmpty(seek))
                {
                    var parts = seek.Split(',');
                    var times = new List<float>(parts.Length);
                    foreach (var raw in parts)
                    {
                        float t;
                        if (float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out t) && t >= 0f)
                        {
                            times.Add(t);
                        }
                    }
                    if (times.Count > 0)
                    {
                        probeSeekTimes = times.ToArray();
                        Debug.Log($"[probe] seek-probe armed at t=[{string.Join(",", probeSeekTimes)}] x2 passes (before/after one mode flip)");
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[probe] env parse failed, probes disabled: {e.Message}");
                probeSpamLeft = 0;
                probeSeekTimes = Array.Empty<float>();
            }
        }

        /// <summary>Per-frame probe tick; both machines idle-out after one pass.</summary>
        private void TickVerificationProbes()
        {
            if (!probeEnvParsed) ParseProbeEnv();
            if (probeSpamDone && probeSeekDone) return;
            if (driver == null || !driver.HasAppliedPose) return;

            if (!probeSpamDone && probeSpamLeft > 0)
            {
                if (!probeSpamStarted)
                {
                    if (driver.RoutineTime >= 5.0)
                    {
                        probeSpamStarted = true;
                        probeSpamWait = 1;
                    }
                }
                else if (probeSpamWait > 0)
                {
                    probeSpamWait--;
                }
                else if (!probeSpamSettleLogging)
                {
                    TogglePlacementMode();
                    probeSpamSettleLogging = true;
                    probeSpamWait = 3; // let the re-anchor settle before reading
                }
                else
                {
                    LogToggleProbe(++probeSpamCount);
                    probeSpamLeft--;
                    probeSpamSettleLogging = false;
                    if (probeSpamLeft <= 0)
                    {
                        probeSpamDone = true;
                    }
                    else
                    {
                        probeSpamWait = 2; // ~5 frames between invocations
                    }
                }
            }

            if (!probeSeekDone && probeSeekTimes.Length > 0)
            {
                if (probeSeekWait > 0)
                {
                    probeSeekWait--;
                    if (probeSeekWait == 0)
                    {
                        LogSeekProbe(probeSeekTimes[probeSeekIndex]);
                        probeSeekIndex++;
                        if (probeSeekIndex >= probeSeekTimes.Length)
                        {
                            if (!probeSeekModeFlipped)
                            {
                                // the brief requires the probes to fire after a
                                // mode flip too: flip once, replay the list
                                TogglePlacementMode();
                                probeSeekModeFlipped = true;
                                probeSeekIndex = 0;
                            }
                            else
                            {
                                probeSeekDone = true;
                            }
                        }
                        else
                        {
                            ArmNextSeekProbe();
                        }
                    }
                }
                else
                {
                    ArmNextSeekProbe();
                }
            }
        }

        /// <summary>Fires one probe time through the scrubber's own seek path.</summary>
        private void ArmNextSeekProbe()
        {
            driver.Seek(probeSeekTimes[probeSeekIndex]);
            probeSeekWait = 2; // two settled poses before the render read
        }

        private void LogToggleProbe(int ordinal)
        {
            var slots = new StringBuilder();
            foreach (var slot in driver.ensemble)
            {
                if (slot.member == null) continue;
                var c = slot.member.CoreCentre;
                slots.Append($"{slot.slotGroup}=({c.x:F2},{c.z:F2});");
            }
            Debug.Log($"[toggle-probe] i={ordinal} mode={driver.placementMode} slots=({slots})");
        }

        private void LogSeekProbe(float requested)
        {
            var rendered = new StringBuilder();
            var predicted = new StringBuilder();
            foreach (var slot in driver.ensemble)
            {
                if (slot.member == null) continue;
                slot.member.MeasureRenderedPose(out var body, out _, out _, out _);
                rendered.Append($"{slot.slotGroup}=({body.x:F2},{body.y:F2},{body.z:F2});");
                Vector3 pos;
                float rotY;
                bool visible;
                predicted.Append(string.IsNullOrEmpty(slot.slotGroup)
                    ? $"{slot.slotGroup}=na;"
                    : driver.formation.Evaluate(slot.slotGroup, (float)driver.RoutineTime, out pos, out rotY, out visible)
                        ? $"{slot.slotGroup}=({pos.x:F2},{pos.z:F2});"
                        : $"{slot.slotGroup}=miss;");
            }
            Debug.Log($"[seek-probe] t={requested:F2} actual={driver.RoutineTime:F2} rendered=({rendered})");
            Debug.Log($"[seek-probe] t={requested:F2} predicted=({predicted})");
        }

        private void TogglePause()
        {
            if (driver == null) return;
            driver.paused = !driver.paused;
        }

        /// <summary>
        /// Cycles through the three player-facing framings - static, dynamic,
        /// free - in that order. The env var picks the startup mode; this is
        /// the in-session switch (key C, panel chip). Entering Free seeds the
        /// orbit from the live camera pose so the hand-off never snaps, and the
        /// persistent screen tilt is untouched by the cycle: it rides on top of
        /// whichever mode comes next. Startup-only modes (lockpan, concert) are
        /// not part of the cycle; stepping off one lands on Static.
        /// </summary>
        private void ToggleCameraMode()
        {
            switch (cameraMode)
            {
                case CameraMode.Static:
                    cameraMode = CameraMode.Dynamic;
                    break;
                case CameraMode.Dynamic:
                    cameraMode = CameraMode.Free;
                    // re-derive the orbit from whatever framing the dynamic
                    // view was holding, so the first free frame matches it
                    freeSeeded = false;
                    break;
                default:
                    cameraMode = CameraMode.Static;
                    break;
            }
            Debug.Log($"[dancelab] cam={cameraMode} tiltDeg={(ScreenTiltArmed ? EffectiveScreenTiltDeg() : 0f):F1}");
        }

        /// <summary>
        /// Flips between the TWO placement modes the owner defined (N12):
        /// AuthoredTrack (the dynamic system that does not teleport) and
        /// FixedLane (lined up, X/Z locked, vertical jump arcs free to ride
        /// through — see PlaceInLane's Y-channel note in RoutineDriver).
        ///
        /// The mapping is total over the enum: FixedLane -> AuthoredTrack,
        /// EVERYTHING else -> FixedLane. The reachable state set after one
        /// press is therefore exactly {AuthoredTrack, FixedLane}, and the
        /// toggle alternates those two forever after — no third state
        /// (StaticSlot, ClipRoot, or a future member) can creep in through
        /// the toggle even when DANCE_PLACEMENT opened the driver somewhere
        /// else first.
        ///
        /// Every flip resyncs the placement state (owner subgoal N2): stale
        /// snap trackers, seam pins, continuity-guard bases and formation
        /// caches from the OLD mode are cleared while the standing root
        /// correction and the held anchors survive untouched — a flip is not
        /// a concert cut signal, and re-seeding the anchors there would
        /// manufacture an unsanctioned relocation wherever the formation had
        /// moved more than the anchor drift budget since. With every
        /// cross-mode residual channel gone, pressing the toggle any number
        /// of times lands on exactly the same placement state regardless of
        /// press count or parity. The room re-anchor rides the same path a
        /// startup override takes (key V, panel button).
        /// </summary>
        private void TogglePlacementMode()
        {
            if (driver == null) return;
            driver.placementMode = driver.placementMode == RoutineDriver.PlacementMode.FixedLane
                ? RoutineDriver.PlacementMode.AuthoredTrack
                : RoutineDriver.PlacementMode.FixedLane;
            driver.ResyncPlacementState("toggle");
            roomAnchored = false;
            roomPoseBaseline = driver.PoseCount;
            Debug.Log($"[dancelab] placement={driver.placementMode}");
        }

        [System.Serializable]
        private class LibraryBlob
        {
            public RigBlob rig;
        }

        [System.Serializable]
        private class RigBlob
        {
            public string root;
            public string[] paths;
            public Dictionary<string, string> parents;
        }
    }
}
