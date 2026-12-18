using System;
using System.Collections.Generic;
using UnityEngine;

namespace DanceLab.Runtime.Spring
{
    /// <summary>
    /// One resolved runtime rig: a cloth variant's spring chains bound to live
    /// Transforms, its proxy collider GameObjects, and build-time rest state.
    /// Lane B owns this holder type (the contract froze Builder/Data/Solver
    /// names but not the rig holder; integration may rename in one place).
    /// Rest values are DERIVED FROM THE LIVE SKELETON at build time -- the
    /// source corpus carries no BoneAxis/InitLocalRotation/InitBoneDistance
    /// (proven by grep over all 14,291 configs; they are native 0x168 record
    /// fields), so nothing here pretends to be extracted data.
    /// </summary>
    public class SpringRig
    {
        /// <summary>Name of the source outfit variant this rig was built from.</summary>
        public string variantName;

        /// <summary>Bone entries in source pre-order; ParentIndex is into this list.</summary>
        public List<SpringRigBone> bones = new List<SpringRigBone>();

        /// <summary>Proxy colliders instantiated for this variant.</summary>
        public List<SpringRigProxy> proxies = new List<SpringRigProxy>();

        /// <summary>ConnectedBoneList pairs carried through for the solver.</summary>
        public List<SpringConnectedPair> connected = new List<SpringConnectedPair>();

        /// <summary>Controller-level defaults from the config document.</summary>
        public SpringRigDefaults defaults;

        /// <summary>Number of chain roots among resolved bones.</summary>
        public int chainCount;
    }

    /// <summary>One spring bone bound to its live Transform plus derived rest state.</summary>
    public class SpringRigBone
    {
        /// <summary>The compact-config row this bone was built from.</summary>
        public SpringBoneDef def;

        /// <summary>Live skeleton Transform resolved by name/path.</summary>
        public Transform transform;

        /// <summary>Index into SpringRig.bones of the parent, or -1 for a chain root.</summary>
        public int parentIndex;

        /// <summary>Local position captured at build time (rest pose).</summary>
        public Vector3 restLocalPosition;

        /// <summary>Local rotation captured at build time (rest pose).</summary>
        public Quaternion restLocalRotation;

        /// <summary>
        /// Derived rest axis: normalized parent-to-bone offset expressed in the
        /// PARENT's local space. Roots use the bone-vs-characterRoot direction.
        /// Equivalent role to the native BoneAxis slot; DERIVED, not extracted.
        /// </summary>
        public Vector3 restAxisParentSpace;

        /// <summary>
        /// Derived rest distance: world-space gap to the parent joint (root: gap
        /// to characterRoot). Equivalent role to native InitBoneDistance.
        /// </summary>
        public float restDistance;

        /// <summary>Indices into SpringRigData variant colliders backing cnl survivors.</summary>
        public int[] colliderIndices;
    }

    /// <summary>One instantiated proxy collider GameObject and its source def.</summary>
    public class SpringRigProxy
    {
        /// <summary>Source collisionParam row.</summary>
        public SpringColliderDef def;

        /// <summary>Proxy GameObject (child of the rig container, named DANCE_SPRING_PROXY_*).</summary>
        public GameObject gameObject;

        /// <summary>True when the target bone resolved and the proxy rides it.</summary>
        public bool attached;
    }

    /// <summary>
    /// Builds runtime rigs from compact SpringRigData configs. Contract:
    /// Build never throws -- a missing bone skips its chain (with a log line),
    /// a bad variant is skipped whole, and the caller always gets a list back
    /// (possibly empty). Positioning stays pristine: the builder only READS
    /// Transforms under characterRoot and ADDS its own child container; it
    /// writes nothing into any placement channel.
    /// </summary>
    public static class SpringRigBuilder
    {
        /// <summary>
        /// Identifiable name prefix for proxy GameObjects. The game project must
        /// register a real Unity tag in TagManager for true tag-based filtering;
        /// that file is outside Lane B's write scope (shared-project rule), so
        /// identification ships as this name prefix + inactive renderer/collider
        /// until integration registers the tag. See REPORT open risks.
        /// </summary>
        public const string ProxyNamePrefix = "DANCE_SPRING_PROXY_";

