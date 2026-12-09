// generated from the game's own typetree node dump: field names, types and
// order match the serialized format exactly, so bundle data binds with no
// extraction step.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Gallop.Live.Cutt
{
    [Serializable]
    public class LiveTimelineKeyCameraPositionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCameraPositionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCameraPositionData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int setType;
        public Vector3f position;
        public Vector3f charaPos;
        public Vector3f CharaPositionAtStartFrame;
        public byte IsUseCharaPositionAtPrevKeyStartFrame;
        public Vector3f[] bezierPoints;
        public int charaRelativeBase;
        public int charaRelativeParts;
        public float traceSpeed;
        public float nearClip;
        public float farClip;
        public int cullingLayer;
        public int BgColorType;
        public ColorRGBA BgColor;
        public int BgColorTargetCharacterIndex;
        public byte IsAttachedToProps;
        public int PropsIndex;
        public int PropsAttachNodeIndex;
    }
    [Serializable]
    public class LiveTimelineKeyCameraLookAtDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCameraLookAtData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCameraLookAtData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int lookAtType;
        public Vector3f position;
        public int lookAtCharaPos;
        public int lookAtCharaParts;
        public Vector3f charaPos;
        public Vector3f CharaPositionAtStartFrame;
        public byte IsUseCharaPositionAtPrevKeyStartFrame;
        public Vector3f[] bezierPoints;
        public float traceSpeed;
        public byte IsAttachedToProps;
        public int PropsIndex;
        public int PropsAttachNodeIndex;
    }
    [Serializable]
    public class LiveTimelineKeyCameraFovDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCameraFovData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCameraFovData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int fovType;
        public float fov;
    }
    [Serializable]
    public class LiveTimelineKeyCameraRollDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCameraRollData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCameraRollData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public float degree;
    }
    [Serializable]
    public class LiveTimelineKeyHandShakeCameraDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyHandShakeCameraData[] thisList;
        public byte _useFixedShakePattern;
    }
    [Serializable]
    public class LiveTimelineKeyHandShakeCameraData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public float power;
        public float frequency;
        public float Rate;
    }
    [Serializable]
    public class LiveTimelineKeyCameraSwitcherDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCameraSwitcherData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCameraSwitcherData
    {
        public int frame;
        public int attribute;
        public int cameraIndex;
    }
    [Serializable]
    public class LiveTimelineKeyCameraLayerDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyCameraLayerData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyCameraLayerData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f offsetMaxPosition;
        public Vector3f offsetMinPosition;
    }
    [Serializable]
    public class LiveTimelineMonitorCameraLayerData
    {
        public string name;
        public LiveTimelineKeyMonitorCameraLayerDataList keys;
    }
    [Serializable]
    public class LiveTimelineKeyMonitorCameraLayerDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMonitorCameraLayerData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMonitorCameraLayerData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f offsetMaxPosition;
        public Vector3f offsetMinPosition;
    }
    [Serializable]
    public class LiveTimelineMonitorCameraPositionData
    {
        public string name;
        public LiveTimelineKeyMonitorCameraPositionDataList keys;
    }
    [Serializable]
    public class LiveTimelineKeyMonitorCameraPositionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMonitorCameraPositionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMonitorCameraPositionData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int setType;
        public Vector3f position;
        public Vector3f charaPos;
        public Vector3f CharaPositionAtStartFrame;
        public byte IsUseCharaPositionAtPrevKeyStartFrame;
        public Vector3f[] bezierPoints;
        public int charaRelativeBase;
        public int charaRelativeParts;
        public float traceSpeed;
        public float nearClip;
        public float farClip;
        public int cullingLayer;
        public int BgColorType;
        public ColorRGBA BgColor;
        public int BgColorTargetCharacterIndex;
        public byte IsAttachedToProps;
        public int PropsIndex;
        public int PropsAttachNodeIndex;
        public byte enable;
        public float fov;
        public float roll;
        public int cullingMask;
    }
    [Serializable]
    public class LiveTimelineMonitorCameraLookAtData
    {
        public string name;
        public LiveTimelineKeyMonitorCameraLookAtDataList keys;
    }
    [Serializable]
    public class LiveTimelineKeyMonitorCameraLookAtDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMonitorCameraLookAtData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMonitorCameraLookAtData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int lookAtType;
        public Vector3f position;
        public int lookAtCharaPos;
        public int lookAtCharaParts;
        public Vector3f charaPos;
        public Vector3f CharaPositionAtStartFrame;
        public byte IsUseCharaPositionAtPrevKeyStartFrame;
        public Vector3f[] bezierPoints;
        public float traceSpeed;
        public byte IsAttachedToProps;
        public int PropsIndex;
        public int PropsAttachNodeIndex;
    }
    [Serializable]
    public class LiveTimelineMultiCameraLayerData
    {
        public string name;
        public LiveTimelineKeyMultiCameraLayerDataList keys;
        public int MultiCameraNo;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraLayerDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMultiCameraLayerData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraLayerData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public Vector3f offsetMaxPosition;
        public Vector3f offsetMinPosition;
    }
    [Serializable]
    public class LiveTimelineMultiCameraPositionData
    {
        public string name;
        public LiveTimelineKeyMultiCameraPositionDataList keys;
        public int MultiCameraNo;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraPositionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMultiCameraPositionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraPositionData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int setType;
        public Vector3f position;
        public Vector3f charaPos;
        public Vector3f CharaPositionAtStartFrame;
        public byte IsUseCharaPositionAtPrevKeyStartFrame;
        public Vector3f[] bezierPoints;
        public int charaRelativeBase;
        public int charaRelativeParts;
        public float traceSpeed;
        public float nearClip;
        public float farClip;
        public int cullingLayer;
        public int BgColorType;
        public ColorRGBA BgColor;
        public int BgColorTargetCharacterIndex;
        public byte IsAttachedToProps;
        public int PropsIndex;
        public int PropsAttachNodeIndex;
        public byte enableMultiCamera;
        public float fadeTime;
        public float lineThickness;
        public int LineType;
        public ColorRGBA LineColor;
        public float LineAntialiasing;
        public int maskType;
        public byte updateMainCamera;
        public float roll;
        public float fov;
        public float maskRoll;
        public Vector2f maskOffset;
        public float MaskCentralAngle;
    }
    [Serializable]
    public class LiveTimelineMultiCameraLookAtData
    {
        public string name;
        public LiveTimelineKeyMultiCameraLookAtDataList keys;
        public int MultiCameraNo;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraLookAtDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMultiCameraLookAtData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraLookAtData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int lookAtType;
        public Vector3f position;
        public int lookAtCharaPos;
        public int lookAtCharaParts;
        public Vector3f charaPos;
        public Vector3f CharaPositionAtStartFrame;
        public byte IsUseCharaPositionAtPrevKeyStartFrame;
        public Vector3f[] bezierPoints;
        public float traceSpeed;
        public byte IsAttachedToProps;
        public int PropsIndex;
        public int PropsAttachNodeIndex;
    }
    [Serializable]
    public class LiveTimelineMultiCameraPostFilmData
    {
        public string name;
        public int MultiCameraNo;
        public LiveTimelineKeyMultiCameraPostFilmDataList keys;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraPostFilmDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMultiCameraPostFilmData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraPostFilmData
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
    public class LiveTimelineMultiCameraPostEffectBloomDiffusionData
    {
        public string name;
        public int MultiCameraNo;
        public LiveTimelineKeyMultiCameraPostEffectBloomDiffusionDataList keys;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraPostEffectBloomDiffusionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMultiCameraPostEffectBloomDiffusionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraPostEffectBloomDiffusionData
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
    public class LiveTimelineMultiCameraColorCorrectionData
    {
        public string name;
        public int MultiCameraNo;
        public LiveTimelineKeyMultiCameraColorCorrectionDataList keys;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraColorCorrectionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMultiCameraColorCorrectionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraColorCorrectionData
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
    public class LiveTimelineMultiCameraTiltShiftData
    {
        public string name;
        public int MultiCameraNo;
        public LiveTimelineKeyMultiCameraTiltShiftDataList keys;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraTiltShiftDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMultiCameraTiltShiftData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraTiltShiftData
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
    public class LiveTimelineMultiCameraRadialBlurData
    {
        public string name;
        public int MultiCameraNo;
        public LiveTimelineKeyMultiCameraRadialBlurDataList keys;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraRadialBlurDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMultiCameraRadialBlurData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraRadialBlurData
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
    public class LiveTimelineMultiCameraPostEffectDOFData
    {
        public string name;
        public int MultiCameraNo;
        public LiveTimelineKeyMultiCameraPostEffectDOFDataList keys;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraPostEffectDOFDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMultiCameraPostEffectDOFData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraPostEffectDOFData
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
    public class LiveTimelineMultiCameraTransmittedLightData
    {
        public string name;
        public int MultiCameraNo;
        public LiveTimelineKeyMultiCameraTransmittedLightDataList keys;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraTransmittedLightDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMultiCameraTransmittedLightData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMultiCameraTransmittedLightData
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
    public class LiveTimelineEyeCameraPositionData
    {
        public string name;
        public LiveTimelineKeyEyeCameraPositionDataList keys;
        public int _characterIndex;
    }
    [Serializable]
    public class LiveTimelineKeyEyeCameraPositionDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyEyeCameraPositionData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyEyeCameraPositionData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int setType;
        public Vector3f position;
        public Vector3f charaPos;
        public Vector3f CharaPositionAtStartFrame;
        public byte IsUseCharaPositionAtPrevKeyStartFrame;
        public Vector3f[] bezierPoints;
        public int charaRelativeBase;
        public int charaRelativeParts;
        public float traceSpeed;
        public float nearClip;
        public float farClip;
        public int cullingLayer;
        public int BgColorType;
        public ColorRGBA BgColor;
        public int BgColorTargetCharacterIndex;
        public byte IsAttachedToProps;
        public int PropsIndex;
        public int PropsAttachNodeIndex;
        public byte IsEnabled;
        public float Power;
        public float Roll;
        public float Fov;
        public int CullingMask;
        public UnityEngine.Object MaskTexture;
    }
    [Serializable]
    public class LiveTimelineEyeCameraLookAtData
    {
        public string name;
        public LiveTimelineKeyEyeCameraLookAtDataList keys;
    }
    [Serializable]
    public class LiveTimelineKeyEyeCameraLookAtDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyEyeCameraLookAtData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyEyeCameraLookAtData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public int lookAtType;
        public Vector3f position;
        public int lookAtCharaPos;
        public int lookAtCharaParts;
        public Vector3f charaPos;
        public Vector3f CharaPositionAtStartFrame;
        public byte IsUseCharaPositionAtPrevKeyStartFrame;
        public Vector3f[] bezierPoints;
        public float traceSpeed;
        public byte IsAttachedToProps;
        public int PropsIndex;
        public int PropsAttachNodeIndex;
    }
    [Serializable]
    public class LiveTimelineKeyTransparentCameraDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyTransparentCameraData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyTransparentCameraData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte Enable;
        public byte IsOrthographic;
        public byte IsDefaultTransform;
        public float OrthographicSize;
    }
    [Serializable]
    public class LiveTimelineKeyMiniCharaCameraDataList
    {
        public int _attribute;
        public int _playMode;
        public LiveTimelineKeyMiniCharaCameraData[] thisList;
    }
    [Serializable]
    public class LiveTimelineKeyMiniCharaCameraData
    {
        public int frame;
        public int attribute;
        public int interpolateType;
        public AnimationCurve curve;
        public int easingType;
        public byte Enable;
        public float OrthographicSize;
    }
}
