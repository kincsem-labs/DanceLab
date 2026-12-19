#!/usr/bin/env python3
"""Compact runtime spring-rig converter for DanceLab (Lane B, P1 physics phase).

Converts the offline umadump chara_physics dump (~/umadump_repo/out/chara_physics,
14,293 read-only entries: 14,291 per-bundle Unity MonoBehaviour typetree JSONs plus
two empty extraction-failure lists) into ONE compact JSON per BODY/HEAD/TAIL FOLDER
BUNDLE -- the unit CostumeResolver resolves -- staged at dancelab_data/spring/<token>.json.

Runtime NEVER parses game archives, sqlite or this dump: only the compact JSONs are
shipped to (or read by) the player. Conversion stays offline by design.

--------------------------------------------------------------------------
SOURCE FORMAT (studied before designing; nothing below is invented)
--------------------------------------------------------------------------
Each source file is {"name": "<asset path>", "components": [monoBehaviourTypetree]}.
Asset path shape: 3d/chara/{body|head|tail}/{folder}/{clothes|flares|ikcols|extensions}/{leaf}
Five disjoint component shapes exist in the corpus (verified over all 14,291 files):

  cloth     springParam tree (_childElements, depth<=2) + collisionParam list +
            ConnectedBoneList + wind envelope + hip-move params. 8,980 files.
  flare     _boneCollisionParameters (per-bone-path collision volumes). 2,479 files.
  skirt     skirt control component (_centerBoneName, knee/ankle bones+radii,
            influence angles, OverrideCollisionList, _skirtBone pairs). 1,518 files.
  ikcol     ParameterArray (IK collider primitives) + IsHeightScale. 1,211 files.
  transform TargetDataArray (hem transform-process targets). 103 files.

Real source key spellings preserved (renamed only to short compact keys, mapped
1:1 below; NO field is renamed semantically):
  spring element: _boneName _stiffnessForce _dragForce _gravity _collisionRadius
    _needEnvCollision _collisionNameList _isLimit _limitAngleMin{x,y,z}
    _limitAngleMax{x,y,z} MoveSpringApplyRate _needSimulateEndBone (roots only;
    ABSENT on every child element in the corpus -- defaulted to 0, see DEFAULTS)
    _verticalWindRateSlow _horizontalWindRateSlow _verticalWindRateFast
    _horizontalWindRateFast _childElements[{...same...}]
  collider:       _collisionName _targetObjectName _isOtherTarget _offset{x,y,z}
    _offset2{x,y,z} _radius _distance _normal{x,y,z} _type (0=sphere, 2=capsule
    per spring_physics_semantics_decoded.md Q9 L543-558) _isInner
  connected:      Bone1 Bone2 Intensity IsFold
  wind envelope:  enableVerticalWind enableHorizontalWind centerWindAngleSlow/Fast
    verticalCycleSlow/Fast horizontalCycleSlow/Fast verticalAngleWidthSlow/Fast
    horizontalAngleWidthSlow/Fast
  hip move:       IsEnableHipMoveParam HipMoveInfluenceDistance
    HipMoveInfluenceMaxDistance UseCorrectScaleCalc
  skirt:          _isLongSkirt _centerBoneName _kneeLBoneName _kneeRBoneName
    _ankleLBoneName _ankleRBoneName _kneeColliderRadius _ankleColliderRadius
    _influenceAngle _influenceMaxAngle IsOffsetAngleTargetEndNode IsScaleCollision
    OverrideCollisionList[{CharaId,KneeCollisionSize,AnkleCollisionSize}]
    _skirtBone[{_rootBoneName,_childBoneName,_isCheckRightLeg,_isCheckLeftLeg,
    IsIgnoreRaceRun}]
  ikcol:          ParameterArray[{Type,LinkBoneName,Offset{x,y,z},SceneType,Param1}]
    IsHeightScale
  flare:          _boneCollisionParameters[{_targetBoneName(path),_collisions[
    {_type,_radius,_height,_center{x,y,z},_size{x,y,z},_direction}]}]
  transform:      TargetDataArray[{ProcessId,TargetTransformName,
    ValueParameterArray[],StringParameterArray[]}]

Fields that are NOT in the source corpus and are therefore NOT extracted:
  * BoneAxis / InitLocalRotation / InitBoneDistance / CIndex -- these live in the
    native 0x168 working record (cyspring_native_plugin_decoded.md L43-60) and are
    DERIVED FROM THE LIVE SKELETON at rig-build time. SpringRigBuilder computes
    them from real Transforms; the converter never invents values.
  * warmUpTime / is60fps / SuppressionLength / rate scalars -- controller-level
    serialized fields, not per-bundle data (grep over the whole corpus: absent).
    The output carries a `defaults` block with the DECODED defaults
    (SuppressionLength 1.0 default, warm-up fallback 1.0 s --
    spring_physics_semantics_decoded.md Q6/Q9) labelled provenance=decoded-defaults.
  * stiffnessForceRate/dragForceRate/gravityRate/windStrength/moveRate/... are
    per-frame globals supplied by SpringFrameInput (Lane A), not bundle data.

--------------------------------------------------------------------------
COMPACT OUTPUT SCHEMA (schema=1) -- one file per folder bundle
--------------------------------------------------------------------------
Filename token: <family>_<folder>  e.g. body_bdy1077_00.json, head_chr0001_00.json,
tail_tail0001_00.json. Family/folder come from the asset path (parts 2 and 3),
preserving the on-disk spelling (4-digit zero-padded body ids, as every installed
folder carries; meta_manifest confirms zero unpadded spellings).

{
  "schema": 1,
  "bundle": "3d/chara/body/bdy1077_00",        // folder bundle stem (asset-path form)
  "family": "body",                            // body | head | tail
  "runtimeKeys": [ "3d/chara/body/bdy1077_00/pfb_bdy1077_00", ... ],
                                               // CostumeResolver.BodyChoice.bundle
                                               // spellings that resolve here (see LOOKUP)
  "defaults": { "provenance": "decoded-defaults",
                "suppressionLength": 1.0, "warmUpTime": 1.0, "is60fps": 1 },
  "variants": [ {variant}, ... ]               // one per source bundle leaf
}

variant := {
  "kind": "cloth"|"skirt"|"ikcol"|"flare"|"transform",
  "name": "<leaf-derived variant key>",        // e.g. cloth00, bust0_cloth00,
                                               // 03_skirt00, 0_ikcol00, hair000_cloth00
  // cloth only:
  "bones": [ {bone}, ... ],                    // pre-order flatten of springParam trees
  "colliders": [ {collider}, ... ],
  "connected": [ {"b1":name,"b2":name,"i":intensity,"fold":0|1}, ... ],
  "wind": {8 envelope scalars, source names shortened 1:1},
  "hipMove": {4 scalars},
  // skirt only: "skirt": {...verbatim short keys...}
  // ikcol only:  "ikCols": [...], "ikHeightScale": 0|1
  // flare only:  "flares": [ {"tb":bonePath,"cs":[{...}]} ]
  // transform only: "transforms": [ {"pid":n,"tn":name,"vp":[...],"svs":[...]} ]
}

bone := {
  "nm": bone name (string, required),
  "par": parent index into this variant's bones (-1 = chain root),
  "stf": _stiffnessForce, "drf": _dragForce, "grav": _gravity,   // >= 0
  "cr": _collisionRadius,                                        // >= 0
  "enc": _needEnvCollision (0|1),
  "cnl": [_collisionNameList entries],   // faithful; unresolvable names stay listed
                                         // and SpringRigBuilder warns at build time
  "ci": [indices into this variant's colliders],  // resolved CIndex mapping;
                                         // positions parallel to surviving cnl names
  "lim": _isLimit (0|1), "amin": [x,y,z] _limitAngleMin, "amax": [x,y,z] _limitAngleMax,
  "msar": MoveSpringApplyRate, "esb": _needSimulateEndBone (0 when absent on children),
  "wnd": [vSlow, hSlow, vFast, hFast] wind rates
}

collider := {
  "nm": name, "tg": _targetObjectName, "ot": _isOtherTarget,
  "of": [x,y,z] _offset, "of2": [x,y,z] _offset2, "rd": _radius, "ds": _distance,
  "nrm": [x,y,z] _normal, "ty": _type (0=sphere|2=capsule), "inn": _isInner
}

LOOKUP RULE (runtime): CostumeResolver resolves BodyChoice.bundle as
"{folder}/{prefab}" (CostumeResolver.cs L98-L105 character-owned, L119-L133 shared
parameterised); RuntimeCastBuilder.FindBody spells folders zero-padded
(RuntimeCastBuilder.cs L504/L510/L521). Physics data in the game is attached per
FOLDER (every clothes/flares/ikcols/extensions asset lives under the body folder),
so the loader key is the FOLDER STEM: strip the trailing "/<prefab>" from
BodyChoice.bundle, giving e.g. "3d/chara/body/bdy1077_00" -> token
"body_bdy1077_00". runtimeKeys records every known prefab spelling for that folder
(bare + parameterised shared prefabs found via meta_manifest when provided) purely
for diagnostics/reverse lookup.

FLOAT POLICY: values are rounded to 6 decimals (float32 source noise removed;
relative error < 1e-6 on magnitudes <= 1e3, far below perceptible physics error).
Ints/flags stay ints. Nothing else is altered: field-for-field fidelity against the
source is asserted by tests/dancelab/test_spring_config_coverage.py.

USAGE
  python3 tools/physics_extract_dancelab.py --all [--report out.json]
  python3 tools/physics_extract_dancelab.py --only 'bdy1077_00,chr0001_00'
  python3 tools/physics_extract_dancelab.py --sample 48 --out /tmp/x
  python3 tools/physics_extract_dancelab.py --refresh --dry-run   # guarded dat hook

Optional live-dat refresh mirrors the old extractor's decrypt path
(~/umadump_repo/tools/chara_physics_extract.py: manifest + hkey_map + layer2_extract
decrypt + UnityPy typetree dump). EVERY dependency is existence-checked; when the
game install, UnityPy or the dump tools are missing the hook prints the reason and
returns without touching anything, so the repo works fully offline.
"""

