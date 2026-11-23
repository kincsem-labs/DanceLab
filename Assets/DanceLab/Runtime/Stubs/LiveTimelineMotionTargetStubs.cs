// generated from the game's own typetree node dump: field names, types and
// order match the serialized format exactly, so bundle data binds with no
// extraction step.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Gallop.Live.Cutt
{
    [Serializable]
    public class LiveTimelineKeyPostEffectDOFDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyPostEffectDOFData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyPostEffectDOFData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public float forcalSize;
        public float blurSpread;
        public int charactor;
        public int dofBlurType;
        public int dofQuality;
        public float dofForegroundSize;
        public float dofFocalPoint;
        public float dofSmoothness;
        public float BallBlurPowerFactor;
        public float BallBlurBrightnessThreshhold;
        public float BallBlurBrightnessIntensity;
        public float BallBlurSpread;
    }
    [Serializable]
    public class LiveTimelineKeyPostEffectBloomDiffusionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyPostEffectBloomDiffusionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyPostEffectBloomDiffusionData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public float bloomDofWeight;
        public float threshold;
        public float intensity;
        public float BloomBlurSize;
        public int BloomBlendMode;
        public float diffusionBlurSize;
        public float diffusionBright;
        public float diffusionThreshold;
        public float diffusionSaturation;
        public float diffusionContrast;
    }
    [Serializable]
    public class LiveTimelineKeyPostFilmDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyPostFilmData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyPostFilmData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int filmMode;
        public int colorType;
        public float filmPower;
        public Vector2f filmOffsetParam;
        public Vector4f filmOptionParam;
        public ColorRGBA color0;
        public ColorRGBA color1;
        public ColorRGBA color2;
        public ColorRGBA color3;
        public float depthPower;
        public float DepthClip;
        public float RollAngle;
        public Vector2f FilmScale;
        public int layerMode;
        public int movieResId;
        public int movieFrameOffset;
        public float movieSpeed;
        public int colorBlend;
        public float colorBlendFactor;
        public string BlinkLightName;
        public int BlinkLightNameHash;
        public int BlinkLightContainerIndex;
        public float BlinkLightBrightnessPower;
        public byte IsAdjustedBlinkLightColor;
        public int loopType;
        public int loopCount;
        public int loopExecutedCount;
        public int loopIntervalFrame;
        public byte isPasteLoopUnit;
        public byte isChangeLoopInterpolate;
    }
    [Serializable]
    public class LiveTransmittedLightMaskScaleKeyValue
    {
        public GameObjectIdentifierInHierarchy _gameObjectIdentifier;
        public float _maskScale;
    }
    [Serializable]
    public class TargetInfo
    {
        public string _rootBoneName;
        public FootInfo _footInfo;
    }
    [Serializable]
    public class LiveTimelineNodeScaleData
    {
        public string name;
        public LiveTimelineKeyNodeScaleDataList keys;
    }
    [Serializable]
    public class LiveTimelineKeyNodeScaleDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyNodeScaleData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyNodeScaleData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int characterFlag;
        public int targetFlag;
        public int sizeType;
        public int scaleRatePer;
    }
}
