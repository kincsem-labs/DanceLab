using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DanceLab.Runtime.Spring
{
    // ---------------------------------------------------------------------
    // Compact runtime spring-rig configuration model + loader (Lane B, P1).
    //
    // Wire format: schema 1, produced OFFLINE by tools/physics_extract_dancelab.py
    // from the umadump chara_physics dump (~/umadump_repo/out/chara_physics,
    // 14,291 config files / 14,293 dump entries). The runtime NEVER parses game
    // archives, sqlite or dat files -- it only reads these compact JSONs.
    //
    // Field names below mirror the JSON short keys 1:1 (JsonUtility binds by
    // field name). Each field's XML doc carries the original game-data key it
    // came from, so the compact spelling never hides the provenance:
    //
    //   stf=_stiffnessForce  drf=_dragForce     grav=_gravity
    //   cr =_collisionRadius enc =_needEnvCollision
    //   cnl=_collisionNameList (names; unresolvable cross-prefab names stay
    //       listed faithfully -- SpringRigBuilder warns and skips them)
    //   ci = resolved CIndex mapping (parallel subsequence of surviving cnl
    //       names -> indices into this variant's colliders)
    //   lim=_isLimit  amin=_limitAngleMin  amax=_limitAngleMax
    //   msar=MoveSpringApplyRate  esb=_needSimulateEndBone (0 when the source
    //       omits it on child elements -- it exists on chain roots only)
    //   wnd=[_verticalWindRateSlow,_horizontalWindRateSlow,
    //        _verticalWindRateFast,_horizontalWindRateFast]
    //   colliders: nm=_collisionName tg=_targetObjectName ot=_isOtherTarget
    //       of=_offset of2=_offset2 rd=_radius ds=_distance nrm=_normal
    //       ty=_type (0=sphere, 2=capsule per spring_physics_semantics_decoded.md
    //       Q9) inn=_isInner
    //   connected: b1=Bone1 b2=Bone2 i=Intensity fold=IsFold
    //   wind.en=[enableVerticalWind,enableHorizontalWind]
    //   wind.ca=[centerWindAngleSlow,centerWindAngleFast]
    //   wind.cy=[verticalCycleSlow,horizontalCycleSlow,verticalCycleFast,
    //            horizontalCycleFast]
    //   wind.aw=[verticalAngleWidthSlow,horizontalAngleWidthSlow,
    //            verticalAngleWidthFast,horizontalAngleWidthFast]
    //   hipMove: en=IsEnableHipMoveParam id=HipMoveInfluenceDistance
    //       md=HipMoveInfluenceMaxDistance uc=UseCorrectScaleCalc
    //
    // NOT part of this format (proven absent from the per-bundle corpus):
    //   BoneAxis / InitLocalRotation / InitBoneDistance / CIndex raw slots --
    //   native 0x168 working-record fields DERIVED FROM THE LIVE SKELETON by
    //   SpringRigBuilder at rig-build time; the converter never invents them.
    //   warmUpTime / is60fps / SuppressionLength -- controller-level serialized
    //   fields; carried here in `defaults` with provenance "decoded-defaults"
    //   (spring_physics_semantics_decoded.md Q6/Q9: SuppressionLength ctor
    //   default 1.0, warm-up fallback 1.0 s). The per-frame rate scalars
    //   (stiffnessForceRate, dragForceRate, ...) are SpringFrameInput globals
    //   supplied per frame by Lane A's solver, not bundle data.
    //
    // Lookup key: the FOLDER STEM of CostumeResolver.BodyChoice.bundle. Game
    // physics assets hang off the body folder (every clothes/flares/ikcols/
    // extensions asset lives under 3d/chara/{body|head|tail}/{folder}/), so
    // "3d/chara/body/bdy1077_00/pfb_bdy1077_00" resolves to staged file
    // dance/spring/body_bdy1077_00.json. See TokenForBodyBundle below; the
    // converter header documents the same rule with CostumeResolver.cs line
    // citations (L98-L105 character-owned, L119-L133 shared parameterised).
    // ---------------------------------------------------------------------

    /// <summary>Controller-level defaults absent from per-bundle data (see header).</summary>
    [Serializable]
    public class SpringRigDefaults
    {
        /// <summary>Marker string; "decoded-defaults" means decoded doc values, not per-bundle source.</summary>
        public string provenance;

        /// <summary>Suppression catch-up threshold (decoded ctor default 1.0, squared-distance compare).</summary>
        public float suppressionLength;

        /// <summary>Warm-up settle time in seconds (decoded fallback 1.0 when unset).</summary>
        public float warmUpTime;

        /// <summary>Authored-timeline assumption flag handed to the solver ABI (is60FPS).</summary>
        public int is60fps;
    }

    /// <summary>One spring bone: a flattened node of the source springParam tree.</summary>
    [Serializable]
    public class SpringBoneDef
    {
        /// <summary>_boneName -- skeleton bone name (leaf segment; builder resolves paths).</summary>
        public string nm;

        /// <summary>Parent index into the owning variant's bone list; -1 = chain root.</summary>
        public int par;

        /// <summary>_stiffnessForce (&gt;= 0 in the corpus).</summary>
        public float stf;

        /// <summary>_dragForce.</summary>
        public float drf;

        /// <summary>_gravity.</summary>
        public float grav;

        /// <summary>_collisionRadius.</summary>
        public float cr;

        /// <summary>_needEnvCollision (0/1).</summary>
        public int enc;

        /// <summary>_collisionNameList verbatim (may name colliders defined in another prefab).</summary>
        public string[] cnl;

        /// <summary>Resolved collider indices, parallel to the surviving entries of cnl.</summary>
        public int[] ci;

        /// <summary>_isLimit (0/1).</summary>
        public int lim;

        /// <summary>_limitAngleMin euler degrees (x,y,z); faithful even when min &gt; max in source.</summary>
        public float[] amin;

        /// <summary>_limitAngleMax euler degrees (x,y,z).</summary>
        public float[] amax;

        /// <summary>MoveSpringApplyRate (source range observed 0.4..1.0).</summary>
        public float msar;

        /// <summary>_needSimulateEndBone (0 when absent; source carries it on roots only).</summary>
        public int esb;

        /// <summary>[vertical, horizontal] x [slow, fast] wind rates.</summary>
        public float[] wnd;
    }

    /// <summary>One proxy collider definition from collisionParam.</summary>
    [Serializable]
    public class SpringColliderDef
    {
        /// <summary>_collisionName -- unique within its source file (verified over corpus).</summary>
        public string nm;

        /// <summary>_targetObjectName -- bone the collider rides on.</summary>
        public string tg;

        /// <summary>_isOtherTarget (0/1).</summary>
        public int ot;

        /// <summary>_offset xyz.</summary>
        public float[] of;

        /// <summary>_offset2 xyz -- capsule far end / secondary offset.</summary>
        public float[] of2;

        /// <summary>_radius.</summary>
        public float rd;

        /// <summary>_distance (plane-ish offset scalar; 0 in most sources).</summary>
        public float ds;

        /// <summary>_normal xyz.</summary>
        public float[] nrm;

        /// <summary>
        /// _type: 0 = sphere, 2 = capsule (decoded doc Q9 L543-558); 1 = plane,
        /// which exists in real data (119 cloth rows, full-corpus census) but is
        /// compiled out of the shipped native dispatch (same doc L547-549), so
        /// readers must carry it and ignore it -- never crash on it.
        /// </summary>
        public int ty;

        /// <summary>_isInner (0/1).</summary>
        public int inn;
    }

    /// <summary>One ConnectedBoneList pair spring.</summary>
    [Serializable]
    public class SpringConnectedPair
    {
        /// <summary>Bone1.</summary>
        public string b1;

        /// <summary>Bone2.</summary>
        public string b2;

        /// <summary>Intensity.</summary>
        public float i;

        /// <summary>IsFold (0/1).</summary>
        public int fold;
    }

    /// <summary>Per-root wind envelope (source keys shortened 1:1, see header).</summary>
    [Serializable]
    public class SpringWindEnvelope
    {
        /// <summary>[enableVerticalWind, enableHorizontalWind].</summary>
        public float[] en;

        /// <summary>[centerWindAngleSlow, centerWindAngleFast].</summary>
        public float[] ca;

        /// <summary>[verticalCycleSlow, horizontalCycleSlow, verticalCycleFast, horizontalCycleFast].</summary>
        public float[] cy;

        /// <summary>[verticalAngleWidthSlow, horizontalAngleWidthSlow, verticalAngleWidthFast, horizontalAngleWidthFast].</summary>
        public float[] aw;
    }

    /// <summary>Hip-move damper params (anti-fling), source keys IsEnableHipMoveParam et al.</summary>
    [Serializable]
    public class SpringHipMove
    {
        /// <summary>IsEnableHipMoveParam.</summary>
        public int en;

        /// <summary>HipMoveInfluenceDistance.</summary>
        public float id;

        /// <summary>HipMoveInfluenceMaxDistance.</summary>
        public float md;

        /// <summary>UseCorrectScaleCalc.</summary>
        public float uc;
    }

    /// <summary>Skirt control component (phase-5 data; carried, not solved yet).</summary>
    [Serializable]
    public class SpringSkirtOverride
    {
        /// <summary>CharaId.</summary>
        public int cid;

        /// <summary>KneeCollisionSize.</summary>
        public float ks;

        /// <summary>AnkleCollisionSize (JSON key 'az'; 'as' is a C# keyword).</summary>
        public float az;
    }

    /// <summary>One skirt chain bone pair with leg checks.</summary>
    [Serializable]
    public class SpringSkirtBonePair
    {
        /// <summary>_rootBoneName.</summary>
        public string rb;

        /// <summary>_childBoneName.</summary>
        public string ch;

        /// <summary>_isCheckRightLeg.</summary>
        public int lr;

        /// <summary>_isCheckLeftLeg.</summary>
        public int ll;

        /// <summary>IsIgnoreRaceRun.</summary>
        public int ir;
    }

    /// <summary>Skirt control block (ast_*_skirtNN source component, verbatim keys).</summary>
    [Serializable]
    public class SpringSkirtDef
    {
        /// <summary>_isLongSkirt.</summary>
        public int ls;

        /// <summary>_centerBoneName.</summary>
        public string cb;

        /// <summary>_kneeLBoneName.</summary>
        public string klb;

        /// <summary>_kneeRBoneName.</summary>
        public string krb;

        /// <summary>_ankleLBoneName.</summary>
        public string alb;

        /// <summary>_ankleRBoneName.</summary>
        public string arb;

        /// <summary>_kneeColliderRadius.</summary>
        public float krr;

        /// <summary>_ankleColliderRadius.</summary>
        public float arr;

        /// <summary>_influenceAngle.</summary>
        public float ia;

        /// <summary>_influenceMaxAngle.</summary>
        public float ima;

        /// <summary>IsOffsetAngleTargetEndNode.</summary>
        public int oa;

        /// <summary>IsScaleCollision.</summary>
        public int sc;

        /// <summary>OverrideCollisionList (per-chara knee/ankle size overrides).</summary>
        public SpringSkirtOverride[] ocl;

        /// <summary>_skirtBone pairs.</summary>
        public SpringSkirtBonePair[] sb;
    }

    /// <summary>One IK collider primitive row (ast_*_ikcol ParameterArray entry).</summary>
    [Serializable]
    public class SpringIkColDef
    {
        /// <summary>Type.</summary>
        public int t;

        /// <summary>LinkBoneName.</summary>
        public string bn;

        /// <summary>Offset xyz.</summary>
        public float[] of;

        /// <summary>SceneType.</summary>
        public int st;

        /// <summary>Param1 (radius-like scalar).</summary>
        public float p1;
    }

    /// <summary>One flare collision volume on a bone path.</summary>
    [Serializable]
    public class SpringFlareCollision
    {
        /// <summary>_type (0 sphere / 2 capsule).</summary>
        public int ty;

        /// <summary>_radius.</summary>
        public float rd;

        /// <summary>_height (capsule height).</summary>
        public float ht;

        /// <summary>_center xyz.</summary>
        public float[] ct;

        /// <summary>_size xyz.</summary>
        public float[] sz;

        /// <summary>_direction.</summary>
        public int dr;
    }

    /// <summary>Flare entry: target bone path + its collision volumes.</summary>
    [Serializable]
    public class SpringFlareBone
    {
        /// <summary>_targetBoneName -- slash path like "Position/Hip/Thigh_L".</summary>
        public string tb;

        /// <summary>_collisions rows.</summary>
        public SpringFlareCollision[] cs;
    }

    /// <summary>Transform-process target row (extensions ast_*_transform_process_data).</summary>
    [Serializable]
    public class SpringTransformTarget
    {
        /// <summary>ProcessId.</summary>
        public int pid;

        /// <summary>TargetTransformName.</summary>
        public string tn;

        /// <summary>ValueParameterArray.</summary>
        public float[] vp;

        /// <summary>StringParameterArray.</summary>
        public string[] svs;
    }

    /// <summary>
    /// One outfit variant inside a folder bundle. kind selects the payload:
    /// cloth (springs+colliders+connected+wind+hipMove), skirt, ikcol, flare,
    /// transform. Fields not belonging to the kind stay null after JsonUtility.
    /// </summary>
    [Serializable]
    public class SpringRigVariant
    {
        /// <summary>cloth | skirt | ikcol | flare | transform.</summary>
        public string kind;

        /// <summary>Variant key derived from the source leaf (cloth00, bust0_cloth00, 03_skirt00, ...).</summary>
        public string name;

        /// <summary>Flattened springParam trees (pre-order; par indexes this list).</summary>
        public SpringBoneDef[] bones;

        /// <summary>collisionParam rows (unique names per source file).</summary>
        public SpringColliderDef[] colliders;

        /// <summary>ConnectedBoneList pairs.</summary>
        public SpringConnectedPair[] connected;

        /// <summary>Root wind envelope.</summary>
        public SpringWindEnvelope wind;

        /// <summary>Hip-move damper params.</summary>
        public SpringHipMove hipMove;

        /// <summary>Skirt control block (kind=skirt).</summary>
        public SpringSkirtDef skirt;

        /// <summary>IK collider rows (kind=ikcol).</summary>
        public SpringIkColDef[] ikCols;

        /// <summary>IsHeightScale (kind=ikcol).</summary>
        public int ikHeightScale;

        /// <summary>Flare entries (kind=flare).</summary>
        public SpringFlareBone[] flares;

        /// <summary>Transform-process rows (kind=transform).</summary>
        public SpringTransformTarget[] transforms;
    }

    /// <summary>
    /// One compact config document: everything the game knows about ONE folder
    /// bundle's secondary motion. Deserialized with JsonUtility.FromJson&lt;T&gt;;
    /// unknown forward-compatible fields are ignored by JsonUtility, and every
    /// reader must null-guard anyway (loader never trusts partial files).
    /// </summary>
    [Serializable]
    public class SpringRigData
    {
        /// <summary>Compact-format major version this reader understands.</summary>
        public const int SchemaVersion = 1;

        /// <summary>Format version written by the converter; must equal SchemaVersion.</summary>
        public int schema;

        /// <summary>Folder-bundle stem, e.g. "3d/chara/body/bdy1077_00".</summary>
        public string bundle;

        /// <summary>body | head | tail.</summary>
        public string family;

        /// <summary>
        /// Known BodyChoice.bundle spellings resolving to this folder (diagnostic;
        /// the loader key is the folder stem, stripped of "/prefab").
        /// </summary>
        public string[] runtimeKeys;

        /// <summary>Controller-level decoded defaults (see SpringRigDefaults).</summary>
        public SpringRigDefaults defaults;

        /// <summary>All outfit variants of the folder, sorted (kind, name) by the converter.</summary>
        public SpringRigVariant[] variants;

        // ------------------------------------------------------------------
        // Loader. Graceful by contract: bad input yields null + a warning,
        // never an exception (callers treat null as "no physics for this cast
        // member" and keep going).
        // ------------------------------------------------------------------

        /// <summary>Parses compact JSON text. Returns null on parse/schema failure.</summary>
        public static SpringRigData Load(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }

            SpringRigData doc = null;
            try
            {
                doc = JsonUtility.FromJson<SpringRigData>(json);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[spring] config parse failed: {ex.Message}");
                return null;
            }

            if (doc == null || doc.schema != SchemaVersion)
            {
                Debug.LogWarning(
                    $"[spring] config schema mismatch: got {doc?.schema}, want {SchemaVersion}");
                return null;
            }

            return doc;
        }

        /// <summary>
        /// Maps a CostumeResolver BodyChoice.bundle spelling (or an already-folded
        /// token) to the staged-file token: family + "_" + folder.
        /// "3d/chara/body/bdy1077_00/pfb_bdy1077_00" -&gt; "body_bdy1077_00";
        /// "body_bdy1077_00" passes through. Unknown shapes return null.
        /// </summary>
        public static string TokenForBodyBundle(string bodyBundleOrToken)
        {
            if (string.IsNullOrEmpty(bodyBundleOrToken))
            {
                return null;
            }

            if (bodyBundleOrToken.IndexOf('/') < 0)
            {
                // already a token (or garbage): accept the known families only
                return bodyBundleOrToken.StartsWith("body_", StringComparison.Ordinal) ||
                       bodyBundleOrToken.StartsWith("head_", StringComparison.Ordinal) ||
                       bodyBundleOrToken.StartsWith("tail_", StringComparison.Ordinal)
                    ? bodyBundleOrToken
                    : null;
            }

            // 3d/chara/{family}/{folder}[/{prefab}]
            string[] parts = bodyBundleOrToken.Split('/');
            if (parts.Length < 4 || parts[0] != "3d" || parts[1] != "chara")
            {
                return null;
            }

            string family = parts[2];
            if (family != "body" && family != "head" && family != "tail")
            {
                return null;
            }

            return family + "_" + parts[3];
        }

        /// <summary>Resources-relative staged path for a token.</summary>
        public static string ResourcePathFor(string token)
        {
            return "dance/spring/" + token;
        }

        /// <summary>
        /// Loads the compact config for a resolver body bundle. Order:
        /// 1) optional DANCE_SPRING_DIR filesystem override (dev/offline proof;
        ///    additive read-only knob, never required),
        /// 2) Resources "dance/spring/&lt;token&gt;.json".
        /// Returns null (with a warning) when nothing loads; callers degrade.
        /// </summary>
        public static SpringRigData TryLoad(string bodyBundleOrToken)
        {
            string token = TokenForBodyBundle(bodyBundleOrToken);
            if (token == null)
            {
                Debug.LogWarning($"[spring] cannot derive config token from '{bodyBundleOrToken}'");
                return null;
            }

            string dir = Environment.GetEnvironmentVariable("DANCE_SPRING_DIR");
            if (!string.IsNullOrEmpty(dir))
            {
                try
                {
                    string path = Path.Combine(dir, token + ".json");
                    if (File.Exists(path))
                    {
                        return Load(File.ReadAllText(path));
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[spring] DANCE_SPRING_DIR read failed: {ex.Message}");
                }
            }

            TextAsset asset = Resources.Load<TextAsset>(ResourcePathFor(token));
            if (asset == null)
            {
                return null; // absent config is normal for most bundles; silence is fine
            }

            return Load(asset.text);
        }
    }
}