import argparse
import json
import os
import random
import re
import sys
import time
from pathlib import Path

SCHEMA_VERSION = 1
DEFAULT_REPO = Path('/home/ebarleb/umadump_repo/out/chara_physics')
DEFAULT_OUT = Path(__file__).resolve().parent.parent / 'dancelab_data' / 'spring'
MANIFEST = Path('/home/ebarleb/umadump_repo/out/meta_manifest.json')
HKEY_MAP = Path('/home/ebarleb/umadump_repo/out/hkey_map.json')
UMADUMP_TOOLS = Path('/home/ebarleb/umadump/tools')
DAT_DIR = Path('/home/ebarleb/Umamusume/umamusume_Data/Persistent/dat')

# Decoded controller-level defaults (NOT per-bundle source data; see header).
DECODED_DEFAULTS = {
    'provenance': 'decoded-defaults',
    'suppressionLength': 1.0,   # spring_physics_semantics_decoded.md Q6 (ctor default 1.0f)
    'warmUpTime': 1.0,          # same doc Q9: warmUpTime ~= 0 -> fallback 1.0 s
    'is60fps': 1,               # 60 Hz authored timeline assumption for the player
}

FAMILY_RE = re.compile(r'^3d_chara_(body|head|tail)_(bdy\d{4}_\d{2}|chr\d{4}_\d{2}|tail\d{4}_\d{2})_'
                       r'(clothes|flares|ikcols|extensions)_.+\.json$')

FLOAT_KEYS = ()  # rounding is positional per shape below


