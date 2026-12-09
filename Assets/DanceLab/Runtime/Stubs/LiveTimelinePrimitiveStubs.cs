// generated from the game's own typetree node dump: field names, types and
// order match the serialized format exactly, so bundle data binds with no
// extraction step.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Gallop.Live.Cutt
{
    [Serializable]
    public class AnimationCurve
    {
        public Keyframe[] m_Curve;
        public int m_PreInfinity;
        public int m_PostInfinity;
        public int m_RotationOrder;
    }
    [Serializable]
    public class vector
    {
    }
    [Serializable]
    public class Keyframe
    {
        public float time;
        public float value;
        public float inSlope;
        public float outSlope;
        public int weightedMode;
        public float inWeight;
        public float outWeight;
    }
    [Serializable]
    public class Vector3f
    {
        public float x;
        public float y;
        public float z;
    }
    [Serializable]
    public class ColorRGBA
    {
        public float r;
        public float g;
        public float b;
        public float a;
    }
    [Serializable]
    public class EventData
    {
        public int eventId;
        public string serializedParamter;
    }
    [Serializable]
    public class AndConditionData
    {
        public int TargetOrder;
        public byte ActiveCharaId;
        public int CharaId;
        public byte ActiveDressId;
        public int DressId;
        public int DressCondition;
    }
    [Serializable]
    public class RandomEntrySystemTextGroup
    {
    }
    [Serializable]
    public class Vector2f
    {
        public float x;
        public float y;
    }
    [Serializable]
    public class ChangeUVSetting
    {
        public byte IsChangeUVSetting;
        public int DispID;
        public ChangeUVSettingCondition[] ConditionArray;
    }
    [Serializable]
    public class ChangeUVSettingCondition
    {
        public byte IsCheck;
        public int CharaId;
        public int DressId;
    }
    [Serializable]
    public class int2_storage
    {
        public int x;
        public int y;
    }
    [Serializable]
    public class SourceData
    {
        public int _sourceType;
        public int _targetIndex;
        public string _nodeName;
        public float _weight;
        public int _propId;
    }
    [Serializable]
    public class FacialPartsData
    {
        public int FacialPartsId;
        public int WeightPer;
    }
    [Serializable]
    public class Vector4f
    {
        public float x;
        public float y;
        public float z;
        public float w;
    }
    [Serializable]
    public class TeardropConfig
    {
        public int teardropIndex;
        public int teardropSlot;
        public byte isReversed;
        public float Alpha;
        public float Speed;
        public ColorRGBA Color;
    }
    [Serializable]
    public class GameObjectIdentifierInHierarchy
    {
        public string _hierarchyPath;
    }
    [Serializable]
    public class ParticleParam
    {
        public string ObjectName;
        public int ObjectNameHash;
        public byte IsEnabled;
        public float MainDuration;
        public byte MainLooping;
        public byte IsUpdateMainSimulationSpace;
        public byte IsSetAllMainSimulationSpace;
        public int MainSimulationSpace;
        public ColorRGBA MainStartColorMin;
        public ColorRGBA MainStartColorMax;
        public float EmissionRateOverTimeMultiplier;
        public Vector3f ShapeScale;
        public byte IsUpdateRandomSeed;
        public byte IsSetAllRandomSeed;
        public int RandomSeed;
    }
    [Serializable]
    public class CharaFootGroundData
    {
        public TargetInfo[] _targetInfoArray;
        public float _effectDuration;
        public float _effectScaleMax;
        public AnimationCurve _effectScaleCurveByVelocity;
    }
    [Serializable]
    public class FootInfo
    {
        public Vector3f _offset;
        public Vector3f _direction;
        public float _releaseDistance;
    }
    [Serializable]
    public class CharacterNodeData
    {
        public KeyVector3 HeadRotateOffset;
        public KeyVector3 NeckRotateOffset;
        public KeyVector3 ChestRotateOffset;
        public KeyVector3 SpineRotateOffset;
        public KeyVector3 WaistRotateOffset;
        public NameNodeParam[] NameNodeParamArray;
    }
    [Serializable]
    public class KeyVector3
    {
        public byte _isValid;
        public Vector3f _value;
    }
    [Serializable]
    public class NameNodeParam
    {
        public string Name;
        public int NameHash;
        public Vector3f Position;
        public Quaternionf Rotation;
        public Vector3f Scale;
        public byte AddTransformPosition;
        public byte AddTransformRotation;
        public byte AddTransformScale;
    }
    [Serializable]
    public class Quaternionf
    {
        public float x;
        public float y;
        public float z;
        public float w;
    }
    [Serializable]
    public class BitField
    {
        public uint m_Bits;
    }
    [Serializable]
    public class AnimationData
    {
        public int TextureId;
        public int DivisionNumberX;
        public int DivisionNumberY;
        public int MaxCut;
        public float AnimationTime;
        public Vector2f ScaleUV;
        public Vector2f OffsetUV;
    }
    [Serializable]
    public class CySpringWindParam
    {
        public byte _isEnableVertical;
        public byte _isEnableHorizontal;
        public float _verticalCycle;
        public float _horizontalCycle;
        public float _verticalAngleWidth;
        public float _horizontalAngleWidth;
        public int _partsMask;
        public float[] _powerScaleArray;
        public Vector3f _direction;
        public Vector3f _right;
        public byte _isLocalDirection;
    }
    [Serializable]
    public class TimelineCharaPartsData
    {
        public string _rendererName;
        public int _rendererHash;
        public byte IsVisible;
    }
    [Serializable]
    public class OverrideCueIdData
    {
        public int Type;
        public int TargetId;
        public int OverrideCueIdId;
    }
}