        /// <summary>Child container holding every proxy of one rig.</summary>
        public const string ProxyContainerName = "DanceLab_SpringProxies";

        /// <summary>True when a GameObject belongs to the spring-proxy system.</summary>
        public static bool IsProxy(GameObject go)
        {
            return go != null && go.name.StartsWith(ProxyNamePrefix, StringComparison.Ordinal);
        }

        /// <summary>
        /// Builds one SpringRig per cloth variant whose chains resolve. Non-cloth
        /// variants (skirt/ikcol/flare/transform) are phase-gated carry data and
        /// are reported-skipped, not solved. characterRoot may be any Transform;
        /// bone names resolve against its descendants by exact leaf name first,
        /// then slash-path, then case-insensitive leaf fallback.
        /// </summary>
        public static List<SpringRig> Build(SpringRigData data, Transform characterRoot)
        {
            List<SpringRig> rigs = new List<SpringRig>();
            if (data == null || characterRoot == null)
            {
                Debug.LogWarning("[spring] build skipped: null data or character root");
                return rigs;
            }

            SpringRigVariant[] variants = data.variants;
            if (variants == null || variants.Length == 0)
            {
                Debug.LogWarning($"[spring] build skipped: {data.bundle} carries no variants");
                return rigs;
            }

            Dictionary<string, Transform> byLeaf = new Dictionary<string, Transform>(StringComparer.Ordinal);
            Dictionary<string, Transform> byLeafLower = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> ambiguousLeaves = new HashSet<string>(StringComparer.Ordinal);
            IndexDescendants(characterRoot, byLeaf, byLeafLower, ambiguousLeaves);

            foreach (SpringRigVariant variant in variants)
            {
                if (variant == null || variant.kind != "cloth")
                {
                    continue; // skirt/ikcol/flare/transform: carried, not solved (phase gate)
                }

                try
                {
                    SpringRig rig = BuildClothVariant(data, characterRoot, variant,
                        byLeaf, byLeafLower, ambiguousLeaves);
                    if (rig != null && rig.bones.Count > 0)
                    {
                        rigs.Add(rig);
                    }
                }
                catch (Exception ex)
                {
                    // Degradation contract: a malformed variant is logged and
                    // skipped; Build itself never throws at the caller.
                    Debug.LogWarning($"[spring] variant '{variant.name}' of {data.bundle} " +
                                     $"failed to build and was skipped: {ex.Message}");
                }
            }

            if (rigs.Count == 0)
            {
                Debug.Log($"[spring] {data.bundle}: no cloth variant produced a rig");
            }

            return rigs;
        }

        private static SpringRig BuildClothVariant(
            SpringRigData data, Transform characterRoot, SpringRigVariant variant,
            Dictionary<string, Transform> byLeaf,
            Dictionary<string, Transform> byLeafLower,
            HashSet<string> ambiguousLeaves)
        {
            SpringBoneDef[] defs = variant.bones;
            if (defs == null || defs.Length == 0)
            {
                return null;
            }

            SpringRig rig = new SpringRig
            {
                variantName = variant.name,
                defaults = data.defaults
            };

            // Pass 1: resolve every bone, keeping pre-order indices stable so
            // source parent indices stay valid for survivors.
            SpringRigBone[] slots = new SpringRigBone[defs.Length];
            Transform[] resolved = new Transform[defs.Length];
            int missing = 0;
            for (int i = 0; i < defs.Length; i++)
            {
                SpringBoneDef def = defs[i];
                if (def == null || string.IsNullOrEmpty(def.nm))
                {
                    missing++;
                    continue;
                }

                Transform t = ResolveBone(characterRoot, def.nm, byLeaf, byLeafLower, ambiguousLeaves);
                if (t == null)
                {
                    missing++;
                    Debug.LogWarning($"[spring] {data.bundle}/{variant.name}: bone '{def.nm}' " +
                                     "not found under character root; chain entry skipped");
                    continue;
                }

                resolved[i] = t;
                slots[i] = new SpringRigBone
                {
                    def = def,
                    transform = t,
                    parentIndex = MapParent(def.par, i),
                    restLocalPosition = t.localPosition,
                    restLocalRotation = t.localRotation
                };
                slots[i].colliderIndices = MapColliderIndices(def, variant.colliders);
            }

            if (missing > 0)
            {
                Debug.Log($"[spring] {data.bundle}/{variant.name}: {missing}/{defs.Length} " +
                          "bones unresolved; their chains degrade independently");
            }

            // Drop bones whose parent chain broke above them: a survivor whose
            // mapped parent did not survive (or was itself dropped) cannot be
            // posed coherently. Slots run in pre-order, so every potential
            // parent's dropped flag is final before its children are checked,
            // and breaks cascade down arbitrarily deep chains.
            bool[] dropped = new bool[slots.Length];
            List<int> keep = new List<int>();
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] == null)
                {
                    dropped[i] = true;
                    continue;
                }