def rnd(v, ndigits=6):
    """Round floats, keep ints/bools untouched."""
    if isinstance(v, bool):
        return int(v)
    if isinstance(v, float):
        r = round(v, ndigits)
        return int(r) if r == int(r) and abs(r) < 1e15 else r
    return v


def vec3(d, ndigits=6):
    if not isinstance(d, dict):
        return [0.0, 0.0, 0.0]
    return [rnd(d.get('x', 0.0), ndigits), rnd(d.get('y', 0.0), ndigits),
            rnd(d.get('z', 0.0), ndigits)]


# --------------------------------------------------------------------------
# component classification (five disjoint shapes, verified over full corpus)
# --------------------------------------------------------------------------

def classify(comp):
    keys = set(comp.keys())
    if keys & {'springParam', 'collisionParam', 'ConnectedBoneList'} or \
            'enableVerticalWind' in keys:
        return 'cloth'
    if '_boneCollisionParameters' in keys:
        return 'flare'
    if '_centerBoneName' in keys or '_skirtBone' in keys:
        return 'skirt'
    if 'ParameterArray' in keys:
        return 'ikcol'
    if 'TargetDataArray' in keys:
        return 'transform'
    return 'unknown'


# --------------------------------------------------------------------------
# cloth component -> compact variant payload
# --------------------------------------------------------------------------

WIND_ENV = [
    ('en', ('enableVerticalWind', 'enableHorizontalWind')),
    ('ca', ('centerWindAngleSlow', 'centerWindAngleFast')),
    ('cy', ('verticalCycleSlow', 'horizontalCycleSlow',
            'verticalCycleFast', 'horizontalCycleFast')),
    ('aw', ('verticalAngleWidthSlow', 'horizontalAngleWidthSlow',
            'verticalAngleWidthFast', 'horizontalAngleWidthFast')),
]
HIP_MOVE = [
    ('en', 'IsEnableHipMoveParam'),
    ('id', 'HipMoveInfluenceDistance'),
    ('md', 'HipMoveInfluenceMaxDistance'),
    ('uc', 'UseCorrectScaleCalc'),
]


def flatten_springs(sp_list, nd):
    """Pre-order DFS flatten of the springParam tree; returns list of (elem, parent_pos)."""
    out = []

    def walk(el, parent):
        pos = len(out)
        out.append((el, parent))
        for ce in el.get('_childElements') or []:
            walk(ce, pos)

    for sp in sp_list or []:
        walk(sp, -1)
    return out


def convert_cloth(comp, nd):
    collider_defs = []
    col_index = {}
    for cp in comp.get('collisionParam') or []:
        nm = cp.get('_collisionName', '')
        collider_defs.append({
            'nm': nm,
            'tg': cp.get('_targetObjectName', ''),
            'ot': int(cp.get('_isOtherTarget', 0) or 0),
            'of': vec3(cp.get('_offset'), nd),
            'of2': vec3(cp.get('_offset2'), nd),
            'rd': rnd(cp.get('_radius', 0.0), nd),
            'ds': rnd(cp.get('_distance', 0.0), nd),
            'nrm': vec3(cp.get('_normal'), nd),
            'ty': int(cp.get('_type', 0) or 0),
            'inn': int(cp.get('_isInner', 0) or 0),
        })
        if nm and nm not in col_index:
            col_index[nm] = len(collider_defs) - 1

    flat = flatten_springs(comp.get('springParam'), nd)
    bones = []
    unresolved_total = 0
    for el, parent in flat:
        cnl = list(el.get('_collisionNameList') or [])
        ci = []
        for n in cnl:
            idx = col_index.get(n)
            if idx is None:
                unresolved_total += 1  # cross-prefab reference: kept faithful, builder warns
            else:
                ci.append(idx)
        bones.append({
            'nm': el.get('_boneName', ''),
            'par': parent,
            'stf': rnd(el.get('_stiffnessForce', 0.0), nd),
            'drf': rnd(el.get('_dragForce', 0.0), nd),
            'grav': rnd(el.get('_gravity', 0.0), nd),
            'cr': rnd(el.get('_collisionRadius', 0.0), nd),
            'enc': int(el.get('_needEnvCollision', 0) or 0),
            'cnl': cnl,
            'ci': ci,
            'lim': int(el.get('_isLimit', 0) or 0),
            'amin': vec3(el.get('_limitAngleMin'), nd),
            'amax': vec3(el.get('_limitAngleMax'), nd),
            'msar': rnd(el.get('MoveSpringApplyRate', 1.0), nd),
            'esb': int(el.get('_needSimulateEndBone', 0) or 0),
            'wnd': [rnd(el.get('_verticalWindRateSlow', 0.0), nd),
                    rnd(el.get('_horizontalWindRateSlow', 0.0), nd),
                    rnd(el.get('_verticalWindRateFast', 0.0), nd),
                    rnd(el.get('_horizontalWindRateFast', 0.0), nd)],
        })

    connected = [{'b1': cb.get('Bone1', ''), 'b2': cb.get('Bone2', ''),
                  'i': rnd(cb.get('Intensity', 0.0), nd),
                  'fold': int(cb.get('IsFold', 0) or 0)}
                 for cb in comp.get('ConnectedBoneList') or []]

    wind = {}
    for short, names in WIND_ENV:
        vals = [rnd(comp.get(n, 0.0), nd) for n in names]
        wind[short] = vals[0] if len(vals) == 1 else vals
    hip = {}
    for short, name in HIP_MOVE:
        v = comp.get(name, 0)
        hip[short] = int(v) if isinstance(v, (int,)) and not isinstance(v, bool) else rnd(v, nd)

    return ({'bones': bones, 'colliders': collider_defs, 'connected': connected,
             'wind': wind, 'hipMove': hip},
            unresolved_total)


# --------------------------------------------------------------------------
# other component shapes
# --------------------------------------------------------------------------

