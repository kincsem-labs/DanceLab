// generated from the game's own typetree node dump: field names, types and
// order match the serialized format exactly, so bundle data binds with no
// extraction step.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Gallop.Live.Cutt
{
    [Serializable]
    public class LiveTimelineKeyCameraMotionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCameraMotionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCameraMotionData
    {
        public int frame;
        public int attribute;
        public byte IsEnable;
        public int MotionType;
        public UnityEngine.Object Clip;
        public float MotionHeadTime;
        public float PlaySpeed;
        public int CharaRelativeBase;
        public int CharaRelativeParts;
        public Vector3f Offset;
        public Vector3f CharaPos;
    }
    [Serializable]
    public class LiveTimelineCharaMotSeqData
    {
        public LiveTimelineKeyCharaMotionSeqDataList keys;
        public byte _existsOverrideSystemTextMotion;
        public byte _existsRunModeKey;
        public RandomEntrySystemTextGroup[] _randomEntrySystemTextGroupArray;
    }
    [Serializable]
    public class LiveTimelineKeyCharaMotionSeqDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCharaMotionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCharaMotionData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public string motionName;
        public string motionName2;
        public string motionName3;
        public UnityEngine.Object clip;
        public UnityEngine.Object clip2;
        public UnityEngine.Object clip3;
        public SwapMotionData[] SwapMotionDataArray;
        public int overrideMotionSysTextId;
        public byte _useRandomMotionSystemText;
        public int _randomMotionGroupIndex;
        public byte useOverrideMotionFacial;
        public byte UseSecondMotion;
        public byte EyeTraceSmoothness;
        public int motionHeadFrame;
        public int playFrameLength;
        public float playSpeed;
        public byte loop;
        public byte _isTimescaleDisabled;
        public byte isMotionHeadFrameAll;
        public vector[] motionHeadFrameSeparetes;
        public byte _isUseRunMode;
        public float _runModeMotionSpeed;
        public float _runModeBlendRate;
        public byte _isUsePrevAnimationTime;
        public byte _isCancelX;
        public byte _isCancelY;
        public byte _isCancelZ;
        public float _cancelRate;
        public byte _isCancelScaleAveragePos;
        public int _cancelOffsetCheckTarget;
        public Vector3f _cancelFixPos;
    }
    [Serializable]
    public class SwapMotionData
    {
        public int TargetMotion;
        public int TargetOrder;
        public byte ActiveCharaId;
        public int CharaId;
        public byte ActiveDressId;
        public int DressId;
        public int DressCondition;
        public string SwapMotionName;
        public AndConditionData[] AndConditionDataArray;
    }
    [Serializable]
    public class LiveTimelineKeyTailMotionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyTailMotionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyTailMotionData
    {
        public int frame;
        public int attribute;
        public byte UseTailRandomMotion;
        public int MotionIndex;
        public float PlaySpeed;
        public byte IsTimescaleDisabled;
    }
    [Serializable]
    public class LiveTimelineKeyCharaMotionNoiseDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCharaMotionNoiseData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCharaMotionNoiseData
    {
        public int frame;
        public int attribute;
        public float sideChrMotNoiseBaseBias;
        public float sideChrMotNoiseRange;
        public float sideChrMotNoiseFrequency;
        public float backChrMotNoiseBaseBias;
        public float backChrMotNoiseRange;
        public float backChrMotNoiseFrequency;
        public byte isNegativeCheck;
        public vector[] cySpringGravityScaleType;
        public vector[] cySpringGravityScale;
        public vector[] cySpringGravityScaleBoneName;
        public vector[] cySpringExpressionKneeCollisionRadius;
        public vector[] cySpringExpressionAnkleCollisionRadius;
        public vector[] cySpringExpressionInfluenceAngle;
        public vector[] cySpringExpressionInfluenceMaxAngle;
    }
    [Serializable]
    public class LiveTimelineMiniCharaMotionData
    {
        public LiveTimelineKeyMiniCharaMotionDataList keys;
        public int _index;
    }
    [Serializable]
    public class LiveTimelineKeyMiniCharaMotionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMiniCharaMotionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMiniCharaMotionData
    {
        public int frame;
        public int attribute;
        public UnityEngine.Object BodyAnimationClip;
        public int BodyHeadFrame;
        public float BodyPlaySpeed;
        public UnityEngine.Object FacialDrivenKeyAnimation;
        public int FacialHeadFrame;
        public float FacialPlaySpeed;
        public UnityEngine.Object EarDrivenKeyAnimation;
        public int EarHeadFrame;
        public float EarPlaySpeed;
        public UnityEngine.Object PositionAnimationClip;
        public int PositionHeadFrame;
        public float PositionPlaySpeed;
        public byte Loop;
    }
}
