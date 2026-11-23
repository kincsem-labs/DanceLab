// generated from the game's own typetree node dump: field names, types and
// order match the serialized format exactly, so bundle data binds with no
// extraction step.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Gallop.Live.Cutt
{
    [Serializable]
    public class LiveTimelineKeyTimescaleDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyTimescaleData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyTimescaleData
    {
        public int frame;
        public int attribute;
        public float Timescale;
    }
    [Serializable]
    public class LiveTimelineKeyLipSyncDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyLipSyncData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyLipSyncData
    {
        public int frame;
        public int attribute;
        public int facialId;
        public int weight;
        public int speed;
        public int time;
        public FacialPartsData[] facialPartsDataArray;
        public int interpolateType;
        public int character;
        public SongPartVariationLipSyncTarget[] SongPartVariationTargetFlagList;
    }
    [Serializable]
    public class SongPartVariationLipSyncTarget
    {
        public int SongPartVariationId;
        public int PositionFlag;
    }
    [Serializable]
    public class LiveTimelineKeyLipSyncPatternRangeDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyLipSyncPatternRangeData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyLipSyncPatternRangeData
    {
        public int frame;
        public int attribute;
        public int RangeActionType;
        public int RangeIndex;
        public int CharacterFlag;
    }
    [Serializable]
    public class LiveTimelineLipSyncPatternData
    {
        public LiveTimelineKeyLipSyncPatternDataList keys;
        public int _patternId;
        public byte _applyVariation;
        public int _variationId;
    }
    [Serializable]
    public class LiveTimelineKeyLipSyncPatternDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyLipSyncPatternData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyLipSyncPatternData
    {
        public int frame;
        public int attribute;
        public int facialId;
        public int weight;
        public int speed;
        public int time;
        public FacialPartsData[] facialPartsDataArray;
        public int interpolateType;
    }
    [Serializable]
    public class LiveTimelineKeyFluctuationDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFluctuationData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFluctuationData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte IsEnable;
        public Vector2f MoveDirection;
        public float MovePower;
        public float Power;
        public float DepthClip;
    }
    [Serializable]
    public class LiveTimelineKeyVortexDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyVortexData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyVortexData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte IsEnable;
        public Vector4f Area;
        public float RotVolume;
        public float DepthClip;
    }
    [Serializable]
    public class LiveTimelineKeyFadeDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFadeData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFadeData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public ColorRGBA fadeColor;
    }
}