def convert_skirt(comp, nd):
    return {'skirt': {
        'ls': int(comp.get('_isLongSkirt', 0) or 0),
        'cb': comp.get('_centerBoneName', ''),
        'klb': comp.get('_kneeLBoneName', ''), 'krb': comp.get('_kneeRBoneName', ''),
        'alb': comp.get('_ankleLBoneName', ''), 'arb': comp.get('_ankleRBoneName', ''),
        'krr': rnd(comp.get('_kneeColliderRadius', 0.0), nd),
        'arr': rnd(comp.get('_ankleColliderRadius', 0.0), nd),
        'ia': rnd(comp.get('_influenceAngle', 0.0), nd),
        'ima': rnd(comp.get('_influenceMaxAngle', 0.0), nd),
        'oa': int(comp.get('IsOffsetAngleTargetEndNode', 0) or 0),
        'sc': int(comp.get('IsScaleCollision', 0) or 0),
        # 'az' not 'as': 'as' is a C# keyword and SpringRigData binds by field name.
        'ocl': [{'cid': int(o.get('CharaId', 0) or 0),
                 'ks': rnd(o.get('KneeCollisionSize', 0.0), nd),
                 'az': rnd(o.get('AnkleCollisionSize', 0.0), nd)}
                for o in comp.get('OverrideCollisionList') or []],
        'sb': [{'rb': s.get('_rootBoneName', ''), 'ch': s.get('_childBoneName', ''),
                'lr': int(s.get('_isCheckRightLeg', 0) or 0),
                'll': int(s.get('_isCheckLeftLeg', 0) or 0),
                'ir': int(s.get('IsIgnoreRaceRun', 0) or 0)}
               for s in comp.get('_skirtBone') or []],
    }}


def convert_ikcol(comp, nd):
    cols = []
    for p in comp.get('ParameterArray') or []:
        cols.append({'t': int(p.get('Type', 0) or 0),
                     'bn': p.get('LinkBoneName', ''),
                     'of': vec3(p.get('Offset'), nd),
                     'st': int(p.get('SceneType', 0) or 0),
                     'p1': rnd(p.get('Param1', 0.0), nd)})
    return {'ikCols': cols, 'ikHeightScale': int(comp.get('IsHeightScale', 0) or 0)}


def convert_flare(comp, nd):
    out = []
    for bc in comp.get('_boneCollisionParameters') or []:
        cs = []
        for c in bc.get('_collisions') or []:
            cs.append({'ty': int(c.get('_type', 0) or 0),
                       'rd': rnd(c.get('_radius', 0.0), nd),
                       'ht': rnd(c.get('_height', 0.0), nd),
                       'ct': vec3(c.get('_center'), nd),
                       'sz': vec3(c.get('_size'), nd),
                       'dr': int(c.get('_direction', 0) or 0)})
        out.append({'tb': bc.get('_targetBoneName', ''), 'cs': cs})
    return {'flares': out}


def convert_transform(comp, nd):
    out = []
    for t in comp.get('TargetDataArray') or []:
        out.append({'pid': int(t.get('ProcessId', 0) or 0),
                    'tn': t.get('TargetTransformName', ''),
                    'vp': [rnd(v, nd) for v in t.get('ValueParameterArray') or []],
                    'svs': list(t.get('StringParameterArray') or [])})
    return {'transforms': out}


# --------------------------------------------------------------------------
# bundle assembly
# --------------------------------------------------------------------------

def variant_key(folder, leaf):
    for pre in ('pfb_', 'ast_'):
        stem = f'{pre}{folder}_'
        if leaf.startswith(stem):
            return leaf[len(stem):] or 'base'
        if leaf == f'{pre}{folder}':
            return 'base'
    return leaf  # anomaly: caller counts it


def bundle_token(family, folder):
    return f'{family}_{folder}'


def convert_source_file(path, nd=6):
    """Returns (group_key_parts, variant_dict, stats) or raises ValueError."""
    doc = json.loads(Path(path).read_text(encoding='utf-8'))
    name = doc.get('name', '')
    parts = name.split('/')
    if len(parts) < 6 or parts[0] != '3d' or parts[1] != 'chara':
        raise ValueError(f'unexpected asset path: {name!r}')
    family, folder, cat, leaf = parts[2], parts[3], parts[4], '/'.join(parts[5:])
    stats = {'unresolvedColliderRefs': 0, 'anomalyLeaves': 0}
    variants = []
    for comp in doc.get('components') or []:
        kind = classify(comp)
        if kind == 'unknown':
            raise ValueError(f'unclassifiable component in {name}')
        if kind == 'cloth':
            payload, unresolved = convert_cloth(comp, nd)
            stats['unresolvedColliderRefs'] += unresolved
            variants.append(dict(payload, kind='cloth', name=variant_key(folder, leaf)))
        elif kind == 'skirt':
            variants.append(dict(convert_skirt(comp, nd), kind='skirt',
                                 name=variant_key(folder, leaf)))
        elif kind == 'ikcol':
            variants.append(dict(convert_ikcol(comp, nd), kind='ikcol',
                                 name=variant_key(folder, leaf)))
        elif kind == 'flare':
            variants.append(dict(convert_flare(comp, nd), kind='flare',
                                 name=variant_key(folder, leaf)))
        else:
            variants.append(dict(convert_transform(comp, nd), kind='transform',
                                 name=variant_key(folder, leaf)))
    if variant_key(folder, leaf) == leaf:
        stats['anomalyLeaves'] += 1
    group = (family, folder, cat)
    return group, {'family': family, 'folder': folder, 'variants': variants}, stats, name


def assemble_bundle(group, per_file, runtime_keys):
    family, folder, _cat = group
    variants = []
    for _src, payload, _stats in per_file:
        variants.extend(payload['variants'])
    # stable, reproducible order: kind then name
    kind_order = {'cloth': 0, 'skirt': 1, 'ikcol': 2, 'flare': 3, 'transform': 4}
    variants.sort(key=lambda v: (kind_order.get(v['kind'], 9), v['name']))
    return {
        'schema': SCHEMA_VERSION,
        'bundle': f'3d/chara/{family}/{folder}',
        'family': family,
        'runtimeKeys': sorted(set(runtime_keys)),
        'defaults': dict(DECODED_DEFAULTS),
        'variants': variants,
    }


