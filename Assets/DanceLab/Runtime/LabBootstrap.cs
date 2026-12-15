using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>Loads the routine bank and drives the routine driver, feeding local keyboard ui.</summary>
    public sealed class LabBootstrap : MonoBehaviour
    {
        public RoutineDriver driver;
        public Camera labCamera;

        /// <summary>Scroll-wheel zoom factor; 1 is the auto-framed view.</summary>
        public float zoomFactor = 1f;

        /// <summary>Degrees of camera tilt added by one unit of scroll-wheel input.</summary>
        public float cameraPitchScrollDegrees = 90f;

        /// <summary>The fixed camera's distance from the centre of the cast.</summary>
        public float staticCameraDistance = EnvFloat("DANCE_CAM_STATIC_DISTANCE", 8f);

        private bool cameraPitchOverridden;
        private float cameraPitchDegrees;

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
        private GUIStyle transportFont;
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
        }

        private CameraMode cameraMode = CameraMode.Dynamic;

        /// <summary>The point the camera frames, which is the dance room's centre.</summary>
        private Vector3 cameraFocus = Vector3.zero;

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
            Screen.fullScreenMode = FullScreenMode.Windowed;

            // an audio listener is required for any AudioSource to produce sound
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

        private Vector3 StaticCameraPosition(float focusX, float focusZ, float distance)
        {
            var pitch = cameraPitchDegrees * Mathf.Deg2Rad;
            var horizontal = Mathf.Cos(pitch);
            var vertical = Mathf.Sin(pitch);
            return new Vector3(
                focusX,
                0.9f + distance * vertical,
                focusZ + distance * horizontal);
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

            // a fixed camera centres on the lane marks, so the whole group stays
            // in the middle of frame even when the walks reach further to one
            // side. the lock-pan view still uses the reachable extent because it
            // has to hold every performer.
            if (driver != null &&
                (cameraMode == CameraMode.Static || cameraMode == CameraMode.LockPan))
            {
                var live = new List<Vector3>();
                if (cameraMode == CameraMode.Static)
                {
                    driver.CollectCastMarks(live);
                }
                else
                {
                    driver.CollectFramingPlaces(live);
                }

                if (live.Count > 0)
                {
                    centers.Clear();
                    extents.Clear();
                    foreach (var place in live)
                    {
                        centers.Add(place + new Vector3(0f, 0.9f, 0f));
                        extents.Add(new Vector3(0.6f, 0.9f, 0.3f));
                    }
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
                labCamera.transform.LookAt(new Vector3(focusX, 1.0f, focusZ));
                RefreshRoomBounds();
                return;
            }

            if (cameraMode == CameraMode.Static)
            {
                // the fixed view sits a constant distance from the centre of
                // the cast, so one concert cannot leave its dancers far away
                // from the lens. zoom changes that distance without changing
                // the centre, so the dancers stay centred.
                var fit = Mathf.Max(2f, staticCameraDistance / Mathf.Max(0.35f, zoomFactor));
                labCamera.transform.position = StaticCameraPosition(focusX, focusZ, fit);
                var look = new Vector3(focusX, 0.9f, focusZ);
                var up = cameraPitchDegrees >= 89.99f ? Vector3.forward : Vector3.up;
                labCamera.transform.rotation = Quaternion.LookRotation(
                    look - labCamera.transform.position, up);
                RefreshRoomBounds();
                return;
            }


            labCamera.transform.position = focus - heading * distance + new Vector3(0f, 0.45f, 0f);
            labCamera.transform.LookAt(focus);
            RefreshRoomBounds();
        }

        /// <summary>
        /// Re-aims the camera for the positions the dancers are in right now.
        /// The deterministic capture steps the routine after the frame's own
        /// late update, so it calls this to frame the exact frame it writes.
        /// </summary>
        public void RefreshCameraFraming()
        {
            if (cameraMode == CameraMode.Dynamic)
            {
                AimCameraDynamically();
                return;
            }

            if (driver != null &&
                (driver.placementMode == RoutineDriver.PlacementMode.AuthoredTrack ||
                 driver.placementMode == RoutineDriver.PlacementMode.FixedLane ||
                 cameraMode == CameraMode.LockPan ||
                 cameraMode == CameraMode.Static))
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

        /// <summary>The centre of the cast's lane marks.</summary>
        private Vector3 LaneCentre()
        {
            var sum = Vector3.zero;
            var count = 0;
            foreach (var member in castMembers)
            {
                if (member.Instance == null)
                {
                    continue;
                }
                sum += member.CurrentSlot;
                count++;
            }
            return count > 0 ? sum / count : Vector3.zero;
        }

        /// <summary>
        /// A fixed shot that follows the cast sideways instead of breathing.
        /// The distance and pitch are solved once from the cast's assembled
        /// spread and then held, so only the pan moves while the dancers do.
        /// The zoom wheel still scales the one solved distance. A slow border
        /// zoom adds a widening floor on top of it when the cast spreads wide
        /// enough to push a hip toward the frame's edge.
        /// </summary>
        private void AimFixedDistanceFollow(Vector3 rawMin, Vector3 rawMax)
        {
            var spreadX = Mathf.Max(0f, rawMax.x - rawMin.x);
            var spreadZ = Mathf.Max(0f, rawMax.z - rawMin.z);
            if (!dynamicFixedDistanceSeeded)
            {
                // the locked shot holds the cast's assembled spread with a
                // small buffer. a full-song scan would lock the shot to the
                // widest formation the concert ever reaches, which shrinks
                // the opening line to a few percent of the frame; the buffer
                // is the zoom-out limit the fixed shot is meant to have
                spreadX = Mathf.Max(spreadX, dynamicPitchLockSpread) + 1.0f;
                spreadZ = spreadZ + 0.75f;
            }
            // the opening line's spread is the shot's floor, so a dancer who
            // walks out of it does not drag the camera backwards
            spreadX = Mathf.Max(spreadX, dynamicPitchLockSpread);
            if (!dynamicFixedDistanceSeeded && spreadX >= dynamicPitchLockSpread)
            {
                var pitch = SolveSpreadPitch(driver.CastMedianBodyHeight(),
                    Mathf.Tan(dynamicFieldOfView * 0.5f * Mathf.Deg2Rad),
                    Mathf.Max(0f, cameraHeight - dynamicAimHeight));
                if (pitch > 0f)
                {
                    dynamicCameraPitch = pitch;
                    dynamicPitchTarget = pitch;
                    dynamicPitchLocked = true;
                    pitchFollower.Seed(pitch);
                }
                dynamicFixedDistanceValue = FitStaticDistance(spreadX, spreadZ);
                dynamicFixedDistanceSeeded = true;
                Debug.Log($"[dancelab] FIXEDCAM lock spread={spreadX:F2}x{spreadZ:F2} " +
                          $"dist={dynamicFixedDistanceValue:F3} pitch={dynamicCameraPitch * Mathf.Rad2Deg:F2}");
            }

            if (!dynamicFixedDistanceSeeded)
            {
                // the opening solo has no spread yet, so the shot waits at the
                // fixed camera's own distance until the cast has assembled.
                dynamicFixedDistanceValue = FitStaticDistance(spreadX, spreadZ);
                dynamicCameraPitch = cameraPitchDegrees * Mathf.Deg2Rad;
            }

            var lockedDistance = dynamicFixedDistanceValue / Mathf.Max(0.35f, zoomFactor);
            // the focus is the lane centre, not the live spread's middle: a
            // dancer who walks far to one side must not drag the shot off the
            // other dancers. the lane centre is where the cast was lined up
            var laneCentre = LaneCentre();
            var focusTarget = laneCentre;
            if (driver.placementMode != RoutineDriver.PlacementMode.FixedLane)
            {
                focusTarget = new Vector3((rawMin.x + rawMax.x) * 0.5f, 0f, (rawMin.z + rawMax.z) * 0.5f);
            }
            // the border zoom solves its widening against the same focus the
            // shot will use, before the focus follower steps: the widening
            // target describes where the cast sits in the settled shot, not
            // where it happens to be mid-pan.
            dynamicCameraDistance = SolveBorderZoomDistance(lockedDistance, focusTarget, cameraFollowStep);
            focusFollower.Step(focusTarget, cameraFollowStep);
            var focus = new Vector3(focusFollower.Position.x, dynamicAimHeight, focusFollower.Position.z);
            var ray = new Vector3(0f, Mathf.Sin(dynamicCameraPitch), Mathf.Cos(dynamicCameraPitch));
            var position = focus + ray * dynamicCameraDistance;
            position = CapCameraTravel(position);
            labCamera.transform.position = position;
            var up = Mathf.Abs(dynamicCameraPitch) > 89.99f * Mathf.Deg2Rad ? Vector3.forward : Vector3.up;
            labCamera.transform.rotation = Quaternion.LookRotation(-ray, up);
            cameraFocus = new Vector3(focus.x, 0f, focus.z);
            RefreshRoomBounds();
            LogFraming(spreadX, spreadZ);
        }

        /// <summary>
        /// The distance that holds a cast of this spread inside the lens, with a
        /// margin so a step sideways does not ask the shot to widen again.
        /// </summary>
        private float FitStaticDistance(float spreadX, float spreadZ)
        {
            var aspect = labCamera.aspect;
            if (aspect <= 0.1f)
            {
                aspect = 16f / 9f;
            }
            var tanVertical = Mathf.Tan(dynamicFieldOfView * 0.5f * Mathf.Deg2Rad);
            var tanHorizontal = tanVertical * aspect;
            var needed = Mathf.Max(
                (spreadX * 0.5f + 0.8f) / tanHorizontal,
                (1.8f * 0.5f + 0.4f) / tanVertical);
            // the bias brings the shot closer to the cast; the buffer keeps
            // it from zooming out when the spread grows
            return Mathf.Max(2f, (needed + spreadZ * 0.75f + 0.5f) * dynamicFixedDistanceBias);
        }

        /// <summary>
        /// The border zoom-out: a floor on the locked shot's distance.
        ///
        /// the locked shot holds one solved distance for the whole song, so a
        /// cast that spreads wide late in the concert left its corners off
        /// frame. when the widest hip centre reaches the trigger share of the
        /// frame's half width, the shot widens by just the extra distance that
        /// brings her back to the safe share, and eases home when the cast
        /// closes up again.
        ///
        /// the widening is solved from the dancers' live positions alone, never
        /// from the camera's own current framing, so there is no feedback path
        /// and the shot cannot hunt the border. the follower carries the
        /// widening amount through a critically damped, speed- and
        /// acceleration-capped move that is the same in both directions, so the
        /// pull out and the pull back are each one deliberate move that never
        /// overshoots and snaps back.
        /// </summary>
        private float SolveBorderZoomDistance(float lockedDistance, Vector3 focus, float step)
        {
            if (!dynamicBorderZoom || !dynamicFixedDistanceSeeded)
            {
                return lockedDistance;
            }

            var places = new List<Vector3>();
            driver.CollectLivePlaces(places);

            var tanVertical = Mathf.Tan(dynamicFieldOfView * 0.5f * Mathf.Deg2Rad);
            var aspect = labCamera.aspect > 0.1f ? labCamera.aspect : 16f / 9f;
            var tanHorizontal = tanVertical * aspect;
            var sinPitch = Mathf.Sin(dynamicCameraPitch);
            var cosPitch = Mathf.Cos(dynamicCameraPitch);

            // the widest hip's share of the frame's half width at the LOCKED
            // distance, and the distance that brings that hip back to the safe
            // share. a dancer behind the lens at the locked distance is left
            // out: no distance frames her from the front, and chasing her would
            // drag the shot across the room.
            var widestFill = 0f;
            var solvedDistance = lockedDistance;
            foreach (var place in places)
            {
                var dx = place.x - focus.x;
                var dy = place.y - dynamicAimHeight;
                var dz = place.z - focus.z;
                var depth = lockedDistance - sinPitch * dy - cosPitch * dz;
                if (depth <= 0.5f)
                {
                    continue;
                }

                widestFill = Mathf.Max(widestFill, Mathf.Abs(dx) / (depth * tanHorizontal));
                solvedDistance = Mathf.Max(solvedDistance,
                    sinPitch * dy + cosPitch * dz + Mathf.Abs(dx) / (dynamicBorderSafeFill * tanHorizontal));
            }

            // the latch. the trigger is checked only while the shot sits at the
            // locked distance and the release only while it is widened, so the
            // two can never both be true in one frame, and the trigger share
            // always sits outside the safe share: after a release the fill is at
            // most the safe share, so the shot cannot re-widen until the cast has
            // genuinely spread out again.
            if (!dynamicBorderWidened && widestFill >= dynamicBorderTriggerFill)
            {
                dynamicBorderWidened = true;
            }
            else if (dynamicBorderWidened && solvedDistance <= lockedDistance)
            {
                // the cast has closed up far enough that the locked shot already
                // holds every hip inside the safe share. at this exact distance
                // both sides of the latch ask for the same shot, so the easing
                // home is continuous.
                dynamicBorderWidened = false;
            }

            var target = dynamicBorderWidened
                ? Mathf.Max(0f, solvedDistance - lockedDistance)
                : 0f;

            if (target <= 0f && !borderZoomFollower.Seeded)
            {
                // the shot has never widened and nothing is easing home
                return lockedDistance;
            }

            if (!borderZoomFollower.Seeded)
            {
                borderZoomFollower.Seed(0f);
            }

            borderZoomFollower.response = dynamicBorderZoomResponse;
            borderZoomFollower.maxSpeed = dynamicBorderZoomMaxSpeed;
            borderZoomFollower.maxAcceleration = dynamicBorderZoomMaxAccel;
            var widened = borderZoomFollower.Step(target, step);
            dynamicBorderDistance = Mathf.Max(0f, widened);
            return lockedDistance + dynamicBorderDistance;
        }

        /// <summary>Caps the composed camera move in world space.</summary>
        private Vector3 CapCameraTravel(Vector3 position)
        {
            if (!dynamicCameraWorldSeeded)
            {
                dynamicCameraWorldSeeded = true;
                dynamicCameraWorldVelocity = Vector3.zero;
            }
            else if (cameraFollowStep <= 0f)
            {
                dynamicCameraWorldPos = position;
                return dynamicCameraWorldPos;
            }
            else
            {
                var travel = (position - dynamicCameraWorldPos) / cameraFollowStep;
                var rateLimit = dynamicCameraWorldMaxAccel * cameraFollowStep;
                var delta = travel - dynamicCameraWorldVelocity;
                if (delta.magnitude > rateLimit && delta.magnitude > 0.000001f)
                {
                    travel = dynamicCameraWorldVelocity + delta.normalized * rateLimit;
                }
                if (travel.magnitude > dynamicCameraWorldMaxSpeed)
                {
                    travel = travel.normalized * dynamicCameraWorldMaxSpeed;
                }
                position = dynamicCameraWorldPos + travel * cameraFollowStep;
                dynamicCameraWorldVelocity = travel;
            }
            dynamicCameraWorldPos = position;
            return position;
        }

        /// <summary>Writes the framing measurements for the capture gate.</summary>
        private void LogFraming(float spreadX, float spreadZ)
        {
            if (Time.frameCount % 15 != 0)
            {
                return;
            }
            var bodyFraction = 0f;
            var fractions = new List<float>();
            var perDancer = new List<string>();
            var framed = 0;
            var offFrame = 0;
            foreach (var slot in driver.ensemble)
            {
                if (slot.member?.Instance == null || !slot.visible)
                {
                    continue;
                }
                framed++;
                slot.member.MeasureLiveBody(out var bodyMin, out var bodyMax);
                if (bodyMax == bodyMin)
                {
                    continue;
                }
                var mid = (bodyMin + bodyMax) * 0.5f;
                var top = labCamera.WorldToViewportPoint(new Vector3(mid.x, bodyMax.y, mid.z));
                var bottom = labCamera.WorldToViewportPoint(new Vector3(mid.x, bodyMin.y, mid.z));
                var sideA = labCamera.WorldToViewportPoint(new Vector3(bodyMin.x, mid.y, mid.z));
                var sideB = labCamera.WorldToViewportPoint(new Vector3(bodyMax.x, mid.y, mid.z));
                var centre = labCamera.WorldToViewportPoint(mid);
                var fraction = Mathf.Abs(top.y - bottom.y);
                fractions.Add(fraction);
                bodyFraction = Mathf.Max(bodyFraction, fraction);
                var inside = centre.z > 0f && Mathf.Max(top.y, bottom.y) <= 1f &&
                             Mathf.Min(top.y, bottom.y) >= 0f &&
                             Mathf.Min(sideA.x, sideB.x) >= -1f && Mathf.Max(sideA.x, sideB.x) <= 1f;
                if (!inside)
                {
                    offFrame++;
                }
                perDancer.Add($"vp=({centre.x:F2},{centre.y:F2}) h={fraction:F3} {(inside ? "in" : "OUT")}");
            }
            fractions.Sort();
            var median = fractions.Count > 0 ? fractions[fractions.Count / 2] : 0f;
            Debug.Log("[dancelab] DANCER " + string.Join(" ", perDancer));
            Debug.Log($"[dancelab] CONTAIN framed={framed} offFrame={offFrame}");
            var euler = labCamera.transform.rotation.eulerAngles;
            Debug.Log($"[dancelab] DYNCAM x={cameraFocus.x:F3} z={cameraFocus.z:F3} dist={dynamicCameraDistance:F3} " +
                      $"body={bodyFraction:F3} median={median:F3} pitch={dynamicCameraPitch * Mathf.Rad2Deg:F2} " +
                      $"yaw={euler.y:F2} roll={euler.z:F2} spread={spreadX:F3}x{spreadZ:F3} " +
                      $"locked={dynamicFixedDistanceSeeded} widen={dynamicBorderDistance:F2} n={fractions.Count}");
        }

        /// <summary>The dynamic framing: the five dancers' bounding box every frame, the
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
                dynamicCameraWorldSeeded = false;
                dynamicCameraWorldVelocity = Vector3.zero;
                borderZoomFollower.Reset();
                dynamicBorderWidened = false;
                dynamicBorderDistance = 0f;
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
            focusFollower.maxSpeedMagnitude = dynamicFollowMaxSpeed;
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

            if (dynamicFixedDistance)
            {
                AimFixedDistanceFollow(rawMin, rawMax);
                return;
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

            // the angle the camera is actually holding this frame, before
            // any solver or follower touches it. the pitch follower is
            // seeded from this, so it eases from the angle the camera
            // really has rather than from the angle a solver had already
            // overwritten.
            var heldPitch = dynamicCameraPitch;

            if (!dynamicPitchLocked)
            {
                // the pitch is chosen once, so the locked angle stays locked for
                // the whole concert. it is the angle that puts the camera at
                // the room's standing height over the distance the framing
                // needs.
                //
                // the distance depends on the pitch and the pitch depends on
                // the distance, so it is solved by substitution: the height the
                // camera rises above its aim point divided by the distance it
                // sits back is the tangent of the pitch, and the distance that
                // makes a body fill the target fraction of the frame depends
                // on the cosine of that pitch.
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
                // spread the cast actually has, and it stays fixed for the
                // whole concert so the horizon does not move.
                //
                // the concert opens with one performer on the stage and the
                // rest walk on, so the angle cannot be solved on the first
                // frame: the cast has no spread yet and the solver would pick
                // the steepest angle for a solo shot. the angle is solved once
                // the cast has assembled, and it is held from then on.
                var solvedSpreadPitch = SolveSpreadPitch(bodyHeight, tanVertical0, rise);
                if (solvedSpreadPitch > 0f)
                {
                    pitch = solvedSpreadPitch;
                }

                dynamicCameraPitch = pitch;

            }

            if (!dynamicPitchLocked)
            {
                // the concert opens with a couple of performers and the rest
                // walk on, so the angle cannot be settled on the first frame:
                // the cast has no spread yet and the solver would pick the
                // steepest angle for a solo shot.
                //
                // the angle is settled once the cast has spread out, and it
                // is held from then on, which is what keeps the horizon from
                // moving. the spread the solver reads is the widest the cast
                // has reached so far, because the concert's widest formation
                // is the one the shot has to be able to hold.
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

                    if (spreadX >= dynamicPitchLockSpread || spreadZ >= dynamicPitchLockSpread)
                    {
                        var spreadTanVertical = Mathf.Tan(dynamicFieldOfView * 0.5f * Mathf.Deg2Rad);
                        var spreadRise = Mathf.Max(0f, cameraHeight - dynamicAimHeight);
                        var solved = SolveSpreadPitch(bodyHeight, spreadTanVertical, spreadRise);
                        if (solved > 0f)
                        {
                            // the angle is settled once and then HELD, so the
                            // horizon does not move. the lock used to snap the
                            // angle from 37.6 degrees to 8 degrees in a single
                            // frame when the cast spread, and a camera that
                            // rotates 30 degrees in one frame is a cut no
                            // amount of dolly damping can hide: the whole
                            // picture swings and the tracked floor moves 18
                            // pixels in that frame.
                            //
                            // so the angle eases into its locked value through
                            // the same second-order follower the dolly uses.
                            // the yaw and roll stay locked at zero, and the
                            // angle still ends up exactly where the solver
                            // put it.
                            dynamicPitchTarget = solved;
                            pitchFollower.Seed(heldPitch);
                            dynamicPitchLocked = true;
                        }
                    }
                }
            }

            // the locked angle is eased into by the pitch follower, so the
            // camera's rotation is as continuous as its dolly. the follower's
            // speed and acceleration caps bound the swing.
            if (dynamicPitchLocked)
            {
                pitchFollower.response = dynamicPitchResponse;
                pitchFollower.maxSpeed = dynamicPitchMaxSpeed;
                pitchFollower.maxAcceleration = dynamicPitchMaxAcceleration;
                dynamicCameraPitch = pitchFollower.Step(dynamicPitchTarget, cameraFollowStep);
            }

            if (cameraPitchOverridden)
            {
                // the wheel owns the angle once it has been used, so the
                // dynamic view can move from the front to the top view too.
                dynamicPitchTarget = cameraPitchDegrees * Mathf.Deg2Rad;
                dynamicCameraPitch = dynamicPitchTarget;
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
                distance = Mathf.Max(fit / Mathf.Max(0.35f, zoomFactor),
                    Mathf.Min(bodyDrivenDistance, smallestBodyDistance) / Mathf.Max(0.35f, zoomFactor));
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
            var containmentFloor = Mathf.Max(
                rawFit / Mathf.Max(0.35f, zoomFactor),
                readableDistance / Mathf.Max(0.35f, zoomFactor),
                dynamicClearanceFloor);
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
                    var floorDelta = containmentFloor - dynamicCeilingFloor;
                    var floorRate = cameraFollowStep > 0f ? floorDelta / cameraFollowStep : 0f;
                    // the floor may not outrun the camera's own speed limit. a
                    // floor that moves faster than the lens can is what made
                    // the composed camera exceed its cap, because the floor
                    // overrides the dolly outright.
                    var floorLimit = Mathf.Min(dynamicCeilingMaxSpeed, dynamicCameraWorldMaxSpeed);
                    var floorStep = cameraFollowStep * Mathf.Min(
                        Mathf.Abs(floorRate), floorLimit);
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

            // THE CAMERA'S OWN MOVE IS CAPPED IN WORLD SPACE.
            //
            // every follower below has a speed cap, but the camera's position
            // is not the sum of those followers: the containment floor can
            // override the dolly, and the focus and the dolly can both move
            // at once. the composed move reached 2.14 m/s on 1004, which is
            // what read as a fast pan and a jittery zoom when a performer
            // stepped out of frame.
            //
            // so the composed position is the one that is capped. the camera
            // may not travel further than the limit in one step, and the
            // limit on how fast that travel may grow keeps the move from
            // arriving at the cap in a single frame.
            if (dynamicCameraWorldSeeded)
            {
                if (cameraFollowStep > 0f)
                {
                    var move = position - dynamicCameraWorldPos;
                    var travel = move / cameraFollowStep;

                    // the speed may only grow by the acceleration limit, so a
                    // change of direction cannot turn into a jolt
                    var rateLimit = dynamicCameraWorldMaxAccel * cameraFollowStep;
                    var travelDelta = travel - dynamicCameraWorldVelocity;
                    if (travelDelta.magnitude > rateLimit && travelDelta.magnitude > 0.000001f)
                    {
                        travel = dynamicCameraWorldVelocity + travelDelta.normalized * rateLimit;
                    }

                    // the speed cap is applied LAST, because the acceleration
                    // clamp adds to the held velocity and can push the speed
                    // back over the limit on a change of direction
                    if (travel.magnitude > dynamicCameraWorldMaxSpeed)
                    {
                        travel = travel.normalized * dynamicCameraWorldMaxSpeed;
                    }

                    position = dynamicCameraWorldPos + travel * cameraFollowStep;
                    dynamicCameraWorldVelocity = travel;
                }
                else
                {
                    // a frame that does not advance the song must not move the
                    // camera. the capture asks for the framing twice per frame,
                    // and rewriting the unclamped solver position on the second
                    // ask bypassed the speed cap and moved the anchor with it
                    position = dynamicCameraWorldPos;
                }
            }
            else
            {
                dynamicCameraWorldSeeded = true;
                dynamicCameraWorldVelocity = Vector3.zero;
            }

            dynamicCameraWorldPos = position;

            labCamera.transform.position = position;
            var cameraUp = Mathf.Abs(dynamicCameraPitch) > 89.99f * Mathf.Deg2Rad
                ? Vector3.forward
                : Vector3.up;
            labCamera.transform.rotation = Quaternion.LookRotation(-ray, cameraUp);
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
                          $"camPX={labCamera.transform.position.x:F3} camPY={labCamera.transform.position.y:F3} camPZ={labCamera.transform.position.z:F3} " +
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
                    // the check is against the body that is actually rendered,
                    // so an outstretched arm counts as being outside the
                    // picture rather than being excused by the core rule.
                    slot.member.MeasureLiveBody(out var bodyMin, out var bodyMax);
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
                //
                // the AIM and the width rule use that core, but the box the
                // fit has to hold inside the frame is the body that is
                // actually rendered. a core box that reaches the edge of the
                // picture leaves an outstretched arm outside it, so the
                // rendered body is what the constraint is solved against.
                slot.member.MeasureLiveBody(out var bodyMin, out var bodyMax);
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

        // the camera's own composed move, held so the world-space speed cap
        // can measure one frame against the last
        private Vector3 dynamicCameraWorldPos;
        private Vector3 dynamicCameraWorldVelocity;
        private bool dynamicCameraWorldSeeded;

        private readonly List<Vector3> predictedMins = new List<Vector3>();
        private readonly List<Vector3> predictedMaxs = new List<Vector3>();
        private readonly List<Vector3> predictedCentres = new List<Vector3>();

        private Vector3 min;
        private Vector3 max;
        private float dynamicClearanceFloor;
        private bool dynamicClearanceSeeded;
        private float dynamicCameraDistance;
        private float dynamicCameraPitch;

        // the fixed-distance follow keeps one distance for the whole song.
        private static bool dynamicFixedDistance =
            EnvFloat("DANCE_DYNAMIC_ZOOM", 0f) < 0.5f;
        private bool dynamicFixedDistanceSeeded;
        private float dynamicFixedDistanceValue;

        /// <summary>How tightly the locked shot frames the assembled cast.</summary>
        private static float dynamicFixedDistanceBias =
            EnvFloat("DANCE_FIXED_DISTANCE_BIAS", 0.82f);

        // the border zoom-out: when a dancer's hip centre reaches a share of
        // the frame's half width, the shot widens slowly to bring her back in.
        // the locked shot holds one solved distance for the whole song, so a
        // cast that spreads wide late in the concert left its corners off frame.
        //
        // anti-seesaw design, four parts:
        //
        // 1. the widening amount is solved from the dancers' LIVE positions
        //    alone (the extra distance that brings the widest hip back to the
        //    safe share), never from the camera's own current framing. there
        //    is no feedback from the camera back into the target, so the shot
        //    cannot hunt the border: widen, re-measure, narrow, re-widen.
        //
        // 2. the follower carries the widening AMOUNT on top of the locked
        //    distance, never an absolute distance, so the zoom wheel's feel is
        //    unchanged and the release target is continuous in both
        //    directions.
        //
        // 3. the latch: the trigger is checked only while the shot sits at the
        //    locked distance and the release only while it is widened, so the
        //    two can never both be true in one frame. the release happens
        //    exactly when the solved distance falls back to the locked
        //    distance - equivalently, when the widest hip is back inside the
        //    safe share at the locked distance - so at that instant both sides
        //    of the latch ask for the SAME distance and the shot eases home
        //    instead of snapping. the trigger share always sits outside the
        //    safe share, so after a release the shot cannot re-widen until the
        //    cast has genuinely spread out again.
        //
        // 4. the follower is critically damped with a slow response and speed
        //    and acceleration caps that are the same in both directions, so
        //    the pull out and the pull back are each one deliberate move that
        //    never overshoots and snaps back the other way.
        private static bool dynamicBorderZoom =
            EnvFloat("DANCE_CAM_BORDER_ZOOM", 1f) >= 0.5f;

        /// <summary>
        /// The share of the half width a hip may reach before the shot widens.
        /// swept against song 1081's wide late cast: 0.85 holds the widest hip
        /// essentially at the border during the fastest walk-out (peak 1.01 of
        /// the half width) where 0.875 let it reach 1.05, and it sits inside
        /// the 85-90 percent band the shot is meant to hold.
        /// </summary>
        private static float dynamicBorderTriggerFill =
            EnvFloat("DANCE_CAM_BORDER_TRIGGER", 0.85f);

        /// <summary>The share of the half width the widened shot brings a hip back to.</summary>
        private static float dynamicBorderSafeFill =
            EnvFloat("DANCE_CAM_BORDER_SAFE", 0.72f);

        /// <summary>
        /// The spring frequency of the widened shot. low on purpose: the pull
        /// back is a slow deliberate move, and a stiff spring would snap to
        /// the new distance and read as a zoom lurch. critically damped, so
        /// it never overshoots and snaps back the other way.
        /// </summary>
        private static float dynamicBorderZoomResponse =
            EnvFloat("DANCE_CAM_BORDER_RESPONSE", 0.9f);

        /// <summary>The fastest the widened shot may move, in metres per second.</summary>
        private static float dynamicBorderZoomMaxSpeed =
            EnvFloat("DANCE_CAM_BORDER_MAX_SPEED", 1f);

        /// <summary>The largest acceleration the widened shot may apply.</summary>
        private static float dynamicBorderZoomMaxAccel =
            EnvFloat("DANCE_CAM_BORDER_MAX_ACCEL", 0.8f);

        // the widened shot's state
        private bool dynamicBorderWidened;
        private float dynamicBorderDistance;
        private readonly CameraFollower borderZoomFollower = new CameraFollower();

        // the locked angle is settled once the cast has assembled, and it
        // holds for the rest of the concert
        private bool dynamicPitchLocked;
        private float dynamicPitchTarget;
        private readonly CameraFollower pitchFollower = new CameraFollower();
        private bool dynamicCameraSeeded;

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
        /// a value of 0.85 puts each corner dancer's centre at 85 percent of
        /// the way from the frame's middle to its edge, which leaves 15
        /// percent of the half width as margin past each of them. that
        /// margin has to cover the dancer's own width as well as the empty
        /// space, because a dancer's centre is not her edge.
        /// </summary>
        private static float dynamicCastSpanFill = EnvFloat("DANCE_CAM_SPAN_FILL", 0.80f);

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

        /// <summary>
        /// The fastest the camera may travel through the world, in metres per
        /// second. this bounds the camera's COMPOSED move, which is not the
        /// same as any one follower's move: the focus and the dolly can both
        /// be moving, and the containment floor can override the dolly
        /// outright. the measured build reached 2.14 m/s that way, and that
        /// is the fast pan and jittery zoom when a performer steps out.
        /// </summary>
        private static float dynamicCameraWorldMaxSpeed =
            EnvFloat("DANCE_CAM_WORLD_MAX_SPEED", 1.2f);

        /// <summary>
        /// The fastest the camera's speed may grow, in metres per second
        /// squared. without it the camera can arrive at its speed cap in a
        /// single frame, which reads as a jolt rather than a move.
        /// </summary>
        private static float dynamicCameraWorldMaxAccel =
            EnvFloat("DANCE_CAM_WORLD_MAX_ACCEL", 3f);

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
        /// the cast mode the ui toggle chose, so loading the next routine keeps
        /// it instead of falling back to the env or default selection
        /// </summary>
        private RoutineDriver.PlacementMode? userPlacementMode;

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
        /// Draws a simple wire room so the dance-room bounds are visible in 3D:
        /// a floor quad plus four low walls, resized whenever the window or the
        /// camera framing changes the room.
        /// </summary>
        private readonly List<GameObject> roomOverlay = new List<GameObject>();

        private void UpdateRoomOverlay()
        {
            if (driver == null)
            {
                return;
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
            var floor = Part(PrimitiveType.Plane, new Vector3(cx, 0.03f, cz),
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

            var staticDistance = System.Environment.GetEnvironmentVariable("DANCE_CAM_STATIC_DISTANCE");
            if (!string.IsNullOrEmpty(staticDistance) &&
                float.TryParse(staticDistance, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var staticDistanceValue))
            {
                staticCameraDistance = Mathf.Clamp(staticDistanceValue, 2f, 40f);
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

            // a manual ui toggle wins over the env/default selection, so the
            // cast mode the viewer chose survives loading the next routine
            var placement = System.Environment.GetEnvironmentVariable("DANCE_PLACEMENT");
            if (userPlacementMode.HasValue)
            {
                driver.placementMode = userPlacementMode.Value;
            }
            else if (!string.IsNullOrEmpty(placement))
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
                // a concert built straight from the install is a practice
                // rehearsal, so the dancers hold the room's lane line and keep
                // their own walk on top of it. the authored placement is not
                // what a learner copies from, and it lets the dancers leave
                // the room's floor.
                driver.placementMode = RoutineDriver.PlacementMode.FixedLane;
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

            // the concert's opening arrangement is put at the room's own centre,
            // so the cast starts in the middle of the room and then performs
            // its formation inside it. the shift comes from the arrangement the
            // concert authored, so no concert needs its own number.
            driver.ComputeRoomCentringOffset();

            // DANCE_CAM selects the framing: static holds a fixed frontal view,
            // lockpan pans with the cast, concert films the stage as recorded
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
                else if (lowered == "dynamic")
                {
                    cameraMode = CameraMode.Dynamic;
                }
                else if (lowered == "static")
                {
                    cameraMode = CameraMode.Static;
                }
                else
                {
                    cameraMode = CameraMode.Dynamic;
                }
            }

            Debug.Log($"[dancelab] startup style={driver.style} mirror={driver.mirror} " +
                      $"routine={driver.routine.id} start={start} " +
                      $"placement={driver.placementMode} cam={cameraMode}");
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
            labCamera.transform.LookAt(focus);
            cameraFocus = new Vector3(focus.x, 0f, focus.z);
        }

        private int lastScreenWidth = -1;
        private int lastScreenHeight = -1;

        private void OnDestroy()
        {
            PositioningDebugLog.Close();
        }

        private void Update()
        {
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
                Screen.fullScreenMode = Screen.fullScreenMode == FullScreenMode.Windowed
                    ? FullScreenMode.ExclusiveFullScreen
                    : FullScreenMode.Windowed;
            }
            if (Input.GetKeyDown(KeyCode.H))
            {
                driver.style = driver.style == RoutineDriver.PlayStyle.Official
                    ? RoutineDriver.PlayStyle.Humanized
                    : RoutineDriver.PlayStyle.Official;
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
                musicPlayer.SetPlaybackRate(driver.rate);
                musicPlayer.SetPaused(driver.paused);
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
                              $"seeks={musicPlayer.SeekCount} " +
                              $"drift={musicPlayer.DriftAgainst(driver.RoutineTime):F3} " +
                              $"aligned={musicPlayer.AlignedWith(driver.RoutineTime)}");
                }
            }
            var wheel = Input.GetAxis("Mouse ScrollWheel");
            if (Mathf.Abs(wheel) > 0.0001f)
            {
                if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                {
                    zoomFactor = Mathf.Clamp(zoomFactor + wheel * 0.35f, 0.35f, 3f);
                }
                else
                {
                    if (!cameraPitchOverridden)
                    {
                        cameraPitchDegrees = labCamera != null
                            ? Mathf.Asin(Mathf.Clamp(-labCamera.transform.forward.y, -1f, 1f)) * Mathf.Rad2Deg
                            : 0f;
                        cameraPitchOverridden = true;
                    }
                    cameraPitchDegrees = Mathf.Clamp(
                        cameraPitchDegrees + wheel * cameraPitchScrollDegrees, 0f, 90f);
                }
            }
            if (Input.GetKeyDown(KeyCode.R))
            {
                driver.Seek(0.0);
            }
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
                labCamera.transform.LookAt(floorTarget);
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

            // the concert's own camera track drives the view, so the camera's
            // travel stays camera travel instead of showing up as the dancers
            // sliding across the room
            if (cameraMode == CameraMode.Concert && ApplyAuthoredCamera())
            {
                return;
            }

            // the dynamic view follows the group, so a formation change reads
            // as the camera pulling back rather than a jump cut
            if (cameraMode == CameraMode.Dynamic)
            {
                AimCameraDynamically();
            }
            // the lined-up view is framed on the line plus each dancer's own
            // walk, so it has to be re-aimed as the walk happens. it stays a
            // fixed frontal view: the framing grows to hold everyone, it does
            // not pan after anyone
            else if (driver.placementMode == RoutineDriver.PlacementMode.AuthoredTrack ||
                driver.placementMode == RoutineDriver.PlacementMode.FixedLane ||
                cameraMode == CameraMode.LockPan ||
                cameraMode == CameraMode.Static)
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

        private void OnGUI()
        {
            // headless captures set DANCE_HIDE_GUI so the transport panel does not land in the frames
            if (System.Environment.GetEnvironmentVariable("DANCE_HIDE_GUI") == "1")
            {
                return;
            }

            if (transportFont == null)
            {
                transportFont = new GUIStyle(GUI.skin.box)
                {
                    fontSize = 16,
                    alignment = TextAnchor.UpperLeft,
                    wordWrap = false,
                    normal = { textColor = Color.white },
                };
                if (GUI.skin.font != null)
                {
                    transportFont.font = GUI.skin.font;
                }
            }

            float w = Mathf.Min(Screen.width - 20f, 560f);
            float h = 128f;
            var box = new Rect(10, 10, w, h);
            GUI.Box(box, GUIContent.none, transportFont);

            var t = driver != null ? driver.RoutineTime : 0f;
            var dur = driver != null ? Mathf.Max(driver.Duration, 0.001f) : 1f;

            // play / pause
            var ppLabel = driver != null && driver.paused ? "▶ play" : "⏸ pause";
            if (GUI.Button(new Rect(box.x + 10, box.y + 10, 90, 28), ppLabel))
                TogglePause();

            // tempo
            var tempo = driver != null ? driver.rate : 1f;
            GUI.Label(new Rect(box.x + 110, box.y + 12, 40, 24), $"{tempo:0.00}x");
            var nt = GUI.HorizontalSlider(new Rect(box.x + 155, box.y + 18, w - 170, 16), tempo, 0.25f, 2f);
            if (Mathf.Abs(nt - tempo) > 1e-4f && driver != null) driver.rate = nt;

            // scrub
            GUI.Label(new Rect(box.x + 10, box.y + 44, 90, 24), $"{t:0.00}/{dur:0.00}s");
            var ns = GUI.HorizontalSlider(new Rect(box.x + 105, box.y + 50, w - 120, 16), (float)t, 0f, dur);
            if (Mathf.Abs(ns - (float)t) > 1e-4f && driver != null) driver.Seek(ns);

            var staticCamera = GUI.Toggle(
                new Rect(box.x + 10, box.y + 82, 150, 28),
                cameraMode == CameraMode.Static,
                "static camera");
            if (staticCamera != (cameraMode == CameraMode.Static))
            {
                cameraMode = staticCamera ? CameraMode.Static : CameraMode.Dynamic;
                if (staticCamera)
                {
                    AimCameraAtCast();
                }
                else
                {
                    ResetDynamicCameraFollowers();
                }
            }

            // cast mode: static lines the cast up and holds them in place except
            // for jumps and the clip's own small stance motion, dynamic lets the
            // choreography move them around the room
            var isStaticCast = driver != null &&
                driver.placementMode == RoutineDriver.PlacementMode.FixedLane;
            var wantStatic = GUI.Toggle(
                new Rect(box.x + 170, box.y + 82, 90, 28),
                isStaticCast,
                "static");
            if (wantStatic != isStaticCast && wantStatic)
            {
                SetPlacementMode(RoutineDriver.PlacementMode.FixedLane);
            }
            var wantDynamic = GUI.Toggle(
                new Rect(box.x + 265, box.y + 82, 100, 28),
                !isStaticCast,
                "dynamic");
            if (wantDynamic != !isStaticCast && wantDynamic)
            {
                SetPlacementMode(RoutineDriver.PlacementMode.AuthoredTrack);
            }
        }

        /// <summary>
        /// switches the cast between the lined-up static view and the
        /// choreography's dynamic staging, and re-anchors the room on the new
        /// arrangement the same way startup does when it picks a placement mode
        /// </summary>
        private void SetPlacementMode(RoutineDriver.PlacementMode mode)
        {
            if (driver == null || driver.placementMode == mode)
            {
                return;
            }
            userPlacementMode = mode;
            driver.placementMode = mode;
            roomAnchored = false;
            roomPoseBaseline = driver.PoseCount;
            driver.ComputeRoomCentringOffset();
            Debug.Log($"[dancelab] placement -> {mode}");
        }

        private void ResetDynamicCameraFollowers()
        {
            cameraFollowSongTime = driver != null ? driver.RoutineTime : 0.0;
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
            dynamicCameraWorldSeeded = false;
            dynamicCameraWorldVelocity = Vector3.zero;
            dynamicFixedDistanceSeeded = false;
            dynamicFixedDistanceValue = 0f;
            borderZoomFollower.Reset();
            dynamicBorderWidened = false;
            dynamicBorderDistance = 0f;
        }

        private void TogglePause()
        {
            if (driver == null) return;
            driver.paused = !driver.paused;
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
