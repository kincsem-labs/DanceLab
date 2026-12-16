// generated from the game's own typetree node dump: field names, types and
// order match the serialized format exactly, so bundle data binds with no
// extraction step.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Gallop.Live.Cutt
{
    [Serializable]
    public class LiveTimelineKeyEventDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyEventData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyEventData
    {
        public int frame;
        public int attribute;
        public EventData[] eventList;
    }
    [Serializable]
    public class LiveTimelineKeyBgColor1DataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyBgColor1Data[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyBgColor1Data
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public ColorRGBA color;
        public float power;
        public float scale;
        public int flags;
        public int ColorType;
        public float Saturation;
        public ColorRGBA toonDarkColor;
        public ColorRGBA toonBrightColor;
        public float vertexColorToonPower;
        public float outlineWidthPower;
        public ColorRGBA outlineColor;
        public int outlineColorBlend;
        public int LightBlendMode;
        public byte IsProjector;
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
        public float f32;
        public int _loopType;
        public int _loopCount;
        public int _loopExecutedCount;
        public int _loopIntervalFrame;
        public byte _isChangeLoopInterpolate;
    }
    [Serializable]
    public class LiveTimelineKeyBgColor2DataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyBgColor2Data[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyBgColor2Data
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public ColorRGBA color1;
        public ColorRGBA color2;
        public float power;
        public string BlinkLightName;
        public int BlinkLightNameHash;
        public int BlinkLightContainerIndex;
        public float BlinkLightBrightnessPower;
        public byte IsSyncBlinkLightToColor1;
        public byte IsSyncBlinkLightToColor2;
        public byte IsAdjustedBlinkLightColor;
        public int loopType;
        public int loopCount;
        public int loopExecutedCount;
        public int loopIntervalFrame;
        public byte isPasteLoopUnit;
        public byte isChangeLoopInterpolate;
        public float f32;
        public int _loopType;
        public int _loopCount;
        public int _loopExecutedCount;
        public int _loopIntervalFrame;
        public byte _isChangeLoopInterpolate;
    }
    [Serializable]
    public class LiveTimelineKeyMonitorControlDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMonitorControlData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMonitorControlData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector2f position;
        public Vector2f size;
        public int dispID;
        public float speed;
        public string outputTextureLabel;
        public int playStartOffsetFrame;
        public float blendFactor;
        public ColorRGBA colorFade;
        public ColorRGBA BaseColor;
        public int SrcBlendMode;
        public int DstBlendMode;
        public int RenderQueueNo;
        public byte IsRenderQueue;
        public int DispID2;
        public float CrossFadeRate;
        public int LightImageNo;
        public int LightImageNo2;
        public float FilterTexScale;
        public ChangeUVSetting[] ChangeUVSettingArray;
        public int extraContent;
    }
    [Serializable]
    public class LiveTimelineKeyAnimationDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyAnimationData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyAnimationData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int animationID;
        public int wrapMode;
        public float speed;
        public float offsetTime;
        public float AnimationTime;
        public byte UseAnimationTime;
    }
    [Serializable]
    public class LiveTimelineKeyTextureAnimationDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyTextureAnimationData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyTextureAnimationData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public string textureName;
        public byte textureNameEmpty;
        public Vector2f offset;
        public Vector2f tiling;
        public Vector2f scrollSpeed;
        public float scrollInterval;
        public int textureID;
    }
    [Serializable]
    public class LiveTimelineKeyTransformDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyTransformData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyTransformData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f position;
        public Vector3f rotate;
        public Vector3f scale;
    }
    [Serializable]
    public class LiveTimelineKeyRendererDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyRendererData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyRendererData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte renderEnable;
    }
    [Serializable]
    public class LiveTimelineKeyObjectDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyObjectData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyObjectData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f position;
        public Vector3f rotate;
        public Vector3f scale;
        public byte renderEnable;
        public int AttachTarget;
        public int CharacterPosition;
        public int MultiCameraIndex;
        public byte IsAttachProps;
        public int PropsIndex;
        public int OffsetValueType;
        public int LayerTypeValue;
        public byte IsLayerTypeRecursively;
        public byte UseScreenCapture;
        public int ScreenCaptureId;
        public byte Use2dBackground;
        public int BgId;
        public int BgSubId;
        public int UseCaptureAspectType;
    }
    [Serializable]
    public class LiveTimelineKeyWaveObjectDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyWaveObjectData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyWaveObjectData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte IsWorldDir;
        public Vector3f WaveDir;
        public float WaveFreq;
        public float WaveSpeed;
        public float WaveSize;
    }
    [Serializable]
    public class LiveTimelineKeyAudienceDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyAudienceData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyAudienceData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f position;
        public Vector3f rotate;
        public Vector3f scale;
        public ColorRGBA cyalumeColor;
        public ColorRGBA cyalumeGlowColor;
        public float cyalumeGlowColorPower;
        public float cyalumeMaskRadius;
        public int animationSetting;
        public int animationRootIndex;
        public int animationBodyRegion;
        public int animationCategory;
        public int animationIndex;
        public int animationWrapMode;
        public float animationSpeed;
        public float animationOffsetTime;
        public float AnimationTime;
        public byte UseAnimationTime;
        public ColorRGBA AudienceColor;
        public float AudienceColorPower;
        public ColorRGBA AudienceToonBrightColor;
        public ColorRGBA AudienceToonDarkColor;
        public float AudienceVertexColorToonPower;
        public float AudienceOutlineWidthPower;
        public ColorRGBA AudienceOutlineColor;
        public int AudienceOutlineColorBlend;
        public ColorRGBA AudienceRimColor;
        public float AudienceRimStep;
        public float AudienceRimFeather;
        public float AudienceRimSpecRate;
        public float AudienceRimShadowRate;
        public float AudienceRimHorizonOffset;
        public float AudienceRimVerticalOffset;
        public ColorRGBA AudienceRimColor2;
        public float AudienceRimStep2;
        public float AudienceRimFeather2;
        public float AudienceRimSpecRate2;
        public float AudienceRimShadowRate2;
        public float AudienceRimHorizonOffset2;
        public float AudienceRimVerticalOffset2;
        public Vector3f AudienceDirectionalLightAngle;
    }
    [Serializable]
    public class LiveTimelineKeyPropsDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyPropsData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyPropsData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int settingFlags;
        public int propsID;
        public byte rendererEnable;
        public byte IsVisibleAttachedCharaLinked;
        public byte AutoSwitchLayerOnMirrorRendering;
        public ColorRGBA color;
        public ColorRGBA rootColor;
        public ColorRGBA tipColor;
        public float colorPower;
        public byte IsApplyAnimation;
        public byte IsApplyReserveWarming;
        public UnityEngine.Object AnimationClip;
        public float StartAnimationTime;
        public int AnimationHeadFrame;
        public ColorRGBA ToonDarkColor;
        public ColorRGBA ToonBrightColor;
        public byte IsCastShadow;
        public byte IsCastShadowForced;
        public Vector3f _directionalLightAngle;
        public byte IsUpdateOutline;
        public float OutlineWidth;
        public ColorRGBA OutlineColor;
        public byte IsEmissive;
        public ColorRGBA EmissiveColor;
        public float EmissiveScrollTimeScale;
        public float EmissiveScrollEnergyScale;
    }
    [Serializable]
    public class LiveTimelineKeyPropsAttachDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyPropsAttachData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyPropsAttachData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public string _attachJointName;
        public int _attachJointHash;
        public string _copyPositionJointName;
        public int _copyPositionJointHash;
        public int _settingFlags;
        public int _propsId;
        public Vector3f _offsetPosition;
        public Vector3f OffsetRotate;
        public Vector3f OffsetScale;
        public byte IsLinkAttachBone;
        public int _attachType;
        public int _attachPropId;
        public string _attachTargetPropNodeName;
    }
    [Serializable]
    public class LiveTimelineKeyParentConstraintDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyParentConstraintData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyParentConstraintData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte _enable;
        public float _weight;
        public SourceData[] _sourceDataArray;
        public byte _influenceOfSourceScale;
    }
    [Serializable]
    public class LiveTimelineKeyRadialBlurDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyRadialBlurData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyRadialBlurData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int moveBlurType;
        public Vector2f radialBlurOffset;
        public int radialBlurDownsample;
        public float radialBlurStartArea;
        public float radialBlurEndArea;
        public float radialBlurPower;
        public int radialBlurIteration;
        public Vector2f radialBlurEllipseDir;
        public float radialBlurRollEulerAngles;
        public float depthPowerFront;
        public float depthPowerBack;
        public Vector4f depthCancelRect;
        public float depthCancelBlendLength;
    }
    [Serializable]
    public class LiveTimelineKeyProjectorDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyProjectorData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyProjectorData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int motionID;
        public int materialID;
        public float speed;
        public ColorRGBA color1;
        public float power;
        public Vector3f position;
        public float rotate;
        public Vector2f size;
        public int LightBlendMode;
        public int loopType;
        public int loopCount;
        public int loopExecutedCount;
        public int loopIntervalFrame;
        public byte isPasteLoopUnit;
        public byte isChangeLoopInterpolate;
    }
    [Serializable]
    public class LiveTimelineKeyFacialFaceDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFacialFaceData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFacialFaceData
    {
        public int frame;
        public int attribute;
        public int facialId;
        public int weight;
        public int speed;
        public int time;
        public int interpolateType;
    }
    [Serializable]
    public class LiveTimelineKeyFacialMouthDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFacialMouthData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFacialMouthData
    {
        public int frame;
        public int attribute;
        public int facialId;
        public int weight;
        public int speed;
        public int time;
        public FacialPartsData[] facialPartsDataArray;
        public int interpolateType;
        public int type;
    }
    [Serializable]
    public class LiveTimelineKeyFacialEyeDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFacialEyeData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFacialEyeData
    {
        public int frame;
        public int attribute;
        public int facialId;
        public int weight;
        public int speed;
        public int time;
        public FacialPartsData[] facialPartsDataArrayL;
        public FacialPartsData[] facialPartsDataArrayR;
        public int interpolateType;
    }
    [Serializable]
    public class LiveTimelineKeyFacialEyebrowDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFacialEyebrowData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFacialEyebrowData
    {
        public int frame;
        public int attribute;
        public int facialId;
        public int weight;
        public int speed;
        public int time;
        public FacialPartsData[] facialPartsDataArrayL;
        public FacialPartsData[] facialPartsDataArrayR;
        public int interpolateType;
        public byte usePartsScale;
    }
    [Serializable]
    public class LiveTimelineKeyFacialEyeTrackDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFacialEyeTrackData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFacialEyeTrackData
    {
        public int frame;
        public int attribute;
        public int targetType;
        public int verticalRatePer;
        public int horizontalRatePer;
        public int speedRatePer;
        public int speed;
        public int time;
        public int interpolateType;
        public Vector3f DirectPosition;
    }
    [Serializable]
    public class LiveTimelineKeyFacialEarDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFacialEarData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFacialEarData
    {
        public int frame;
        public int attribute;
        public int facialId;
        public int weight;
        public int speed;
        public int time;
        public int facialEarIdL;
        public int facialEarIdR;
        public byte useEarRandomMotion;
        public int randomMotionEarType;
        public int randomMotionIndex;
        public int interpolateType;
    }
    [Serializable]
    public class LiveTimelineKeyFacialEffectDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFacialEffectData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFacialEffectData
    {
        public int frame;
        public int attribute;
        public int cheekType;
        public int tearyType;
        public int tearfulType;
        public TeardropConfig[] teardropConfigs;
        public int mangameIndex;
        public int TwinkleTimeComparisonType;
    }
    [Serializable]
    public class LiveTimelineKeyToneCurveDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyToneCurveData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyToneCurveData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte IsEnable;
        public float DepthMask;
        public AnimationCurve ToneAnimationCurve;
        public ColorRGBA MinCorrectionLevel;
        public ColorRGBA MaxCorrectionLevel;
        public AnimationCurve MaskToneCurve;
        public ColorRGBA MaskMinCorrectionLevel;
        public ColorRGBA MaskMaxCorrectionLevel;
    }
    [Serializable]
    public class LiveTimelineKeyExposureDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyExposureData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyExposureData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte IsEnable;
        public float DepthMask;
        public float Gain;
        public float Lift;
        public float MaskGain;
        public float MaskLift;
    }
    [Serializable]
    public class LiveTimelineKeyTransmittedLightDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyTransmittedLightData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyTransmittedLightData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int Iterations;
        public float Intensity;
        public float Threshold;
        public float BlurSpread;
        public int BlendMode;
    }
    [Serializable]
    public class LiveTimelineKeyTransmittedLightMaskDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyTransmittedLightMaskData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyTransmittedLightMaskData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int _currentVersion;
        public int _lightContainerCount;
        public vector[] MaskScaleArray;
        public LiveTransmittedLightMaskScaleKeyValue[] _maskScaleKeyValueList;
        public byte _isBlinkLightColorPowerLinked;
    }
    [Serializable]
    public class LiveTimelineKeyLensDistortionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyLensDistortionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyLensDistortionData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public float Intensity;
        public float IntensityX;
        public float IntensityY;
        public float CenterX;
        public float CenterY;
        public float Scale;
    }
    [Serializable]
    public class LiveTimelineKeyScreenCaptureDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyScreenCaptureData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyScreenCaptureData
    {
        public int frame;
        public int attribute;
        public int CaptureId;
        public float CaptureScale;
    }
    [Serializable]
    public class LiveTimelineKeyFacialNoiseDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFacialNoiseData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFacialNoiseData
    {
        public int frame;
        public int attribute;
        public int EnableCharacterBitFlag;
    }
    [Serializable]
    public class LiveTimelineKeyFormationOffsetDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFormationOffsetData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFormationOffsetData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f Position;
        public float RotationY;
        public float LocalRotationY;
        public float ScaleFactor;
        public byte visible;
        public int DressIndex;
        public byte warmUpCySpring;
        public float CySpringWarmUpTime;
        public float PropCySpringWarmUpTime;
        public byte isEnabledOffset;
        public Vector3f offsetMaxPosition;
        public Vector3f offsetMinPosition;
        public byte isEnabledOffsetCameraTargetChara;
        public byte IsWorldSpace;
        public Vector3f WorldSpaceOrigin;
        public float WorldRotationY;
        public byte IsLookAtWorldOrigin;
        public byte IsPositionAddParentNode;
        public string ParentObjectName;
        public byte IsCastShadow;
        public float CySpringRate;
        public byte IsLayerIndex;
        public int LayerIndex;
        public byte IsEmissiveColor;
        public ColorRGBA EmissiveColor;
        public float EmissiveScrollTimeScale;
        public float EmissiveScrollEnergyScale;
        public byte IsEmissiveIntensity;
        public float EmissiveIntensity;
        public byte IsEmissiveSoftEdge;
        public float EmissiveRimPower;
        public float EmissiveRimIntensity;
        public byte IsEmissiveCenter;
        public float DirtEnergyR;
        public float DirtEnergyG;
        public float DirtEnergyB;
        public ColorRGBA DirtColor;
        public ColorRGBA DirtRimSpecularColor;
        public ColorRGBA DirtToonColor;
        public int IKSystem;
        public int IKSystemParam1;
        public int IKSystemParam2;
        public int IKSystemParam3;
        public int IKSystemParam4;
        public int PositionPriority;
        public byte IsEnabledIKMicStandLOffset;
        public byte IsEnabledIKMicStandROffset;
        public Vector3f IKMicStandLOffsetHigh;
        public Vector3f IKMicStandLOffsetLow;
        public Vector3f IKMicStandROffsetHigh;
        public Vector3f IKMicStandROffsetLow;
        public int ver;
        public Vector2f posXZ;
        public float posY;
        public Vector3f position;
        public float rotY;
    }
    [Serializable]
    public class LiveTimelineKeyVolumeLightDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyVolumeLightData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyVolumeLightData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f sunPosition;
        public ColorRGBA color1;
        public float power;
        public float komorebi;
        public float blurRadius;
        public float ColorRate;
        public float ScreenColorPower;
        public float EffectColorPower;
        public byte enable;
        public byte isEnabledBorderClear;
        public string BlinkLightName;
        public int BlinkLightNameHash;
        public int BlinkLightContainerIndex;
        public float BlinkLightBrightnessPower;
        public byte IsAdjustedBlinkLightColor;
    }
    [Serializable]
    public class LiveTimelineKeyHdrBloomDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyHdrBloomData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyHdrBloomData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public float intensity;
        public float blurSpread;
        public byte enable;
    }
    [Serializable]
    public class LiveTimelineKeyParticleDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyParticleData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyParticleData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public float emissionRate;
    }
    [Serializable]
    public class LiveTimelineKeyParticleGroupDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyParticleGroupData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyParticleGroupData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public float FlickerLightRate;
        public float FlickerDarkRate;
    }
    [Serializable]
    public class LiveTimelineKeyWashLightDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyWashLightData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyWashLightData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public float RaycastDistance;
        public float CameraProjectionSide;
        public float CameraProjectionColorPower;
    }
    [Serializable]
    public class LiveTimelineKeyLaserDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyLaserData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyLaserData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f objectPosition;
        public Vector3f objectRotate;
        public Vector3f objectScale;
        public int formation;
        public Vector3f rotate;
        public float degRootYaw;
        public float degLaserPitch;
        public float posInterval;
        public int blink;
        public float blinkPeriod;
        public float RaycastDistance;
    }
    [Serializable]
    public class LiveTimelineKeyBlinkLightDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyBlinkLightData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyBlinkLightData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int LightBlendMode;
        public vector[] color0Array;
        public vector[] color1Array;
        public vector[] powerArray;
        public vector[] isReverseHueArray;
        public vector[] CmnColorType0Array;
        public vector[] CmnColorType1Array;
        public vector[] CharacterIndex0Array;
        public vector[] CharacterIndex1Array;
        public vector[] IsColorBlend0Array;
        public vector[] IsColorBlend1Array;
        public vector[] ColorBlendRate0Array;
        public vector[] ColorBlendRate1Array;
        public vector[] AltCharaColor0Array;
        public vector[] AltCharaColor1Array;
        public int pattern;
        public int colorType;
        public float powerMin;
        public float powerMax;
        public int loopCount;
        public float waitTime;
        public float turnOnTime;
        public float turnOffTime;
        public float keepTime;
        public float intervalTime;
    }
    [Serializable]
    public class LiveTimelineKeyUVScrollLightDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyUVScrollLightData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyUVScrollLightData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public ColorRGBA mulColor0;
        public ColorRGBA mulColor1;
        public float colorPower;
        public float scrollOffsetX;
        public float scrollOffsetY;
        public float scrollSpeedX;
        public float scrollSpeedY;
        public UnityEngine.Object texture;
        public int ColorType0;
        public int ColorType1;
        public int CharacterIndex0;
        public int CharacterIndex1;
        public byte IsColorBlend0;
        public byte IsColorBlend1;
        public float ColorBlendRate0;
        public float ColorBlendRate1;
        public ColorRGBA AltCharaColor0;
        public ColorRGBA AltCharaColor1;
        public int loopType;
        public int loopCount;
        public int loopExecutedCount;
        public int loopIntervalFrame;
        public byte isPasteLoopUnit;
        public byte isChangeLoopInterpolate;
    }
    [Serializable]
    public class LiveTimelineKeyFacialToonDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFacialToonData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFacialToonData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public float CheekPretenseThreshold;
        public float NosePretenseThreshold;
        public float CylinderBlend;
        public float HairNormalBlend;
        public int UseOriginalDirectionalLight;
        public Vector3f OriginalDirectionalLightDir;
        public float EyeToonStep;
        public float EyeToonFeather;
        public float EyeSaturation;
    }
    [Serializable]
    public class LiveTimelineKeyGlobalLightDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyGlobalLightData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyGlobalLightData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f lightDir;
        public ColorRGBA rimColor;
        public float rimStep;
        public float rimFeather;
        public float rimSpecRate;
        public float globalRimShadowRate;
        public byte cameraFollow;
        public float RimHorizonOffset;
        public float RimVerticalOffset;
        public float RimHorizonOffset2;
        public float RimVerticalOffset2;
        public ColorRGBA rimColor2;
        public float rimStep2;
        public float rimFeather2;
        public float rimSpecRate2;
        public float globalRimShadowRate2;
        public int flags;
        public string BlinkLightName;
        public int BlinkLightNameHash;
        public int BlinkLightContainerIndex;
        public int loopType;
        public int loopCount;
        public int loopExecutedCount;
        public int loopIntervalFrame;
        public byte isPasteLoopUnit;
        public byte isChangeLoopInterpolate;
    }
    [Serializable]
    public class LiveTimelineKeyGlobalFogDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyGlobalFogData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyGlobalFogData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte isDistance;
        public float startDistance;
        public byte isHeight;
        public float height;
        public float heightDensity;
        public ColorRGBA color;
        public int fogMode;
        public float expDensity;
        public float start;
        public float end;
        public byte useRadialDistance;
        public string BlinkLightName;
        public int BlinkLightNameHash;
        public int BlinkLightContainerIndex;
        public float BlinkLightBrightnessPower;
        public byte IsAdjustedBlinkLightColor;
    }
    [Serializable]
    public class LiveTimelineKeyColorCorrectionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyColorCorrectionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyColorCorrectionData
    {
        public int frame;
        public int attribute;
        public byte enable;
        public float saturation;
        public int mode;
        public AnimationCurve redCurve;
        public AnimationCurve greenCurve;
        public AnimationCurve blueCurve;
        public AnimationCurve depthRedCurve;
        public AnimationCurve depthGreenCurve;
        public AnimationCurve depthBlueCurve;
        public AnimationCurve blendCurve;
        public byte selective;
        public ColorRGBA keyColor;
        public ColorRGBA targetColor;
    }
    [Serializable]
    public class LiveTimelineKeyPreColorCorrectionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyPreColorCorrectionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyPreColorCorrectionData
    {
        public int frame;
        public int attribute;
        public byte enable;
        public float saturation;
        public int mode;
        public AnimationCurve redCurve;
        public AnimationCurve greenCurve;
        public AnimationCurve blueCurve;
        public AnimationCurve depthRedCurve;
        public AnimationCurve depthGreenCurve;
        public AnimationCurve depthBlueCurve;
        public AnimationCurve blendCurve;
        public byte selective;
        public ColorRGBA keyColor;
        public ColorRGBA targetColor;
        public uint excludeColorCorrectionCharacterFlags;
        public uint excludeColorCorrectionShadowFlags;
    }
    [Serializable]
    public class LiveTimelineKeyLightShaftsDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyLightShaftsData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyLightShaftsData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte enabled;
        public Vector4f speed;
        public Vector4f angle;
        public Vector4f offset;
        public Vector4f alpha;
        public Vector4f alpha2;
        public Vector4f maskAlpha;
        public float maskAnimeTime;
        public Vector2f maskAlphaRange;
        public float scale;
        public byte _isAdjustScale;
    }
    [Serializable]
    public class LiveTimelineKeyLensFlareDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyLensFlareData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyLensFlareData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f offset;
        public ColorRGBA color;
        public float brightness;
        public float fadeSpeed;
        public byte enableParameter;
        public byte enableFlare;
        public byte IsAutoBrightness;
        public byte IsOverridePosition;
    }
    [Serializable]
    public class LiveTimelineKeyStageEnvironmentDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyStageEnvironmentData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyStageEnvironmentData
    {
        public int frame;
        public int attribute;
        public byte isValidMirror;
        public byte isMirror;
        public byte isBgMirror;
        public byte IsMirrorBg3d;
        public byte EnableCharacterMirrorExpandFaceBounds;
        public int characterMirror;
        public int CharacterMirrorHead;
        public int CharacterMirrorExpandFaceBounds;
        public float mirrorReflectionRate;
        public byte isValidShadow;
        public int characterShadow;
        public byte isSoftShadow;
        public byte IsToonMirror;
        public byte isValidWaterReflection;
        public float waterReflection;
        public float waveScale;
        public float waterDistortion;
        public float waterUCross;
        public float waterVCross;
        public float waterUSpeed;
        public float waterVSpeed;
        public float waterNormalPower;
        public float waveDistortionPower;
        public float waveClearly;
        public float waveDiffusion;
        public float waveDecline;
        public ColorRGBA waterColor;
        public float waterVOffset;
        public byte IsValidStageFovShift;
        public float BaseFov;
        public float ShiftPower;
        public byte IsShiftY;
        public byte _isValidMirror;
        public byte _mirror;
        public byte _bgMirror;
        public int _characterMirror;
        public float _mirrorReflectionRate;
    }
    [Serializable]
    public class LiveTimelineKeyMirrorReflectionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMirrorReflectionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMirrorReflectionData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte EnableKey;
        public byte EnableMirror;
        public byte EnableBgLayer;
        public byte Enable3dLayer;
        public byte IsToonMirror;
        public float MirrorReflectionRate;
        public int TargetChara;
        public byte EnableCharaHead;
        public int TargetCharaHead;
    }
    [Serializable]
    public class LiveTimelineKeySweatLocatorDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeySweatLocatorData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeySweatLocatorData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int owner;
        public float alpha;
        public int randomVisibleCount;
        public byte locator0_isVisible;
        public Vector3f locator0_offset;
        public Vector3f locator0_offsetAngle;
        public int locator0_offsetType;
        public byte locator1_isVisible;
        public Vector3f locator1_offset;
        public Vector3f locator1_offsetAngle;
        public int locator1_offsetType;
        public byte locator2_isVisible;
        public Vector3f locator2_offset;
        public Vector3f locator2_offsetAngle;
        public int locator2_offsetType;
        public byte locator3_isVisible;
        public Vector3f locator3_offset;
        public Vector3f locator3_offsetAngle;
        public int locator3_offsetType;
        public byte locator4_isVisible;
        public Vector3f locator4_offset;
        public Vector3f locator4_offsetAngle;
        public int locator4_offsetType;
    }
    [Serializable]
    public class LiveTimelineKeyEffectDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyEffectData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyEffectData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public ColorRGBA color;
        public float colorPower;
        public int ColorProperty;
        public int owner;
        public int occurrenceSpot;
        public string ParentStageObjectName;
        public byte IsAttachProps;
        public int PropsIndex;
        public Vector3f offset;
        public Vector3f offsetAngle;
        public Vector3f offsetScale;
        public ParticleParam[] ParticleParamArray;
        public string BlinkLightName;
        public int BlinkLightNameHash;
        public int BlinkLightContainerIndex;
        public float BlinkLightBrightnessPower;
        public byte IsAdjustedBlinkLightColor;
        public byte IsSyncBlinkLight;
        public byte IsLinkOwnerPositionX;
        public byte IsLinkOwnerPositionY;
        public byte IsLinkOwnerPositionZ;
        public byte IsLinkOwnerRotate;
    }
    [Serializable]
    public class LiveTimelineKeyContactEffectDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyContactEffectData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyContactEffectData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte ResetEffectAll;
        public byte IsEnabled;
        public int CharacterFlag;
        public int EffectMaxCount;
        public ColorRGBA EffectColor;
        public float EffectColorPower;
        public byte ResetEffectColor;
        public byte IsEffectColorPowerRGBOnly;
        public Vector3f EffectOffset;
        public Vector3f EffectRotate;
        public float ContactPlaneHeight;
    }
    [Serializable]
    public class LiveTimelineKeyRayHitEffectDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyRayHitEffectData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyRayHitEffectData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte ResetEffectAll;
        public byte IsEnabled;
        public byte IsRaycastMaskLayerCharaModel;
        public byte IsRaycastMaskLayerBG;
        public byte IsRaycastMaskLayer3D;
        public int Character;
        public float RayOriginAngleX;
        public float RayOriginAngleZ;
        public float RayOriginRadius;
        public int RayTargetNode;
        public Vector3f RayTargetPositionOffset;
        public float RayMaxDistance;
        public float RaycastInterval;
        public int RayHitEffectMaxCount;
        public float RayHitEffectDirectionBlendRate;
        public byte ResetRayHitEffectColor;
        public ColorRGBA RayHitEffectColor;
        public float RayHitEffectColorPower;
        public byte IsRayHitEffectColorPowerRGBOnly;
        public byte IsRayHitEffectLayerTransparentFX;
    }
    [Serializable]
    public class LiveTimelineKeyTiltShiftDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyTiltShiftData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyTiltShiftData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int mode;
        public int quality;
        public float blurArea;
        public float maxBlurSize;
        public int downsample;
        public Vector2f offset;
        public float roll;
    }
    [Serializable]
    public class LiveTimelineKeyHatchingDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyHatchingData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyHatchingData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int BlendMode;
        public float BlendAlpha;
        public UnityEngine.Object NoiseTexture;
        public float StrokeTiling;
        public float StrokeHeight;
        public float StrokeAngle;
        public float StrokeLength;
        public Vector2f CircleMaskOffset;
        public float CircleMaskSize;
        public Vector2f CircleMaskStretchRatio;
        public float CircleMaskAngle;
        public float CircleMaskInnerRatio;
        public float CircleMaskInnerEffect;
    }
    [Serializable]
    public class LiveTimelineKeyEdgeStyleDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyEdgeStyleData[] thisList;
        public int EdgeStyle;
    }
    [Serializable]
    public class LiveTimelineKeyEdgeStyleData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte IsEnable;
        public Vector2f OffsetDirectionBase;
        public float OffsetScaleBase;
        public Vector2f OffsetDirectionExpand;
        public float OffsetScaleExpand;
        public byte IsCharacterListMode;
        public vector[] VisibleIndexList;
        public int DownscaleFactor;
        public float MinDepthValue;
        public float MaxDepthValue;
        public UnityEngine.Object MistNoiseTexture;
        public ColorRGBA MistColor;
        public float MistDensity;
        public float MistIntensity;
        public float MistPower;
        public Vector2f MistScrollSpeed;
        public float MistBlurSize;
        public UnityEngine.Object SplashNoiseTexture;
        public Vector2f SplashScrollSpeed;
        public ColorRGBA SplashColor;
        public float SplashThreshold;
        public float SplashBaseRatio;
        public float SplashDensity;
        public float SplashIntensity;
        public float SplashPower;
        public byte IsSplashOuter;
        public byte IsSplashInner;
    }
    [Serializable]
    public class LiveTimelineKeyFlashPlayerDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyFlashPlayerData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyFlashPlayerData
    {
        public int frame;
        public int attribute;
        public int _actionType;
        public byte UseActionLabel;
        public string ActionLabel;
        public string CueSheetName;
        public string CueName;
    }
    [Serializable]
    public class LiveTimelineKeyTitleDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyTitleData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyTitleData
    {
        public int frame;
        public int attribute;
        public int _actionType;
        public int _actionFrame;
    }
    [Serializable]
    public class LiveTimelineKeySpotlight3dDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeySpotlight3dData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeySpotlight3dData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte isActive;
        public ColorRGBA color;
        public float colorPower;
        public float localHeight;
        public Vector3f position;
        public Vector3f rotation;
        public Vector3f scale;
        public Vector3f characterPosition;
        public int targetCameraType;
        public int targetCameraIndex;
        public string assetName;
        public int characterIndex;
    }
    [Serializable]
    public class LiveTimelineKeyCharaNodeDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCharaNodeData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCharaNodeData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int PositionFlag;
        public byte EnableHeadCySpring;
        public byte EnableEarCySpring;
        public byte EnableBodyCySpring;
        public byte EnableSkirtCySpring;
        public byte EnableTailCySpring;
        public vector[] TargetCySpringBornNameList;
        public vector[] TargetCySpringBornEnableList;
    }
    [Serializable]
    public class LiveTimelineKeyCharaNodeOffsetDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCharaNodeOffsetData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCharaNodeOffsetData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public CharacterNodeData _commonNodeData;
        public byte _isUsePersonalityParam;
        public CharacterNodeData[] _personalityNodeDataArray;
    }
    [Serializable]
    public class LiveTimelineKeyCharaFootLightDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCharaFootLightData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCharaFootLightData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int positionFlag;
        public vector[] hightMax;
        public vector[] lightColor;
        public vector[] LightBlendModeArray;
        public vector[] EasingArray;
    }
    [Serializable]
    public class LiveTimelineKeyChromaticAberrationDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyChromaticAberrationData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyChromaticAberrationData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte isEnable;
        public Vector2f redOffset;
        public Vector2f greenOffset;
        public Vector2f blueOffset;
        public float power;
        public float clip;
        public int effectType;
    }
    [Serializable]
    public class LiveTimelineKeyLightProjectionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyLightProjectionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyLightProjectionData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte IsEnable;
        public byte OverrideIgnoreLayer;
        public BitField OverrideLayerMask;
        public byte BacksideOff;
        public float MirrorBallBacksideFeather;
        public byte ProjectionToCharacterModelOnly;
        public int TextureId;
        public ColorRGBA Color;
        public Vector3f Position;
        public Vector3f Angle;
        public Vector3f Scale;
        public byte Orthographic;
        public float OrthographicSize;
        public float NearClipPlane;
        public float FarClipPlane;
        public float FieldOfView;
        public float ColorPower;
        public int LightBlendMode;
        public byte CharacterAttach;
        public int CharacterAttachPosition;
        public string BlinkLightName;
        public int BlinkLightNameHash;
        public int BlinkLightContainerIndex;
        public float BlinkLightBrightnessPower;
        public byte IsAdjustedBlinkLightColor;
        public Vector3f MirrorBallRotateAxis;
        public float MirrorBallRotateValue;
        public float MirrorBallProjectionRadius;
        public float MirrorBallFallOffPower;
        public byte MirrorBallIsLoopRotation;
        public float MirrorBallLoopRotationSpeed;
        public Vector2f MirrorBallUVOffset;
        public Vector2f MirrorBallUVScale;
        public byte MirrorBallUseCubeMap;
        public AnimationData AnimationParam;
    }
    [Serializable]
    public class LiveTimelineKeyBillboardDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyBillboardData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyBillboardData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte manualAngle;
        public Vector3f angle;
    }
    [Serializable]
    public class LiveTimelineKeyAdditionalLightList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyData_AdditionalLight[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyData_AdditionalLight
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f Position;
        public Vector3f Rotate;
        public byte IsEnable;
        public int Type;
        public float Range;
        public int SpotAngle;
        public int IndirectMultiplier;
        public int ShadowType;
        public float Strength;
        public float Bias;
        public float NormalBias;
        public float NearPlane;
    }
    [Serializable]
    public class LiveTimelineKeyMultiLightShadowDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyData_MultiLightShadow[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyData_MultiLightShadow
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte IsUseParam;
        public Vector3f ShadowCenterPosition;
        public Vector3f ShadowForward;
        public float ShadowFadeStart;
        public float ShadowFadeLength;
        public byte IsUseShadowFront;
        public byte IsShadowNearStart;
        public ColorRGBA ShadowStartColor;
        public ColorRGBA ShadowEndColor;
        public float ShadowDistance;
        public byte IsDarkestShadowOnly;
    }
    [Serializable]
    public class LiveTimelineKeyMobControlDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMobControlData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMobControlData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f Position;
        public Vector3f Angle;
        public Vector3f Scale;
    }
    [Serializable]
    public class LiveTimelineKeyCyalumeControlDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCyalumeControlData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCyalumeControlData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f Position;
        public Vector3f Angle;
        public Vector3f Scale;
    }
    [Serializable]
    public class LiveTimelineKeyCharaWindDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCharaWind[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCharaWind
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte IsEnableWind;
        public CySpringWindParam WindParam;
    }
    [Serializable]
    public class LiveTimelineKeyCharaPartsDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCharaParts[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCharaParts
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public TimelineCharaPartsData[] CharaPartsDataArray;
    }
    [Serializable]
    public class LiveTimelineKeyCharaCollisionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCharaCollisionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCharaCollisionData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte IsEnable;
        public Vector3f Position;
        public Vector3f Angle;
        public int CollisionType;
        public float Radius;
        public Vector3f Offset;
        public Vector3f Offset2;
        public byte IsInner;
        public byte IsApplyHead;
        public byte IsApplyTail;
        public int CharacterFlag;
    }
    [Serializable]
    public class LiveTimelineKeyVoiceDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyVoiceData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyVoiceData
    {
        public int frame;
        public int attribute;
        public int CueId;
        public OverrideCueIdData[] OverrideCueIdDataList;
    }
    [Serializable]
    public class LiveTimelineKeyMiniCharaTransformDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMiniCharaTransformData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMiniCharaTransformData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte Visible;
        public Vector3f Position;
        public Vector3f Rotate;
        public float BodyScale;
        public int LayerIndex;
        public byte IsLayout2d;
        public byte IsAttachChara;
        public int AttachIndex;
        public string AttachNodeName;
        public byte ShouldInheritParentScale;
    }
    [Serializable]
    public class LiveTimelineKeyMiniCharaColorDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMiniCharaColorData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMiniCharaColorData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int TargetFlags;
        public int ColorType;
        public ColorRGBA Color;
        public float ColorPower;
        public float OutlineWidthPower;
        public ColorRGBA OutlineColor;
        public int OutlineColorBlend;
        public byte IsSyncBlinkLight;
        public string BlinkLightName;
        public int BlinkLightNameHash;
        public int BlinkLightContainerIndex;
        public float BlinkLightBrightnessPower;
        public byte IsAdjustedBlinkLightColor;
        public int _loopType;
        public int _loopCount;
        public int _loopExecutedCount;
        public int _loopIntervalFrame;
        public byte _isChangeLoopInterpolate;
    }
}