FAMILY_TOKEN_RE = re.compile(r'^3d/chara/(body|head|tail)/((?:bdy|chr|tail)\d{4}_\d{2})(/.*)?$')


def folder_stem_for(body_bundle_or_token):
    """Runtime lookup rule shared with SpringRigData.TokenForBodyBundle.

    CostumeResolver resolves BodyChoice.bundle as "{folder}/{prefab}" --
    character-owned ("3d/chara/body/bdy1077_00/pfb_bdy1077_00", CostumeResolver.cs
    L98-L105) or shared parameterised (".../pfb_bdy0002_00_03_1_162_1_84", L123).
    Physics data hangs off the FOLDER, so the loader key is the folder stem:
    "body_bdy1077_00". Idempotent on already-folded tokens; None when unrecognised.
    """
    if not body_bundle_or_token:
        return None
    m = FAMILY_TOKEN_RE.match(body_bundle_or_token.strip())
    if m:
        return f"{m.group(1)}_{m.group(2)}"
    if re.match(r'^(body|head|tail)_', body_bundle_or_token):
        return body_bundle_or_token  # already a token
    return None


def runtime_keys_for(family, folder, manifest_names=None):
    """Prefab spellings that resolve to this folder's physics data.

    Character-owned resolver form (CostumeResolver.cs L72/L99/L102) and the shared
    parameterised form (L123) both hang off the folder; when the meta manifest is
    available every real bare prefab spelling under the folder is listed (gather
    guarantees no category segment), otherwise the canonical bare prefab is
    synthesised from the resolver spelling rules: pfb_{folder}.
    """
    keys = {f'3d/chara/{family}/{folder}/pfb_{folder}'}
    if manifest_names:
        keys.update(manifest_names)
    return sorted(keys)


# --------------------------------------------------------------------------
# validation (used by --selfcheck and by tests; independent of conversion bugs)
# --------------------------------------------------------------------------

REQUIRED_VARIANT_KEYS = {
    'cloth': ('bones', 'colliders', 'connected', 'wind', 'hipMove'),
    'skirt': ('skirt',),
    'ikcol': ('ikCols', 'ikHeightScale'),
    'flare': ('flares',),
    'transform': ('transforms',),
}


def validate_bundle(doc):
    """Return a list of error strings; empty list == valid schema-1 document."""
    errs = []
    if not isinstance(doc, dict):
        return ['document is not an object']
    if doc.get('schema') != SCHEMA_VERSION:
        errs.append(f'schema != {SCHEMA_VERSION}: {doc.get("schema")!r}')
    bundle = doc.get('bundle')
    if not isinstance(bundle, str) or not bundle.startswith('3d/chara/'):
        errs.append(f'bad bundle stem: {bundle!r}')
    if doc.get('family') not in ('body', 'head', 'tail'):
        errs.append(f'bad family: {doc.get("family")!r}')
    variants = doc.get('variants')
    if not isinstance(variants, list) or not variants:
        errs.append('variants missing or empty')
        return errs
    seen_names = set()
    for vi, v in enumerate(variants):
        kind = v.get('kind')
        name = v.get('name')
        if not isinstance(name, str) or not name:
            errs.append(f'variant[{vi}]: missing name')
        elif (kind, name) in seen_names:
            errs.append(f'variant[{vi}]: duplicate (kind,name) {kind}/{name}')
        seen_names.add((kind, name))
        if kind not in REQUIRED_VARIANT_KEYS:
            errs.append(f'variant[{vi}] ({name}): unknown kind {kind!r}')
            continue
        for req in REQUIRED_VARIANT_KEYS[kind]:
            if req not in v:
                errs.append(f'variant[{vi}] ({name}): missing {req}')
        if kind == 'cloth':
            errs.extend(_validate_cloth(v, vi, name))
        elif kind == 'skirt':
            s = v.get('skirt')
            if isinstance(s, dict):
                for k in ('ls', 'cb', 'krr', 'arr', 'ia', 'ima'):
                    if k not in s:
                        errs.append(f'variant[{vi}] ({name}): skirt missing {k}')
                if s.get('krr', 0) < 0 or s.get('arr', 0) < 0:
                    errs.append(f'variant[{vi}] ({name}): negative skirt radius')
        elif kind == 'ikcol':
            for c in v.get('ikCols') or []:
                if c.get('p1', 0) < 0:
                    errs.append(f'variant[{vi}] ({name}): negative ikcol Param1')
                if not c.get('bn'):
                    errs.append(f'variant[{vi}] ({name}): ikcol missing LinkBoneName')
        elif kind == 'flare':
            for f in v.get('flares') or []:
                if not f.get('tb'):
                    errs.append(f'variant[{vi}] ({name}): flare missing target bone')
                for c in f.get('cs') or []:
                    # Types 0/1/2 only. Type 1 = plane EXISTS in real data
                    # (260 flare rows, 119 cloth collider rows, full-corpus
                    # census) but is compiled out of the shipped native dispatch
                    # (spring_physics_semantics_decoded.md Q9 L547-549), so it is
                    # carried faithfully and ignored by solvers. Negative flare
                    # _radius also occurs in source (10 rows) and is preserved,
                    # NOT rejected -- faithfulness beats tidy schemas.
                    if c.get('ty') not in (0, 1, 2):
                        errs.append(f'variant[{vi}] ({name}): flare type {c.get("ty")} not 0/1/2')
        elif kind == 'transform':
            for t in v.get('transforms') or []:
                # Faithfulness exception: exactly one corpus-wide row (bdy1031_02)
                # ships an EMPTY TargetTransformName placeholder in the game data.
                # It is kept verbatim; readers must skip empty targets, never crash.
                for k in ('pid', 'tn', 'vp', 'svs'):
                    if k not in t:
                        errs.append(f'variant[{vi}] ({name}): transform row missing {k}')
    return errs


