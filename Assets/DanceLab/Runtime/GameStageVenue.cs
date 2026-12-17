using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>
    /// Loads the game's own concert venue for a stage id (for example live10112) from
    /// the local install. The stage controller prefab and its prerequisite bundles -
    /// materials, embedded textures, lens flares - are streamed and decrypted through
    /// the same meta-database path the character bodies use, so no proprietary bytes
    /// ship with the app. Missing bundles degrade to a warning and no stage.
    /// </summary>
    public static class GameStageVenue
    {
        /// <summary>Instantiates the venue for a stage id, or null when unavailable.</summary>
        public static GameObject Load(string stageId, Transform parent)
        {
            if (string.IsNullOrEmpty(stageId) || stageId == StageSelector.RoomStage)
            {
                return null;
            }

            var dataRoot = LabBootstrapResolve.DataRoot();
            if (string.IsNullOrEmpty(dataRoot))
            {
                Debug.LogWarning("[dancelab] no local game install found for stage loading");
                return null;
            }

            var metaPath = System.IO.Path.Combine(dataRoot, "meta");
            using (var meta = GameMetaReader.MetaDb.Open(metaPath))
            {
                if (meta == null)
                {
                    Debug.LogWarning("[dancelab] stage meta database could not open");
                    return null;
                }

                OpenShaders(meta, dataRoot);

                var assetName = $"3d/env/live/{stageId}/pfb_env_{stageId}_controller000";
                var row = meta.Lookup(assetName) ?? meta.Lookup(assetName.ToLowerInvariant());
                if (row == null)
                {
                    Debug.LogWarning($"[dancelab] stage controller not in meta database: {assetName}");
                    return null;
                }

                var opened = new HashSet<string>();
                LoadPrerequisites(meta, row, dataRoot, opened, 0);

                // UV2-proven path: open every sourceresources prereq (materials,
                // flares, textures, and crucially the `shader` mega-bundle) FIRST,
                // then the four ambient controllers, then the stage controller
                // itself; instantiate the controller's `.prefab` GameObject.
                var stageName = stageId;
                var wanted = new List<string> { row.name };
                if (!string.IsNullOrEmpty(row.prereq))
                    foreach (var pr in row.prereq.Split(';'))
                    {
                        var pn = pr.Trim();
                        if (pn.Length > 0) wanted.Add(pn);
                    }
                                // transitive prereq closure: materials pull texture bundles, one of which pulls the `shader` mega-bundle (confirmed for live10112: depth-3 closure = 31 bundles incl. shader)
                var expanded = new HashSet<string>(wanted.Select(w => w.Trim()));
                for (int pass = 0; pass < 5; pass++)
                {
                    var growth = new List<string>();
                    foreach (var w in expanded.ToList())
                    {
                        var rw = meta.Lookup(w);
                        if (rw == null || string.IsNullOrEmpty(rw.prereq)) continue;
                        foreach (var pr in rw.prereq.Split(';'))
                        {
                            var pn = pr.Trim();
                            if (pn.Length > 0 && expanded.Add(pn)) growth.Add(pn);
                        }
                    }
                    if (growth.Count == 0) break;
                    wanted.AddRange(growth);
                }
                var ambients = new[]
                {
                    "3d/env/live/common/cyalume/pfb_env_live_cmn_cyalume_controller000_billboard000",
                    "3d/env/live/common/sky_cloud/pfb_env_live_cmn_sky_cloud000",
                    "3d/env/live/common/smoke/pfb_env_live_cmn_smoke_alpha_d",
                    "3d/env/live/common/spotlight3d/pfb_env_live_cmn_spotlight3d_controller000"
                };
                var openedOk = new List<string>();
                foreach (var w in wanted.Concat(ambients))
                {
                    var wr = meta.Lookup(w);
                    if (wr == null) { Debug.Log($"[dancelab] stage {stageName}: no meta row for {w}"); continue; }
                    if (!string.IsNullOrEmpty(wr.prereq))
                        foreach (var pp in wr.prereq.Split(';'))
                        {
                            var pr2 = meta.Lookup(pp.Trim());
                            if (pr2 != null && GameMetaReader.OpenBundle(pr2, dataRoot) != null) openedOk.Add(pp.Trim());
                        }
                    var b = GameMetaReader.OpenBundle(wr, dataRoot);
                    if (b != null) openedOk.Add(w); else Debug.Log($"[dancelab] stage {stageName}: bundle failed {w}");
                }
                Debug.Log($"[dancelab] stage {stageName}: opened {openedOk.Count} bundles");

                var ctrlBundle = GameMetaReader.OpenBundle(row, dataRoot);
                var directFile = System.Environment.GetEnvironmentVariable("DANCE_STAGE_FILE");
                if (!string.IsNullOrEmpty(directFile) && System.IO.File.Exists(directFile))
                {
                    ctrlBundle = AssetBundle.LoadFromFile(directFile);
                }
                if (ctrlBundle == null) return null;
                Debug.Log($"[dancelab] stage {stageName}: ctrl asset names: {string.Join(", ", ctrlBundle.GetAllAssetNames())}");
                string prefabName = null;
                foreach (var an in ctrlBundle.GetAllAssetNames())
                    if (an.EndsWith(".prefab")) { prefabName = an; break; }
                if (prefabName == null && ctrlBundle.GetAllAssetNames().Length > 0)
                    prefabName = ctrlBundle.GetAllAssetNames()[0];
                                var scriptName = "unknown";
var allGos = ctrlBundle.LoadAllAssets<GameObject>().Where(g => g != null).ToArray();
                Debug.Log($"[dancelab] stage {stageName}: goLoaded={allGos.Length} namesSample={string.Join(",", allGos.Take(5).Select(g => g.name))}");
                foreach (var mbRaw in Resources.FindObjectsOfTypeAll<MonoBehaviour>())
                {
                    if (mbRaw is Gallop.Live.StageController scDebug)
                        Debug.Log($"[dancelab] stage {stageName}: FOUND STUB CONTROLLER go={mbRaw.gameObject.name} _stageObjects={(scDebug._stageObjects == null ? -1 : scDebug._stageObjects.Count)}");
                }
                var allObjsProbe = ctrlBundle.LoadAllAssets<Object>();
                Debug.Log($"[dancelab] stage {stageName}: bundleMainAssets={allObjsProbe.Length}");
                var children = new System.Collections.Generic.HashSet<int>();
                foreach (var g in allGos)
                {
                    var p = g.transform.parent;
                    if (p != null) children.Add(p.gameObject.GetInstanceID());
                }
                var roots = allGos.Where(g => !children.Contains(g.transform.gameObject.GetInstanceID())).ToList();
                if (roots.Count == 0)
                {
                    Debug.Log($"[dancelab] stage {stageName}: no root gameobject in controller bundle");
                    return null;
                }
                var stageRootGo = new GameObject($"GameStage_{stageName}");
                foreach (var root in roots)
                {
                    var inst = Object.Instantiate(root, stageRootGo.transform);
                    Debug.Log($"[dancelab] stage {stageName}: root '{root.name}' childrenDirect={inst.transform.childCount} compTypes={string.Join("|", inst.GetComponents<Component>().Select(c => c == null ? "null" : c.GetType().Name))}");

                    inst.name = root.name;
                }
                // geometry roots ride on the StageController component's _stageObjects field, not the hierarchy
                var stagePieces = new System.Collections.Generic.List<GameObject>();
                foreach (var stc in stageRootGo.GetComponentsInChildren<Gallop.Live.StageController>(true))
                {
                    var objectsField = stc._stageObjects;
                    if (objectsField == null) continue;
                    foreach (var piece in objectsField)
                    {
                        if (piece != null) stagePieces.Add(piece);
                    }
                }
                Debug.Log($"[dancelab] stage {stageName}: wiredFromCollection={stagePieces.Count}");
                var geoRoot = new GameObject("stage_geometry");
                foreach (var piece in stagePieces)
                {
                    var inst2 = Object.Instantiate(piece, geoRoot.transform);
                    inst2.name = piece.name;
                }
                var renderers = stageRootGo.GetComponentsInChildren<Renderer>(true).Length + geoRoot.GetComponentsInChildren<Renderer>(true).Length;
                var transforms = stageRootGo.GetComponentsInChildren<Transform>(true).Length + geoRoot.GetComponentsInChildren<Transform>(true).Length;
                Debug.Log($"[dancelab] stage {stageName}: roots={roots.Count} stageObjects={stagePieces.Count} transforms={transforms} renderers={renderers}");
                if (geoRoot.transform.childCount > 0)
                {
                    geoRoot.transform.SetParent(stageRootGo.transform, false);
                }
                else
                {
                    Object.Destroy(geoRoot);
                }
                return stageRootGo;
                }
        }

        private static void RecursiveUnlock(Transform t)
        {
            // force lazy deserialization of every component in the subtree
            foreach (var c in t.GetComponents<Component>())
            {
                if (c == null)
                {
                    continue;
                }
                var _ = c.name;
            }
            for (int i = 0; i < t.childCount; i++)
            {
                RecursiveUnlock(t.GetChild(i));
            }
        }

        private static void DumpTree(Transform t, int depth)
        {
            if (depth > 4)
            {
                return;
            }
            var comps = t.GetComponents<Component>();
            var kinds = new List<string>();
            foreach (var c in comps)
            {
                kinds.Add(c == null ? "null" : c.GetType().Name);
            }
            Debug.Log($"[dancelab] tree d{depth} '{t.name}' comps=[{string.Join(",", kinds)}]");
            for (int i = 0; i < t.childCount; i++)
            {
                DumpTree(t.GetChild(i), depth + 1);
            }
        }

        private static void CollectStagePrefabs(
            GameMetaReader.MetaDb meta,
            GameMetaReader.AssetRow row,
            List<string> sink,
            HashSet<string> visited,
            int depth)
        {
            if (row == null || depth > 6)
            {
                return;
            }
            if (!visited.Add(row.name ?? ""))
            {
                return;
            }
            if ((row.name != null && row.name.Contains("/pfb_env_")) ||
                (row.name != null && row.name.Contains("/pfb_")))
            {
                sink.Add(row.name);
            }
            if (string.IsNullOrEmpty(row.prereq))
            {
                return;
            }
            foreach (var raw in row.prereq.Split(';'))
            {
                var name = raw.Trim();
                if (name.Length == 0)
                {
                    continue;
                }
                var child = meta.Lookup(name) ?? meta.Lookup(name.ToLowerInvariant());
                CollectStagePrefabs(meta, child, sink, visited, depth + 1);
            }
        }

        private static void OpenShaders(GameMetaReader.MetaDb meta, string dataRoot)
        {
            var row = meta.Lookup("shader");
            if (row == null)
            {
                return;
            }
            var bundle = GameMetaReader.OpenBundle(row, dataRoot);
            if (bundle != null)
            {
                Debug.Log($"[dancelab] stage shader bundle open: {bundle.GetAllAssetNames().Length} assets");
            }
        }

        private static void LoadPrerequisites(
            GameMetaReader.MetaDb meta,
            GameMetaReader.AssetRow row,
            string dataRoot,
            HashSet<string> opened,
            int depth)
        {
            if (row == null || string.IsNullOrEmpty(row.prereq) || depth > 6)
            {
                return;
            }
            foreach (var raw in row.prereq.Split(';'))
            {
                var name = raw.Trim();
                if (name.Length == 0 || !opened.Add(name))
                {
                    continue;
                }
                var prereqRow = meta.Lookup(name) ?? meta.Lookup(name.ToLowerInvariant());
                if (prereqRow == null)
                {
                    continue;
                }
                LoadPrerequisites(meta, prereqRow, dataRoot, opened, depth + 1);
                GameMetaReader.OpenBundle(prereqRow, dataRoot);
            }
        }
    }

    /// <summary>Mirrors the bootstrap's local-install resolver for static callers.</summary>
    public static class LabBootstrapResolve
    {
        public static string DataRoot()
        {
            return GameStageLocator.Resolve();
        }
    }
}
