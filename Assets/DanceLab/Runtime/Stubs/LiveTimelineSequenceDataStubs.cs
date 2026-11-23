// generated from the game's own typetree node dump: field names, types and
// order match the serialized format exactly, so bundle data binds with no
// extraction step.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Gallop.Live.Cutt
{
    [Serializable]
    public class LiveTimelineBgColor1Data
    {
        public string name;
        public LiveTimelineKeyBgColor1DataList keys;
        public vector[] _targetCharaIdArray;
        public vector[] _targetDressIdArray;
    }
    [Serializable]
    public class LiveTimelineBgColor2Data
    {
        public string name;
        public LiveTimelineKeyBgColor2DataList keys;
    }
    [Serializable]
    public class LiveTimelineMonitorControlData
    {
        public string name;
        public LiveTimelineKeyMonitorControlDataList keys;
        public int2_storage _aspectRatio;
    }
    [Serializable]
    public class LiveTimelineAnimationData
    {
        public string name;
        public LiveTimelineKeyAnimationDataList keys;
    }
    [Serializable]
    public class LiveTimelineTextureAnimationData
    {
        public string name;
        public LiveTimelineKeyTextureAnimationDataList keys;
    }
    [Serializable]
    public class LiveTimelineTransformData
    {
        public string name;
        public LiveTimelineKeyTransformDataList keys;
        public byte enablePosition;
        public byte enableRotate;
        public byte enableScale;
    }
    [Serializable]
    public class LiveTimelineRendererData
    {
        public string name;
        public LiveTimelineKeyRendererDataList keys;
    }
    [Serializable]
    public class LiveTimelineObjectData
    {
        public string name;
        public LiveTimelineKeyObjectDataList keys;
        public byte enablePosition;
        public byte enableRotate;
        public byte enableScale;
    }
    [Serializable]
    public class LiveTimelineWaveObjectData
    {
        public string name;
        public LiveTimelineKeyWaveObjectDataList keys;
    }
    [Serializable]
    public class LiveTimelineAudienceData
    {
        public string name;
        public LiveTimelineKeyAudienceDataList keys;
        public int _objectIndex;
    }
    [Serializable]
    public class LiveTimelinePropsData
    {
        public string name;
        public LiveTimelineKeyPropsDataList keys;
        public byte _applyVariation;
        public int _variationId;
    }
    [Serializable]
    public class LiveTimelinePropsAttachData
    {
        public string name;
        public LiveTimelineKeyPropsAttachDataList keys;
        public byte _applyVariation;
        public int _variationId;
    }
    [Serializable]
    public class LiveTimelineParentConstraintData
    {
        public LiveTimelineKeyParentConstraintDataList keys;
        public int _objectType;
        public int _charaIndex;
        public int _dressIndex;
        public int _propsIndex;
        public string _stageObjectName;
        public int _stageObjectNameHash;
    }
    [Serializable]
    public class LiveTimelineProjectorData
    {
        public string name;
        public LiveTimelineKeyProjectorDataList keys;
    }
    [Serializable]
    public class LiveTimelineFacialData
    {
        public LiveTimelineKeyFacialFaceDataList faceKeys;
        public LiveTimelineKeyFacialMouthDataList mouthKeys;
        public LiveTimelineKeyFacialEyeDataList eyeKeys;
        public LiveTimelineKeyFacialEyebrowDataList eyebrowKeys;
        public LiveTimelineKeyFacialEyeTrackDataList eyeTrackKeys;
        public LiveTimelineKeyFacialEarDataList earKeys;
        public LiveTimelineKeyFacialEffectDataList effectKeys;
        public LiveTimelineKeyTailMotionDataList tailMotionKeys;
    }
    [Serializable]
    public class LiveTimelineTransmittedLightMaskData
    {
        public string name;
        public LiveTimelineKeyTransmittedLightMaskDataList keys;
    }
    [Serializable]
    public class LiveTimelineFormationOffsetData
    {
        public LiveTimelineKeyFormationOffsetDataList centerKeys;
        public LiveTimelineKeyFormationOffsetDataList left1Keys;
        public LiveTimelineKeyFormationOffsetDataList right1Keys;
        public LiveTimelineKeyFormationOffsetDataList left2Keys;
        public LiveTimelineKeyFormationOffsetDataList right2Keys;
        public LiveTimelineKeyFormationOffsetDataList place06Keys;
        public LiveTimelineKeyFormationOffsetDataList place07Keys;
        public LiveTimelineKeyFormationOffsetDataList place08Keys;
        public LiveTimelineKeyFormationOffsetDataList place09Keys;
        public LiveTimelineKeyFormationOffsetDataList place10Keys;
        public LiveTimelineKeyFormationOffsetDataList place11Keys;
        public LiveTimelineKeyFormationOffsetDataList place12Keys;
        public LiveTimelineKeyFormationOffsetDataList place13Keys;
        public LiveTimelineKeyFormationOffsetDataList place14Keys;
        public LiveTimelineKeyFormationOffsetDataList place15Keys;
        public LiveTimelineKeyFormationOffsetDataList place16Keys;
        public LiveTimelineKeyFormationOffsetDataList place17Keys;
        public LiveTimelineKeyFormationOffsetDataList place18Keys;
        public LiveTimelineKeyFormationOffsetDataList place19Keys;
        public LiveTimelineKeyFormationOffsetDataList place20Keys;
    }
    [Serializable]
    public class LiveTimelineVolumeLightData
    {
        public string name;
        public LiveTimelineKeyVolumeLightDataList keys;
    }
    [Serializable]
    public class LiveTimelineHdrBloomData
    {
        public string name;
        public LiveTimelineKeyHdrBloomDataList keys;
    }
    [Serializable]
    public class LiveTimelineParticleData
    {
        public string name;
        public LiveTimelineKeyParticleDataList keys;
    }
    [Serializable]
    public class LiveTimelineParticleGroupData
    {
        public string name;
        public LiveTimelineKeyParticleGroupDataList keys;
    }
    [Serializable]
    public class LiveTimelineWashLightData
    {
        public string name;
        public LiveTimelineKeyWashLightDataList keys;
        public byte _isAllSettings;
    }
    [Serializable]
    public class LiveTimelineLaserData
    {
        public string name;
        public LiveTimelineKeyLaserDataList keys;
        public int _objectIndex;
        public int _materialIndex;
    }
    [Serializable]
    public class LiveTimelineBlinkLightData
    {
        public string name;
        public LiveTimelineKeyBlinkLightDataList keys;
        public byte _useWashLightBlendMode;
    }
    [Serializable]
    public class LiveTimelineUVScrollLightData
    {
        public string name;
        public LiveTimelineKeyUVScrollLightDataList keys;
    }
    [Serializable]
    public class LiveTimelineFacialToonData
    {
        public LiveTimelineKeyFacialToonDataList centerKeys;
        public LiveTimelineKeyFacialToonDataList left1Keys;
        public LiveTimelineKeyFacialToonDataList right1Keys;
        public LiveTimelineKeyFacialToonDataList left2Keys;
        public LiveTimelineKeyFacialToonDataList right2Keys;
        public LiveTimelineKeyFacialToonDataList motion5Keys;
        public LiveTimelineKeyFacialToonDataList motion6Keys;
        public LiveTimelineKeyFacialToonDataList motion7Keys;
        public LiveTimelineKeyFacialToonDataList motion8Keys;
        public LiveTimelineKeyFacialToonDataList motion9Keys;
        public LiveTimelineKeyFacialToonDataList motion10Keys;
        public LiveTimelineKeyFacialToonDataList motion11Keys;
        public LiveTimelineKeyFacialToonDataList motion12Keys;
        public LiveTimelineKeyFacialToonDataList motion13Keys;
        public LiveTimelineKeyFacialToonDataList motion14Keys;
        public LiveTimelineKeyFacialToonDataList motion15Keys;
        public LiveTimelineKeyFacialToonDataList motion16Keys;
        public LiveTimelineKeyFacialToonDataList motion17Keys;
        public LiveTimelineKeyFacialToonDataList motion18Keys;
        public LiveTimelineKeyFacialToonDataList motion19Keys;
    }
    [Serializable]
    public class LiveTimelineGlobalLightData
    {
        public string name;
        public LiveTimelineKeyGlobalLightDataList keys;
    }
    [Serializable]
    public class LiveTimelineGlobalFogData
    {
        public string name;
        public LiveTimelineKeyGlobalFogDataList keys;
    }
    [Serializable]
    public class LiveTimelineColorCorrectionData
    {
        public string name;
        public LiveTimelineKeyColorCorrectionDataList keys;
    }
    [Serializable]
    public class LiveTimelinePreColorCorrectionData
    {
        public string name;
        public LiveTimelineKeyPreColorCorrectionDataList keys;
    }
    [Serializable]
    public class LiveTimelineLightShaftsData
    {
        public string name;
        public LiveTimelineKeyLightShaftsDataList keys;
    }
    [Serializable]
    public class LiveTimelineLensFlareData
    {
        public string name;
        public LiveTimelineKeyLensFlareDataList keys;
    }
    [Serializable]
    public class LiveTimelineEnvironmentData
    {
        public string name;
        public LiveTimelineKeyStageEnvironmentDataList keys;
    }
    [Serializable]
    public class LiveTimelineMirrorReflectionData
    {
        public string name;
        public LiveTimelineKeyMirrorReflectionDataList keys;
        public int _baseCameraType;
        public int _baseCameraIndex;
    }
    [Serializable]
    public class LiveTimelineSweatLocatorData
    {
        public string name;
        public LiveTimelineKeySweatLocatorDataList keys;
    }
    [Serializable]
    public class LiveTimelineEffectData
    {
        public string name;
        public LiveTimelineKeyEffectDataList keys;
        public byte _applyVariation;
        public int _variationId;
        public string _folder;
    }
    [Serializable]
    public class LiveTimelineContactEffectData
    {
        public string name;
        public LiveTimelineKeyContactEffectDataList keys;
        public string _folder;
        public CharaFootGroundData _charaFootGroundData;
    }
    [Serializable]
    public class LiveTimelineRayHitEffectData
    {
        public string name;
        public LiveTimelineKeyRayHitEffectDataList keys;
        public string _folder;
        public float _effectDuration;
    }
    [Serializable]
    public class LiveTimelineSpotlight3dData
    {
        public string name;
        public LiveTimelineKeySpotlight3dDataList keys;
        public int _characterIndex;
        public int _assetId;
    }
    [Serializable]
    public class LiveTimelineCharaNodeData
    {
        public string name;
        public LiveTimelineKeyCharaNodeDataList keys;
    }
    [Serializable]
    public class LiveTimelineCharaNodeOffsetData
    {
        public string name;
        public LiveTimelineKeyCharaNodeOffsetDataList keys;
        public int _characterIndex;
    }
    [Serializable]
    public class LiveTimelineChromaticAberrationData
    {
        public string name;
        public LiveTimelineKeyChromaticAberrationDataList keys;
    }
    [Serializable]
    public class LiveTimelineLightProjectionData
    {
        public string name;
        public LiveTimelineKeyLightProjectionDataList keys;
        public int ContentType;
    }
    [Serializable]
    public class LiveTimelineBillboardData
    {
        public string name;
        public LiveTimelineKeyBillboardDataList keys;
    }
    [Serializable]
    public class LiveTimelineAdditionalLight
    {
        public string name;
        public LiveTimelineKeyAdditionalLightList keys;
    }
    [Serializable]
    public class LiveTimelineMobControlData
    {
        public string name;
        public int GroupIndex;
        public LiveTimelineKeyMobControlDataList Keys;
    }
    [Serializable]
    public class LiveTimelineCyalumeControlData
    {
        public string name;
        public int GroupIndex;
        public LiveTimelineKeyCyalumeControlDataList Keys;
    }
    [Serializable]
    public class LiveTimelineCharaWindData
    {
        public LiveTimelineKeyCharaWindDataList centerKeys;
        public LiveTimelineKeyCharaWindDataList left1Keys;
        public LiveTimelineKeyCharaWindDataList right1Keys;
        public LiveTimelineKeyCharaWindDataList left2Keys;
        public LiveTimelineKeyCharaWindDataList right2Keys;
        public LiveTimelineKeyCharaWindDataList place06Keys;
        public LiveTimelineKeyCharaWindDataList place07Keys;
        public LiveTimelineKeyCharaWindDataList place08Keys;
        public LiveTimelineKeyCharaWindDataList place09Keys;
        public LiveTimelineKeyCharaWindDataList place10Keys;
        public LiveTimelineKeyCharaWindDataList place11Keys;
        public LiveTimelineKeyCharaWindDataList place12Keys;
        public LiveTimelineKeyCharaWindDataList place13Keys;
        public LiveTimelineKeyCharaWindDataList place14Keys;
        public LiveTimelineKeyCharaWindDataList place15Keys;
        public LiveTimelineKeyCharaWindDataList place16Keys;
        public LiveTimelineKeyCharaWindDataList place17Keys;
        public LiveTimelineKeyCharaWindDataList place18Keys;
        public LiveTimelineKeyCharaWindDataList place19Keys;
        public LiveTimelineKeyCharaWindDataList place20Keys;
    }
    [Serializable]
    public class LiveTimelineCharaPartsData
    {
        public LiveTimelineKeyCharaPartsDataList centerKeys;
        public LiveTimelineKeyCharaPartsDataList left1Keys;
        public LiveTimelineKeyCharaPartsDataList right1Keys;
        public LiveTimelineKeyCharaPartsDataList left2Keys;
        public LiveTimelineKeyCharaPartsDataList right2Keys;
        public LiveTimelineKeyCharaPartsDataList place06Keys;
        public LiveTimelineKeyCharaPartsDataList place07Keys;
        public LiveTimelineKeyCharaPartsDataList place08Keys;
        public LiveTimelineKeyCharaPartsDataList place09Keys;
        public LiveTimelineKeyCharaPartsDataList place10Keys;
        public LiveTimelineKeyCharaPartsDataList place11Keys;
        public LiveTimelineKeyCharaPartsDataList place12Keys;
        public LiveTimelineKeyCharaPartsDataList place13Keys;
        public LiveTimelineKeyCharaPartsDataList place14Keys;
        public LiveTimelineKeyCharaPartsDataList place15Keys;
        public LiveTimelineKeyCharaPartsDataList place16Keys;
        public LiveTimelineKeyCharaPartsDataList place17Keys;
        public LiveTimelineKeyCharaPartsDataList place18Keys;
        public LiveTimelineKeyCharaPartsDataList place19Keys;
        public LiveTimelineKeyCharaPartsDataList place20Keys;
    }
    [Serializable]
    public class LiveTimelineCharaCollisionData
    {
        public string name;
        public LiveTimelineKeyCharaCollisionDataList keys;
    }
    [Serializable]
    public class LiveTimelineMiniCharaTransformData
    {
        public LiveTimelineKeyMiniCharaTransformDataList keys;
        public int _index;
    }
    [Serializable]
    public class LiveTimelineMiniCharaColorData
    {
        public string name;
        public LiveTimelineKeyMiniCharaColorDataList keys;
    }
    [Serializable]
    public class LiveTimelineWorkSheet : MonoBehaviour
    {
        public UnityEngine.Object m_GameObject;
        public byte m_Enabled;
        public UnityEngine.Object m_Script;
        public string m_Name;
        public string version;
        public int targetCameraIndex;
        public byte enableAtRuntime;
        public byte enableAtEdit;
        public float TotalTimeLength;
        public byte Lyrics;
        public int SheetType;
        public int SheetVariationId;
        public byte IsVariationSheet;
        public LiveTimelineKeyTimescaleDataList timescaleKeys;
        public LiveTimelineKeyCameraPositionDataList cameraPosKeys;
        public LiveTimelineKeyCameraLookAtDataList cameraLookAtKeys;
        public LiveTimelineKeyCameraFovDataList cameraFovKeys;
        public LiveTimelineKeyCameraRollDataList cameraRollKeys;
        public LiveTimelineKeyCameraMotionDataList cameraMotionKeys;
        public LiveTimelineKeyHandShakeCameraDataList handShakeCameraKeys;
        public LiveTimelineKeyEventDataList eventKeys;
        public LiveTimelineCharaMotSeqData[] charaMotSeqList;
        public LiveTimelineBgColor1Data[] bgColor1List;
        public LiveTimelineBgColor2Data[] bgColor2List;
        public LiveTimelineMonitorControlData[] monitorControlList;
        public LiveTimelineAnimationData[] animationList;
        public LiveTimelineTextureAnimationData[] textureAnimationList;
        public LiveTimelineTransformData[] transformList;
        public LiveTimelineRendererData[] rendererList;
        public LiveTimelineObjectData[] objectList;
        public LiveTimelineWaveObjectData[] waveObjectList;
        public LiveTimelineAudienceData[] audienceList;
        public LiveTimelinePropsData[] propsList;
        public LiveTimelinePropsAttachData[] propsAttachList;
        public LiveTimelineParentConstraintData[] ParentConstraintDataList;
        public LiveTimelineKeyCameraSwitcherDataList cameraSwitcherKeys;
        public LiveTimelineKeyLipSyncDataList ripSyncKeys;
        public LiveTimelineKeyLipSyncDataList ripSync2Keys;
        public LiveTimelineKeyLipSyncPatternRangeDataList LipSyncPatternRangeKeys;
        public LiveTimelineLipSyncPatternData[] LipSyncPatternDataList;
        public LiveTimelineKeyPostEffectDOFDataList postEffectDOFKeys;
        public LiveTimelineKeyPostEffectBloomDiffusionDataList postEffectBloomDiffusionKeys;
        public LiveTimelineKeyRadialBlurDataList radialBlurKeys;
        public LiveTimelineKeyPostFilmDataList postFilmKeys;
        public LiveTimelineKeyPostFilmDataList postFilm2Keys;
        public LiveTimelineKeyPostFilmDataList postFilm3Keys;
        public LiveTimelineKeyFluctuationDataList FluctuationKeys;
        public LiveTimelineKeyVortexDataList VortexKeys;
        public LiveTimelineKeyFadeDataList fadeKeys;
        public LiveTimelineKeyCameraLayerDataList cameraLayerKeys;
        public LiveTimelineProjectorData[] projecterList;
        public LiveTimelineFacialData facial1Set;
        public LiveTimelineKeyFacialEyeTrackDataList other4EyeTrackKeys;
        public LiveTimelineKeyToneCurveDataList ToneCurveKeys;
        public LiveTimelineKeyExposureDataList ExposureKeys;
        public LiveTimelineKeyTransmittedLightDataList TransmittedLightKeys;
        public LiveTimelineTransmittedLightMaskData[] transmittedLightMaskDataList;
        public LiveTimelineKeyLensDistortionDataList LensDistortionKeys;
        public LiveTimelineKeyScreenCaptureDataList ScreenCaptureDataList;
        public LiveTimelineKeyTailMotionDataList tailMotionDataList;
        public LiveTimelineFacialData[] other4FacialArray;
        public LiveTimelineKeyFacialNoiseDataList facialNoiseKeys;
        public LiveTimelineKeyCharaMotionNoiseDataList charaMotionNoiseKeys;
        public LiveTimelineFormationOffsetData formationOffsetSet;
        public LiveTimelineVolumeLightData[] volumeLightKeys;
        public LiveTimelineHdrBloomData[] hdrBloomKeys;
        public LiveTimelineParticleData[] particleList;
        public LiveTimelineParticleGroupData[] particleGroupList;
        public LiveTimelineWashLightData[] WashLightList;
        public LiveTimelineLaserData[] laserList;
        public LiveTimelineBlinkLightData[] blinkLightList;
        public LiveTimelineUVScrollLightData[] uvScrollLightList;
        public LiveTimelineFacialToonData facialToonSet;
        public LiveTimelineGlobalLightData[] globalLightDataLists;
        public LiveTimelineGlobalFogData[] globalFogDataLists;
        public LiveTimelineColorCorrectionData[] colorCorrectionDataLists;
        public LiveTimelinePreColorCorrectionData[] preColorCorrectionDataLists;
        public LiveTimelineLightShaftsData[] lightShaftsKeysLine;
        public LiveTimelineMonitorCameraLayerData[] monitorCameraLayerKeys;
        public LiveTimelineMonitorCameraPositionData[] monitorCameraPosKeys;
        public LiveTimelineMonitorCameraLookAtData[] monitorCameraLookAtKeys;
        public LiveTimelineMultiCameraLayerData[] multiCameraLayerKeys;
        public LiveTimelineMultiCameraPositionData[] multiCameraPosKeys;
        public LiveTimelineMultiCameraLookAtData[] multiCameraLookAtKeys;
        public LiveTimelineLensFlareData[] lensFlareList;
        public LiveTimelineEnvironmentData[] environmentDataLists;
        public LiveTimelineMirrorReflectionData[] MirrorReflectionDataList;
        public LiveTimelineSweatLocatorData[] sweatLocatorList;
        public LiveTimelineEffectData[] effectList;
        public LiveTimelineContactEffectData[] ContactEffectDataList;
        public LiveTimelineRayHitEffectData[] RayHitEffectDataList;
        public LiveTimelineKeyTiltShiftDataList tiltShiftKeys;
        public LiveTimelineKeyHatchingDataList hatchingKeys;
        public LiveTimelineKeyEdgeStyleDataList edgeStyleKeys;
        public LiveTimelineKeyFlashPlayerDataList flashPlayerKeys;
        public LiveTimelineKeyTitleDataList titleKeys;
        public LiveTimelineSpotlight3dData[] spotlight3dList;
        public LiveTimelineCharaNodeData[] CharaNodeDataList;
        public LiveTimelineNodeScaleData[] nodeScaleList;
        public LiveTimelineCharaNodeOffsetData[] CharaNodeOffsetDataList;
        public LiveTimelineKeyCharaFootLightDataList charaFootLightKeys;
        public LiveTimelineChromaticAberrationData[] chromaticAberrationList;
        public LiveTimelineLightProjectionData[] lightProjectionList;
        public LiveTimelineBillboardData[] billboardList;
        public LiveTimelineMultiCameraPostFilmData[] postFilm1MultiCameraKeys;
        public LiveTimelineMultiCameraPostFilmData[] postFilm2MultiCameraKeys;
        public LiveTimelineMultiCameraPostFilmData[] postFilm3MultiCameraKeys;
        public LiveTimelineMultiCameraPostEffectBloomDiffusionData[] postEffectBloomDiffusionMultiCameraKeys;
        public LiveTimelineMultiCameraColorCorrectionData[] multiCameraColorCorrectionDataLists;
        public LiveTimelineMultiCameraTiltShiftData[] multiCameraTiltShiftDataLists;
        public LiveTimelineMultiCameraRadialBlurData[] multiCameraRadialBlurDataLists;
        public LiveTimelineMultiCameraPostEffectDOFData[] postEffectDOFMultiCameraKeys;
        public LiveTimelineMultiCameraTransmittedLightData[] MultiCameraTransmittedLightDataList;
        public LiveTimelineAdditionalLight[] AdditionalLightList;
        public LiveTimelineKeyMultiLightShadowDataList MultiLightShadowKeys;
        public LiveTimelineMobControlData[] MobControlKeys;
        public LiveTimelineCyalumeControlData[] CyalumeControlKeys;
        public LiveTimelineCharaWindData charaWind;
        public LiveTimelineCharaPartsData CharaPartsKeys;
        public LiveTimelineCharaCollisionData[] CharaCollisionDataList;
        public LiveTimelineEyeCameraPositionData[] EyeCameraPosList;
        public LiveTimelineEyeCameraLookAtData[] EyeCameraLookAtList;
        public LiveTimelineKeyVoiceDataList VoiceKeys;
        public LiveTimelineKeyTransparentCameraDataList TransparentCameraKeys;
        public LiveTimelineKeyMiniCharaCameraDataList MiniCharaCameraKeys;
        public LiveTimelineMiniCharaTransformData[] MiniCharaTransformDataList;
        public LiveTimelineMiniCharaMotionData[] MiniCharaMotionDataList;
        public LiveTimelineMiniCharaColorData[] MiniCharaColorDataList;
    }
}