def _validate_cloth(v, vi, name):
    errs = []
    bones = v.get('bones') or []
    colliders = v.get('colliders') or []
    nb = len(bones)
    nc = len(colliders)
    for ci, c in enumerate(colliders):
        for k in ('nm', 'tg', 'ot', 'of', 'of2', 'rd', 'ds', 'nrm', 'ty', 'inn'):
            if k not in c:
                errs.append(f'variant[{vi}] ({name}) collider[{ci}]: missing {k}')
        if c.get('rd', 0) < 0:
            errs.append(f'variant[{vi}] ({name}) collider[{ci}]: negative radius')
        # 0=sphere, 1=plane (compiled out natively, carried faithfully), 2=capsule.
        if c.get('ty') not in (0, 1, 2):
            errs.append(f'variant[{vi}] ({name}) collider[{ci}]: type {c.get("ty")} not 0/1/2')
        if not c.get('nm'):
            errs.append(f'variant[{vi}] ({name}) collider[{ci}]: missing name')
    roots = 0
    for bi, b in enumerate(bones):
        tag = f'variant[{vi}] ({name}) bone[{bi}]'
        for k in ('nm', 'par', 'stf', 'drf', 'grav', 'cr', 'enc', 'cnl', 'ci',
                  'lim', 'amin', 'amax', 'msar', 'esb', 'wnd'):
            if k not in b:
                errs.append(f'{tag}: missing {k}')
                continue
        if not isinstance(b['nm'], str) or not b['nm']:
            errs.append(f'{tag}: missing name')
        par = b['par']
        if not isinstance(par, int):
            errs.append(f'{tag}: par not int')
        elif par == -1:
            roots += 1
        elif not (0 <= par < bi):
            # pre-order flatten guarantees parent precedes child
            errs.append(f'{tag}: par {par} out of range (must be -1 or < {bi})')
        for fk in ('stf', 'drf', 'grav', 'cr', 'msar'):
            val = b[fk]
            if not isinstance(val, (int, float)) or val < 0:
                errs.append(f'{tag}: {fk} must be >= 0, got {val!r}')
        if len(b.get('amin') or []) != 3 or len(b.get('amax') or []) != 3:
            errs.append(f'{tag}: limit angles must be 3-vectors')
        if len(b.get('wnd') or []) != 4:
            errs.append(f'{tag}: wnd must have 4 rates')
        for idx in b.get('ci') or []:
            if not isinstance(idx, int) or not (0 <= idx < nc):
                errs.append(f'{tag}: collider index {idx} out of range (n={nc})')
        if b.get('enc') not in (0, 1) or b.get('lim') not in (0, 1) or b.get('esb') not in (0, 1):
            errs.append(f'{tag}: flag not 0/1')
    if roots == 0 and bones:
        errs.append(f'variant[{vi}] ({name}): spring forest has no root')
    for conn in v.get('connected') or []:
        if not conn.get('b1') or not conn.get('b2'):
            errs.append(f'variant[{vi}] ({name}): connected pair missing bone name')
        if conn.get('i', 0) < 0:
            errs.append(f'variant[{vi}] ({name}): negative connection intensity')
        if conn.get('fold') not in (0, 1):
            errs.append(f'variant[{vi}] ({name}): IsFold not 0/1')
    wind = v.get('wind') or {}
    for k, ln in (('en', 2), ('ca', 2), ('cy', 4), ('aw', 4)):
        got = wind.get(k)
        if not isinstance(got, list) or len(got) != ln:
            errs.append(f'variant[{vi}] ({name}): wind.{k} must be a {ln}-vector')
    hip = v.get('hipMove') or {}
    for k in ('en', 'id', 'md', 'uc'):
        if k not in hip:
            errs.append(f'variant[{vi}] ({name}): hipMove missing {k}')
    return errs


# --------------------------------------------------------------------------
# live-dat refresh hook (fully guarded; mirrors the old extractor's decrypt path)
# --------------------------------------------------------------------------

def refresh_hook(bundles, dry_run):
    """Attempt a fresh dump for the selected bundles straight from the game dat.

    Every dependency is existence-checked (dat dir, hkey_map, meta_manifest,
    layer2_extract tools, UnityPy import). Anything missing -> print reason and
    return False WITHOUT side effects, so the repo works without the game install.
    """
    reasons = []
    if not DAT_DIR.is_dir():
        reasons.append(f'game dat dir missing: {DAT_DIR}')
    if not HKEY_MAP.is_file():
        reasons.append(f'hkey map missing: {HKEY_MAP}')
    if not MANIFEST.is_file():
        reasons.append(f'meta manifest missing: {MANIFEST}')
    if not (UMADUMP_TOOLS / 'layer2_extract.py').is_file():
        reasons.append(f'umadump tools missing: {UMADUMP_TOOLS}')
    try:
        import UnityPy  # noqa: F401
    except ImportError:
        reasons.append('UnityPy not importable in this interpreter')
    if reasons:
        print('[refresh] SKIPPED (guarded): ' + '; '.join(reasons))
        return False
    if dry_run:
        print(f'[refresh] dry-run: all dependencies present; would re-dump '
              f'{len(bundles)} bundle(s) via manifest+hkey decrypt.')
        return True
    # Real refresh path (exercised only on a machine with the full umadump stack).
    sys.path.insert(0, str(UMADUMP_TOOLS))
    from layer2_extract import decrypt, load_key_map  # type: ignore
    import UnityPy  # type: ignore
    UnityPy.config.FALLBACK_UNITY_VERSION = '2022.3.62f1'
    hkey = json.loads(HKEY_MAP.read_text())
    mf = json.loads(MANIFEST.read_text())
    wanted = set(bundles)
    done = 0
    for ent in mf:
        n = ent.get('name') or ''
        p = n.split('/')
        if len(p) < 6:
            continue
        folder = p[3]
        if folder not in wanted:
            continue
        out = DEFAULT_OUT.parent / 'raw' / (n.replace('/', '_') + '.json')
        if out.exists():
            done += 1
            continue
        raw = (DAT_DIR / ent['url'][:2] / ent['url']).read_bytes()
        blob = decrypt(raw, hkey.get(ent['url'], 0))
        tmp = Path('/tmp/dancelab_refresh.bundle')
        tmp.write_bytes(blob)
        env = UnityPy.load(str(tmp))
        monos = []
        for o in env.objects:
            if o.type.name == 'MonoBehaviour':
                td = o.read_typetree()
                ks = set(td.keys())
                if ks & {'collisionParam', 'springParam', 'ConnectedBoneList',
                         'TargetDataArray', 'ParameterArray', '_boneCollisionParameters'}:
                    monos.append(td)
        if monos:
            out.parent.mkdir(parents=True, exist_ok=True)
            out.write_text(json.dumps({'name': n, 'components': monos},
                                      ensure_ascii=False))
            done += 1
    print(f'[refresh] re-dumped {done} bundle file(s) into {out.parent.parent}')
    return True


