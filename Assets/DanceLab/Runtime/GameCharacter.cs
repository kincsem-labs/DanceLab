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
        /// Previous frame's raw sampled root, before any repair correction was
        /// put back on it. the snap check reads this, because a corrected
        /// position carries the previous correction and would read the repair
        /// itself as a fresh jump.
        /// </summary>
        public Vector3 PrevRawRootWorldPos { get; set; }

        /// <summary>Whether a previous raw root position has been recorded.</summary>
        public bool HasPrevRawRootPos { get; set; }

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
            PrevRawRootWorldPos = Vector3.zero;
            RootCorrection = Vector3.zero;
            offStage = false;
            ClearStance();
        }

        /// <summary>
        /// Planted foot heights for each side, learned from the current clip.
        /// Separate references let one raised foot remain ordinary footwork
        /// while a jump raises both feet together.
        /// </summary>
        private float stanceLeftFootY = float.NaN;
        private float stanceRightFootY = float.NaN;
        private bool airtimeLatched;
        private int groundedFrames;

        private static float JumpClearanceThreshold
        {
            get
            {
                var raw = Environment.GetEnvironmentVariable("DANCE_JUMP_CLEARANCE");
                float value;
                if (!float.TryParse(raw, out value) || value <= 0f)
                {
                    return 0.10f;
                }

                return value;
            }
        }

        private static float JumpExitClearance
        {
            get
            {
                var raw = Environment.GetEnvironmentVariable("DANCE_JUMP_EXIT_CLEARANCE");
                float value;
                if (!float.TryParse(raw, out value) || value < 0f)
                {
                    return 0.03f;
                }

                return value;
            }
        }

        private static int JumpLandingFrames
        {
            get
            {
                var raw = Environment.GetEnvironmentVariable("DANCE_JUMP_LANDING_FRAMES");
                int value;
                if (!int.TryParse(raw, out value) || value < 1)
                {
                    return 2;
                }

                return value;
            }
        }

        /// <summary>Forgets the learned stance, so a new clip starts its own.</summary>
        public void ClearStance()
        {
            stanceLeftFootY = float.NaN;
            stanceRightFootY = float.NaN;
            airtimeLatched = false;
            groundedFrames = 0;
        }

        /// <summary>
        /// Finds the planted foot heights by sampling the whole clip before it is
        /// played. Learning this from live frames would mistake a clip that
        /// opens in midair for a new floor level.
        /// </summary>
        public void PrepareStance(AnimationClip clip)
        {
            if (clip == null || Instance == null || clip.length <= 0f)
            {
                return;
            }

            var pose = CaptureLocalPose(Instance.transform);
            var sampleCount = Mathf.Max(2, Mathf.CeilToInt(clip.length * clip.frameRate) + 1);
            var leftSamples = new List<float>(sampleCount);
            var rightSamples = new List<float>(sampleCount);
            try
            {
                for (var i = 0; i < sampleCount; i++)
                {
                    var time = clip.length * i / (sampleCount - 1);
                    clip.SampleAnimation(Instance, time);
                    var left = LocalFootY(true);
                    var right = LocalFootY(false);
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

            stanceLeftFootY = PlantedBaseline(leftSamples);
            stanceRightFootY = PlantedBaseline(rightSamples);
            airtimeLatched = false;
            groundedFrames = 0;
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

        /// <summary>
        /// Finds the planted foot height from the low end of the clip's contact
        /// distribution. The lowest sustained contact is the floor reference,
        /// while a foot that spends most of the clip raised is not mistaken for
        /// the stance. Short crouches and transient samples do not dominate the
        /// selected percentile.
        /// </summary>
        private static float PlantedBaseline(List<float> samples)
        {
            if (samples == null || samples.Count == 0)
            {
                return float.NaN;
            }

            var percentile = 0.05f;
            var rawPercentile = Environment.GetEnvironmentVariable("DANCE_STANCE_PERCENTILE");
            float configuredPercentile;
            if (float.TryParse(rawPercentile, out configuredPercentile) &&
                configuredPercentile > 0f && configuredPercentile < 1f)
            {
                percentile = configuredPercentile;
            }

            var clusterRadius = 0.015f;
            var rawRadius = Environment.GetEnvironmentVariable("DANCE_STANCE_CLUSTER");
            float configuredRadius;
            if (float.TryParse(rawRadius, out configuredRadius) && configuredRadius > 0f)
            {
                clusterRadius = configuredRadius;
            }

            var sorted = new List<float>(samples);
            sorted.Sort();
            var percentileIndex = Mathf.Clamp(
                Mathf.FloorToInt(percentile * (sorted.Count - 1)),
                0,
                sorted.Count - 1);
            var candidate = sorted[percentileIndex];
            var total = 0f;
            var sampleCount = 0;
            foreach (var sample in samples)
            {
                if (Mathf.Abs(sample - candidate) <= clusterRadius)
                {
                    total += sample;
                    sampleCount++;
                }
            }

            return sampleCount > 0 ? total / sampleCount : candidate;
        }

        /// <summary>
        /// True while an authored two-foot jump is in progress. The event stays
        /// latched until either foot establishes contact with its planted
        /// stance, so the landing is not clipped by the entry threshold.
        /// </summary>
        public bool IsAirborne
        {
            get { return airtimeLatched; }
        }

        /// <summary>
        /// The clip-switch blend window: the root jump at a seam is the blend,
        /// not locomotion to repair, and the outgoing pose is carried into the
        /// incoming one across the window.
        /// </summary>
        public const float SeamBlendSeconds = 0.5f;

        /// <summary>Song time after which the seam window is closed.</summary>
        private double seamHoldUntilTime;

        /// <summary>The outgoing clip's sampled rotations during the blend.</summary>
        private readonly Dictionary<string, Quaternion> seamOutgoingRotations =
            new Dictionary<string, Quaternion>();

        /// <summary>The incoming clip's sampled rotations during the blend.</summary>
        private readonly Dictionary<string, Quaternion> seamIncomingRotations =
            new Dictionary<string, Quaternion>();

        /// <summary>The incoming clip's sampled local positions during the blend.</summary>
        private readonly Dictionary<string, Vector3> seamIncomingPositions =
            new Dictionary<string, Vector3>();

        /// <summary>
        /// Starts the practice-room clip-switch blend window.
        /// </summary>
        public void HoldRootAcrossSeam(double routineTime)
        {
            seamHoldUntilTime = routineTime + SeamBlendSeconds;
        }

        /// <summary>
        /// Cancels a seam blend that belongs to a discontinuous seek.
        /// </summary>
        public void CancelSeamBlend()
        {
            seamHoldUntilTime = 0.0;
        }

        /// <summary>True while a clip-switch blend is still running.</summary>
        public bool InSeamBlend(double routineTime)
        {
            return routineTime < seamHoldUntilTime;
        }

        /// <summary>
        /// Crossfades the live incoming pose from the outgoing clip across the
        /// half-second practice-room seam window, so a clip that opens facing
        /// the other way turns into it instead of snapping. The outgoing clip is
        /// sampled at its own current time on every frame of the window, so it
        /// keeps moving instead of being frozen at the switch, and the incoming
        /// clip's own positions are kept so the blend never has to snap back.
        /// </summary>
        public void ApplySeamBlend(AnimationClip outgoing, float outgoingTime, bool outgoingLoop, float weight)
        {
            if (Instance == null || outgoing == null)
            {
                return;
            }

            seamIncomingRotations.Clear();
            seamIncomingPositions.Clear();
            CapturePose(seamIncomingRotations, seamIncomingPositions);

            outgoing.SampleAnimation(Instance, ClipSampleTime(outgoing, outgoingTime, outgoingLoop));
            seamOutgoingRotations.Clear();
            CaptureRotations(seamOutgoingRotations);

            foreach (var entry in OrderedNodes)
            {
                var node = entry.Value;
                if (node == null)
                {
                    continue;
                }

                if (seamOutgoingRotations.TryGetValue(entry.Key, out var outgoingRotation) &&
                    seamIncomingRotations.TryGetValue(entry.Key, out var incomingRotation))
                {
                    node.localRotation = Quaternion.Slerp(outgoingRotation, incomingRotation, weight);
                }

                if (seamIncomingPositions.TryGetValue(entry.Key, out var incomingPosition))
                {
                    node.localPosition = incomingPosition;
                }
            }
        }

        /// <summary>
        /// Captures the live pose of every bound node.
        /// </summary>
        private void CapturePose(Dictionary<string, Quaternion> rotations,
            Dictionary<string, Vector3> positions)
        {
            rotations.Clear();
            positions.Clear();
            foreach (var entry in OrderedNodes)
            {
                var node = entry.Value;
                if (node == null)
                {
                    continue;
                }

                rotations[entry.Key] = node.localRotation;
                positions[entry.Key] = node.localPosition;
            }
        }

        /// <summary>
        /// Captures the live rotation of every bound node.
        /// </summary>
        private void CaptureRotations(Dictionary<string, Quaternion> rotations)
        {
            rotations.Clear();
            foreach (var entry in OrderedNodes)
            {
                var node = entry.Value;
                if (node != null)
                {
                    rotations[entry.Key] = node.localRotation;
                }
            }
        }

        /// <summary>Clamps a clip time to the clip's own length.</summary>
        private static float ClipSampleTime(AnimationClip clip, float clipTime, bool loop)
        {
            var t = Mathf.Max(0f, clipTime);
            return loop ? Mathf.Repeat(t, clip.length) : Mathf.Clamp(t, 0f, clip.length);
        }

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
        /// True while the clip's own root track carries this dancer past the
        /// practice room's edge, so she has left the stage and is hidden.
        /// </summary>
        public bool offStage;

        /// <summary>
        /// True when the motion clip's own root track places this dancer, so her
        /// travel is the concert's staging and must not be taken back.
        /// </summary>
        public bool keepClipTravel;

        /// <summary>
        /// True in the lined-up practice mode: horizontal root travel is taken
        /// back, while the clip's own small stance motion and jump arc remain.
        /// This is global for every concert and every motion type.
        /// </summary>
        public bool holdStaticPosition;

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

        /// <summary>Re-anchors the static root when the practice mode changes.</summary>
        public void ResetRootAnchor()
        {
            planted = false;
        }

        /// <summary>
        /// Re-syncs the frozen anchor to the root's current value, so a later
        /// CancelRootOffset keeps the travel made since the last sync instead
        /// of dragging the dancer back to an older mark.
        /// </summary>
        public void RefreshPlantedAnchor()
        {
            if (BindRoot == null)
            {
                return;
            }

            plantedAnchor = BindRoot.localPosition;
            planted = true;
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

            // static mode takes back only horizontal locomotion. the clip's
            // vertical arc stays on the root so a jump still leaves the floor
            if (holdStaticPosition)
            {
                if (!planted)
                {
                    plantedAnchor = BindRoot.localPosition;
                    planted = true;
                }
                BindRoot.localPosition = new Vector3(
                    plantedAnchor.x,
                    BindRoot.localPosition.y,
                    plantedAnchor.z);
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
            // when the clip's own root track places this dancer, its travel is the
            // concert's staging and must survive, so nothing is taken back here
            // the lined-up static mode has no baked travel to hold against, so it
            // also skips the mesh-bounds correction that caused micro-gliding
            if (keepClipTravel || holdStaticPosition)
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
        /// Lowest foot height on one side relative to the rig root, so the value
        /// does not change when the body is moved by a grounding correction.
        /// </summary>
        public float LocalFootY(bool left)
        {
            if (Instance == null)
            {
                return float.NaN;
            }

            var lowest = float.NaN;
            var names = left
                ? new[] { "Ankle_offset_L", "Toe_offset_L" }
                : new[] { "Ankle_offset_R", "Toe_offset_R" };

            foreach (var name in names)
            {
                var node = FindBone(Instance.transform, name);
                if (node == null)
                {
                    continue;
                }

                var y = node.position.y - Instance.transform.position.y;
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
                // a skinned mesh's bounds move with every arm swing and stance
                // shift. using that moving box as a floor mark drags the whole
                // body sideways every frame, which is the micro-glide. the
                // dancer's hip is the stable point her lane mark refers to.
                var centre = CoreCentre;
                var world = Instance.transform.position;
                var dx = mark.x - centre.x;
                var dz = mark.z - centre.z;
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

            var left = LocalFootY(true);
            var right = LocalFootY(false);
            var haveLeft = !float.IsNaN(left) && !float.IsNaN(stanceLeftFootY);
            var haveRight = !float.IsNaN(right) && !float.IsNaN(stanceRightFootY);
            var leftClearance = haveLeft ? left - stanceLeftFootY : 0f;
            var rightClearance = haveRight ? right - stanceRightFootY : 0f;
            if (haveLeft && haveRight &&
                leftClearance >= JumpClearanceThreshold &&
                rightClearance >= JumpClearanceThreshold)
            {
                airtimeLatched = true;
                groundedFrames = 0;
            }
            else if (airtimeLatched && haveLeft && haveRight &&
                     Mathf.Min(leftClearance, rightClearance) <= JumpExitClearance)
            {
                groundedFrames++;
                if (groundedFrames >= JumpLandingFrames)
                {
                    airtimeLatched = false;
                    groundedFrames = 0;
                }
            }
            else if (!airtimeLatched)
            {
                groundedFrames = 0;
            }

            if (!IsAirborne)
            {
                var dy = floorY - footY;
                if (Mathf.Abs(dy) > 0.0005f)
                {
                    var height = Instance.transform.position;
                    Instance.transform.position =
                        new Vector3(height.x, height.y + dy, height.z);
                }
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