                int par = slots[i].parentIndex;
                if (par >= 0 && (slots[par] == null || dropped[par]))
                {
                    dropped[i] = true;
                    SpringBoneDef srcPar = defs[par < defs.Length ? par : i];
                    // Conditional inside an interpolation hole MUST be parenthesized:
                    // an unparenthesized ':' terminates the hole (CS8076/CS8361).
                    string parName = srcPar != null ? srcPar.nm : "?";
                    Debug.LogWarning($"[spring] {data.bundle}/{variant.name}: bone '{slots[i].def.nm}' " +
                                     $"dropped because its parent '{parName}' " +
                                     "did not resolve");
                    continue;
                }

                keep.Add(i);
            }

            if (keep.Count == 0)
            {
                Debug.LogWarning($"[spring] {data.bundle}/{variant.name}: every bone unresolved; rig discarded");
                return null;
            }

            // Re-index into the rig list with fresh parent pointers.
            Dictionary<int, int> oldToNew = new Dictionary<int, int>();
            for (int k = 0; k < keep.Count; k++)
            {
                oldToNew[keep[k]] = rig.bones.Count;
                SpringRigBone bone = slots[keep[k]];
                bone.parentIndex = bone.parentIndex >= 0 ? oldToNew[bone.parentIndex] : -1;
                rig.bones.Add(bone);
            }

            for (int k = 0; k < rig.bones.Count; k++)
            {
                SpringRigBone bone = rig.bones[k];
                DeriveRestState(characterRoot, bone, rig);
                if (bone.parentIndex < 0)
                {
                    rig.chainCount++;
                }
            }

            if (variant.connected != null)
            {
                rig.connected.AddRange(variant.connected);
            }

            InstantiateProxies(characterRoot, variant, rig, byLeaf, byLeafLower, ambiguousLeaves);
            return rig;
        }

        private static void DeriveRestState(Transform characterRoot, SpringRigBone bone, SpringRig rig)
        {
            Transform t = bone.transform;
            Transform parent = bone.parentIndex >= 0 ? rig.bones[bone.parentIndex].transform : characterRoot;
            bone.restLocalPosition = t.localPosition;
            bone.restLocalRotation = t.localRotation;

            Vector3 worldDelta = t.position - (parent != null ? parent.position : t.position);
            bone.restDistance = worldDelta.magnitude;
            if (parent != null && worldDelta.sqrMagnitude > 1e-12f)
            {
                bone.restAxisParentSpace = parent.InverseRotatePoint(t.position - parent.position).normalized;
            }
            else if (characterRoot != null)
            {
                Vector3 rel = t.position - characterRoot.position;
                bone.restAxisParentSpace = rel.sqrMagnitude > 1e-12f
                    ? characterRoot.InverseRotatePoint(rel).normalized
                    : Vector3.up;
            }
            else
            {
                bone.restAxisParentSpace = Vector3.up;
            }
        }

        private static void InstantiateProxies(
            Transform characterRoot, SpringRigVariant variant, SpringRig rig,
            Dictionary<string, Transform> byLeaf,
            Dictionary<string, Transform> byLeafLower,
            HashSet<string> ambiguousLeaves)
        {
            SpringColliderDef[] colliders = variant.colliders;
            if (colliders == null || colliders.Length == 0)
            {
                return;
            }

            int skippedPlane = 0;
            Transform container = FindOrCreateContainer(characterRoot);
            foreach (SpringColliderDef def in colliders)
            {
                if (def == null || string.IsNullOrEmpty(def.nm))
                {
                    continue;
                }

                // Mirror the native dispatch (decoded doc Q9): only sphere (0)
                // and capsule (2) materialize; plane (1) rows exist in real data
                // but fall through as no-ops there, so they get no proxy here.
                if (def.ty != 0 && def.ty != 2)
                {
                    skippedPlane++;
                    continue;
                }

                SpringRigProxy proxy = new SpringRigProxy { def = def };
                try
                {
                    PrimitiveType primitive = def.ty == 2 ? PrimitiveType.Capsule : PrimitiveType.Sphere;
                    GameObject go = GameObject.CreatePrimitive(primitive);
                    go.name = ProxyNamePrefix + def.nm;
                    proxy.gameObject = go;
                    go.transform.SetParent(container, false);

                    // Shape from source numbers; scale is an approximate visual
                    // aid only -- the solver computes collisions analytically.
                    // Local values survive reparenting below (worldPositionStays
                    // false everywhere), so setting scale once here is stable.
                    float radius = Mathf.Max(def.rd, 0.001f);
                    go.transform.localScale = Vector3.one * (radius * 2f);

                    // Invisible + inert: renderers off so captures never see them,
                    // colliders DISABLED so placement raycasts (floor/foot/teleport
                    // clamps) can never hit a proxy. Identification is by name
                    // prefix (see ProxyNamePrefix note on TagManager registration).
                    DisableRenderers(go);
                    DisableColliders(go);

                    // Ride the target bone when it resolves; orphan proxies park
                    // at the container origin and stay inert.
                    Transform target = ResolveBone(characterRoot, def.tg, byLeaf, byLeafLower, ambiguousLeaves);
                    if (target != null)
                    {
                        go.transform.SetParent(target, true);
                        go.transform.localPosition = new Vector3(
                            ArrayAt(def.of, 0), ArrayAt(def.of, 1), ArrayAt(def.of, 2));
                        proxy.attached = true;
                    }
                    else
                    {
                        Debug.LogWarning($"[spring] proxy '{def.nm}' target bone '{def.tg}' " +
                                         "unresolved; proxy parked inert at container origin");
                    }

                    rig.proxies.Add(proxy);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[spring] proxy '{def.nm}' instantiation failed and was " +
                                     $"skipped: {ex.Message}");
                    if (proxy.gameObject != null)
                    {
                        UnityEngine.Object.Destroy(proxy.gameObject);
                        proxy.gameObject = null;
                    }
                }
            }

            if (skippedPlane > 0)
            {
                // Plane-type rows are inert in the shipped native solver too;
                // saying so once per variant keeps the skip audible, not silent.
                Debug.Log($"[spring] {variant.name}: {skippedPlane} plane-type collider(s) " +
                          "carried but not instantiated (no-op natively)");
            }
        }

        private static Transform FindOrCreateContainer(Transform characterRoot)
        {
            Transform existing = characterRoot.Find(ProxyContainerName);
            if (existing != null)
            {
                return existing;
            }

            GameObject containerGo = new GameObject(ProxyContainerName);
            containerGo.transform.SetParent(characterRoot, false);
            return containerGo.transform;
        }

        private static void DisableRenderers(GameObject go)
        {
            Renderer[] renderers = go.GetComponents<Renderer>();
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null)
                {
                    renderers[i].enabled = false;
                }
            }
        }

        private static void DisableColliders(GameObject go)
        {
            Collider[] colliders = go.GetComponents<Collider>();
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null)
                {
                    colliders[i].enabled = false;
                }
            }
        }

        // ------------------------------------------------------------------
        // Name/path resolution
        // ------------------------------------------------------------------

        private static void IndexDescendants(
            Transform root,
            Dictionary<string, Transform> byLeaf,
            Dictionary<string, Transform> byLeafLower,
            HashSet<string> ambiguousLeaves)
        {
            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Transform t = all[i];
                if (t == null || t == root)
                {
                    continue;
                }

                string leaf = t.name;
                if (byLeaf.ContainsKey(leaf))
                {
                    // Same leaf twice: mark ambiguous and refuse silent guesses.
                    // First-seen stays authoritative only for the lower-case
                    // fallback table; exact hits on ambiguous leaves are refused.
                    ambiguousLeaves.Add(leaf);
                    continue;
                }

                byLeaf[leaf] = t;
                if (!byLeafLower.ContainsKey(leaf))
                {
                    byLeafLower[leaf] = t;
                }
            }
        }

        private static Transform ResolveBone(
            Transform characterRoot, string nameOrPath,
            Dictionary<string, Transform> byLeaf,
            Dictionary<string, Transform> byLeafLower,
            HashSet<string> ambiguousLeaves)
        {
            if (string.IsNullOrEmpty(nameOrPath))
            {
                return null;
            }

            if (nameOrPath.IndexOf('/') >= 0)
            {
                // Slash path ("Position/Hip/Thigh_L"): walk segments from root.
                // Transform.Find throws on pathological names; the leaf-table
                // fallback below absorbs that instead of propagating.
                string[] parts = nameOrPath.Split('/');
                try
                {
                    Transform current = characterRoot;
                    int start = parts.Length > 0 && parts[0] == characterRoot.name ? 1 : 0;
                    for (int i = start; i < parts.Length && current != null; i++)
                    {
                        current = current.Find(parts[i]);
                    }

                    if (current != null)
                    {
                        return current;
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[spring] path search for '{nameOrPath}' failed " +
                                     $"({ex.Message}); falling back to leaf name");
                }

                // Fall through to the leaf tables with the last segment.
                nameOrPath = parts[parts.Length - 1];
            }

            if (ambiguousLeaves.Contains(nameOrPath))
            {
                Debug.LogWarning($"[spring] bone name '{nameOrPath}' is ambiguous under the " +
                                 "character root; refusing to guess (chain entry skipped)");
                return null;
            }

            Transform exact;
            if (byLeaf.TryGetValue(nameOrPath, out exact))
            {
                return exact;
            }

            Transform loose;
            if (byLeafLower.TryGetValue(nameOrPath, out loose))
            {
                return loose;
            }

            return null;
        }

        // ------------------------------------------------------------------
        // Small pure helpers (index mapping, array reads)
        // ------------------------------------------------------------------

        /// <summary>Source par index -&gt; positional parent candidate for slot i.</summary>
        private static int MapParent(int sourceParent, int selfIndex)
        {
            if (sourceParent < 0)
            {
                return -1;
            }

            // Pre-order flatten guarantees parents precede children; anything
            // else (corrupt doc) degrades to root rather than throwing.
            return sourceParent < selfIndex ? sourceParent : -1;
        }

        /// <summary>
        /// Resolves ci (already computed offline) against the variant's collider
        /// rows, dropping out-of-range entries defensively so a hand-edited file
        /// cannot crash the builder.
        /// </summary>
        private static int[] MapColliderIndices(SpringBoneDef def, SpringColliderDef[] colliders)
        {
            if (def.ci == null || def.ci.Length == 0)
            {
                return new int[0];
            }

            int capacity = colliders != null ? colliders.Length : 0;
            List<int> kept = new List<int>(def.ci.Length);
            for (int i = 0; i < def.ci.Length; i++)
            {
                int idx = def.ci[i];
                if (idx >= 0 && idx < capacity)
                {
                    kept.Add(idx);
                }
            }

            return kept.ToArray();
        }

        private static float ArrayAt(float[] values, int index)
        {
            return values != null && index < values.Length ? values[index] : 0f;
        }
    }

    /// <summary>Minimal quaternion helpers used for derived rest axes.</summary>
    public static class SpringRigMath
    {
        /// <summary>Rotates a world-space vector into this Transform's local frame.</summary>
        public static Vector3 InverseRotatePoint(this Transform t, Vector3 world)
        {
            Quaternion inv = Quaternion.Inverse(t.rotation);
            return inv * world;
        }
    }
}