# --------------------------------------------------------------------------
# corpus scanning / driver
# --------------------------------------------------------------------------

def scan_corpus(src):
    """Yield (filename, family, folder, cat) for every corpus file.

    Filename encodes the asset path unambiguously (verified against the in-file
    'name' field for the full corpus during development); this keeps grouping
    memory-bounded -- no 203 MB of parsed docs held at once.
    """
    src = Path(src)
    pat = FAMILY_RE
    bad = []
    for fn in sorted(os.listdir(src)):
        if not fn.startswith('3d_chara_'):
            continue  # fails.json / fails_tailsweep.json and friends
        m = pat.match(fn)
        if not m:
            bad.append(fn)
            continue
        yield fn, m.group(1), m.group(2), m.group(3)
    if bad:
        print(f'[scan] WARNING: {len(bad)} unrecognised filename(s), e.g. {bad[:3]}',
              file=sys.stderr)


def gather_manifest_prefixes(manifest_path, wanted_folders):
    """folder -> set of bare prefab leaf spellings under it (diagnostic runtimeKeys)."""
    out = {}
    if not Path(manifest_path).is_file():
        return out
    try:
        mf = json.loads(Path(manifest_path).read_text())
    except Exception:
        return out
    prefix_of = {(fam, fol): f'3d/chara/{fam}/{fol}/pfb_'
                 for (fam, fol) in wanted_folders}
    group_of = {pref: key for key, pref in prefix_of.items()}
    for ent in mf:
        n = ent.get('name') if isinstance(ent, dict) else None
        if not n:
            continue
        for pref, key in group_of.items():
            if n.startswith(pref):
                rest = n[len(pref):]
                if '/' not in rest:  # direct child only; categories sit deeper
                    out.setdefault(key, set()).add(n)
    return out


def convert_selection(src, out_dir, groups_wanted, nd=6, manifest_path=MANIFEST,
                      collect_stats=None):
    """Convert every corpus file belonging to the wanted (family,folder) groups."""
    src = Path(src)
    out_dir = Path(out_dir)
    out_dir.mkdir(parents=True, exist_ok=True)
    by_group = {}
    scanned = skipped_noncorpus = 0
    for fn, family, folder, cat in scan_corpus(src):
        scanned += 1
        if groups_wanted is not None and (family, folder) not in groups_wanted:
            skipped_noncorpus += 1
            continue
        by_group.setdefault((family, folder), []).append(fn)

    manifest_pref = {}
    if groups_wanted:
        manifest_pref = gather_manifest_prefixes(manifest_path, groups_wanted)

    results = {'bundles': 0, 'files': 0, 'errors': [], 'bytes': {},
               'records': {'springs': 0, 'colliders': 0, 'connected': 0,
                           'skirtVariants': 0, 'ikcolVariants': 0,
                           'flareVariants': 0, 'transformVariants': 0},
               'unresolvedColliderRefs': 0, 'anomalyLeaves': 0}
    t0 = time.time()
    for (family, folder), files in sorted(by_group.items()):
        per_file = []
        agg_unresolved = 0
        agg_anomaly = 0
        for fn in files:
            try:
                group, payload, stats, _name = convert_source_file(src / fn, nd)
            except Exception as ex:  # keep going; report honestly
                results['errors'].append(f'{fn}: {type(ex).__name__}: {ex}')
                continue
            # the filename-derived grouping key must agree with the in-file asset
            # path, or variants would land in the wrong bundle silently
            if (group[0], group[1]) != (family, folder):
                results['errors'].append(
                    f'{fn}: path mismatch filename={family}/{folder} '
                    f'asset={group[0]}/{group[1]}')
                continue
            per_file.append((fn, payload, stats))
            agg_unresolved += stats['unresolvedColliderRefs']
            agg_anomaly += stats['anomalyLeaves']
            results['files'] += 1
        if not per_file:
            continue
        rkeys = runtime_keys_for(family, folder,
                                 sorted(manifest_pref.get((family, folder), ())) or None)
        doc = assemble_bundle((family, folder, None), per_file, rkeys)
        errs = validate_bundle(doc)
        if errs:
            results['errors'].extend(f'{family}_{folder}: SELF-CHECK: {e}' for e in errs[:5])
            continue
        token = bundle_token(family, folder)
        text = json.dumps(doc, separators=(',', ':'), ensure_ascii=False)
        (out_dir / f'{token}.json').write_text(text, encoding='utf-8')
        results['bundles'] += 1
        results['bytes'][token] = len(text.encode('utf-8'))
        results['unresolvedColliderRefs'] += agg_unresolved
        results['anomalyLeaves'] += agg_anomaly
        for _fn, payload, _st in per_file:
            for v in payload['variants']:
                if v['kind'] == 'cloth':
                    results['records']['springs'] += len(v.get('bones') or [])
                    results['records']['colliders'] += len(v.get('colliders') or [])
                    results['records']['connected'] += len(v.get('connected') or [])
                elif v['kind'] == 'skirt':
                    results['records']['skirtVariants'] += 1
                elif v['kind'] == 'ikcol':
                    results['records']['ikcolVariants'] += 1
                elif v['kind'] == 'flare':
                    results['records']['flareVariants'] += 1
                elif v['kind'] == 'transform':
                    results['records']['transformVariants'] += 1
        if collect_stats is not None:
            collect_stats(token, results['bytes'][token])
    results['seconds'] = round(time.time() - t0, 1)
    results['scanned'] = scanned
    results['skipped_not_selected'] = skipped_noncorpus
    return results


def pick_sample(src, n, seed=20261218, forced=()):
    """Deterministic stratified sample: forced folders first, then a seeded
    spread across families/categories for reproducible test coverage."""
    seen = {}
    for fn, family, folder, cat in scan_corpus(src):
        seen.setdefault((family, folder), set()).add(cat)
    all_groups = sorted(seen)
    picked = [g for g in all_groups if g[1] in forced]
    rest = [g for g in all_groups if g not in picked]
    rng = random.Random(seed)
    # stratify: interleave families so small families (tail) are never starved
    by_fam = {}
    for g in rest:
        by_fam.setdefault(g[0], []).append(g)
    while len(picked) < min(n, len(all_groups)) and any(by_fam.values()):
        for fam in sorted(by_fam):
            if by_fam[fam] and len(picked) < n:
                picked.append(by_fam[fam].pop(rng.randrange(len(by_fam[fam]))))
    return picked, seen


TEST_CAST_FOLDERS = tuple(
    f'bdy{k}_00' for k in (1077, 1033, 1015, 1058, 1006,   # songs 1081 cast
                           1021, 1017, 1016, 1013, 1004))  # songs 1048 cast


def main(argv=None):
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument('--src', default=str(DEFAULT_REPO),
                    help='read-only chara_physics dump dir')
    ap.add_argument('--out', default=str(DEFAULT_OUT),
                    help='staged output tree (dancelab_data/spring)')
    ap.add_argument('--all', action='store_true', help='convert every folder bundle')
    ap.add_argument('--only', default='',
                    help='comma-separated folder stems to convert (e.g. bdy1077_00)')
    ap.add_argument('--sample', type=int, default=0,
                    help='deterministic stratified sample of N bundles (test-cast first)')
    ap.add_argument('--float-round', type=int, default=6)
    ap.add_argument('--manifest', default=str(MANIFEST),
                    help='meta manifest for runtimeKeys enrichment (optional)')
    ap.add_argument('--report', default='',
                    help='write a coverage report JSON here')
    ap.add_argument('--refresh', action='store_true',
                    help='try a live-dat re-dump first (guarded; no-op offline)')
    ap.add_argument('--dry-run', action='store_true')
    args = ap.parse_args(argv)

    src = Path(args.src)
    if not src.is_dir():
        print(f'SRC MISSING: {src} -- nothing to convert.', file=sys.stderr)
        return 2

    groups_wanted = None
    if args.only.strip():
        folders = {s.strip() for s in args.only.split(',') if s.strip()}
        found = {(fam, fol) for _fn, fam, fol, _c in scan_corpus(src) if fol in folders}
        missing = folders - {fol for _f, fol in found}
        if missing:
            print(f'WARNING: folders not in corpus: {sorted(missing)}', file=sys.stderr)
        groups_wanted = found
    elif args.sample > 0:
        picked, _seen = pick_sample(src, args.sample, forced=TEST_CAST_FOLDERS)
        groups_wanted = set(picked)
        print(f'[sample] selected {len(groups_wanted)} bundles '
              f'(test-cast forced first, seed 20261218)')
    elif not args.all:
        ap.error('choose --all, --only, or --sample N')

    if args.refresh:
        wanted = sorted({fol for _f, fol in (groups_wanted or set())}) or None
        refresh_hook(wanted or [], args.dry_run)

    sizes = {}
    res = convert_selection(src, args.out, groups_wanted, nd=args.float_round,
                            manifest_path=args.manifest,
                            collect_stats=lambda t, n: sizes.setdefault(t, n))

    if res['bytes']:
        mx = max(res['bytes'].items(), key=lambda kv: kv[1])
        avg = sum(res['bytes'].values()) // len(res['bytes'])
        over = [t for t, n in res['bytes'].items() if n > 200 * 1024]
    else:
        mx = avg = 0
        over = []
    summary = {
        'schema': SCHEMA_VERSION,
        'src': str(src),
        'out': str(args.out),
        'selection': ('all' if args.all else
                      'only' if args.only.strip() else f'sample{args.sample}'),
        'convertedBundles': res['bundles'],
        'convertedSourceFiles': res['files'],
        'scannedCorpusFiles': res['scanned'],
        'records': res['records'],
        'unresolvedColliderRefsKeptFaithful': res['unresolvedColliderRefs'],
        'anomalyLeaves': res['anomalyLeaves'],
        'sizeBytes': {'total': sum(res['bytes'].values()), 'avg': avg,
                      'max': mx, 'over200KB': over},
        'errors': res['errors'],
        'seconds': res['seconds'],
        'note': ('Corpus baseline: 14,293 dump entries = 14,291 config files + '
                 'fails.json + fails_tailsweep.json (both empty). runtimeKeys are '
                 'diagnostic; loader key is the folder stem (see module header).'),
    }
    print(json.dumps(summary, indent=1)[:4000])
    if args.report:
        Path(args.report).write_text(json.dumps(summary, indent=1), encoding='utf-8')
        print(f'report written: {args.report}')
    return 0 if not res['errors'] else 1


if __name__ == '__main__':
    sys.exit(main())