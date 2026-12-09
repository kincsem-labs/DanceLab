// generated from the game's own typetree node dump: field names, types and
// order match the serialized format exactly, so bundle data binds with no
// extraction step.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Gallop.Live.Cutt
{
    [Serializable]
    public class LiveTimelineCharacterSettings
    {
        public int[] motionSequenceIndices;
        public byte[] useHighPolygonModel;
        public byte[] useHighPolygonModelForLightMode;
        public byte[] useWetTexture;
        public byte[] UseDirtTextureArray;
        public int[] EyeReflectionTextureSizeRateArray;
    }
    [Serializable]
    public class LiveTimelinePropsSettings
    {
        public PropsDataGroup[] propsDataGroup;
        public int propsDataGroupCount;
    }
    [Serializable]
    public class LiveTimelineSunShaftsSettings
    {
        public int resolution;
        public int screenBlendMode;
        public ColorRGBA sunColor;
        public float sunPower;
        public float sunCenterBrightness;
        public float sunCenterMultiplex;
        public float intensity;
        public float fadeStart;
        public float fadeMix;
        public float blackLevel;
        public float komorebiRate;
        public float blurRadius;
        public int blurIterations;
        public byte isEnabledBorderClear;
    }
    [Serializable]
    public class LiveTimelineHdrBloomSettings
    {
        public int bloomBlurIterations;
    }
    [Serializable]
    public class LiveTimelineCharacterOptionSettings
    {
        public string[] optionName;
    }
    [Serializable]
    public class LiveTimelineIndirectLightShaftsSettings
    {
        public int id;
        public int shaftType;
        public int shaftTextureNameLength;
        public string[] shaftTextureNames;
    }
    [Serializable]
    public class LiveTimelineProjectorSettings
    {
        public byte IsEnabledProjectorObjectForLightMode;
    }
    [Serializable]
    public class LiveTimelineLensFlareSetting
    {
        public FlareDataGroup[] flareDataGroup;
        public int flareDataGroupCount;
        public float lightStandard;
        public float underLimit;
    }
    [Serializable]
    public class LiveTimelineStageObjectsSettings
    {
        public int objectCount;
        public Object[] objectData;
    }
    [Serializable]
    public class LiveTimelineDebugSettings
    {
        public byte isCheckCharacterPosition;
    }
    [Serializable]
    public class LiveTimelineData : MonoBehaviour
    {
        public UnityEngine.Object m_GameObject;
        public byte m_Enabled;
        public UnityEngine.Object m_Script;
        public string m_Name;
        public string version;
        public int timeLength;
        public int characterPositionMode;
        public string[] spotLightPrefabNames;
        public string spotLightParentName;
        public string[] shadowPrefabNames;
        public LiveTimelineCharacterSettings characterSettings;
        public LiveTimelinePropsSettings propsSettings;
        public LiveTimelineSunShaftsSettings sunShaftsSettings;
        public LiveTimelineHdrBloomSettings hdrBloomSettings;
        public LiveTimelineCharacterOptionSettings characterOptionSettings;
        public LiveTimelineIndirectLightShaftsSettings indirectLightShaftsSettings;
        public LiveTimelineMultiCameraSettings multiCameraSettings;
        public LiveTimelineMonitorCameraSettings MonitorCameraSettings;
        public LiveTimelineProjectorSettings ProjectorSettings;
        public UnityEngine.Object[] worksheetList;
        public int FacialLineType;
        public byte isUseHQParticle;
        public string[] particlePrefabNames;
        public string[] mirrorScanLightBodyPrefabNames;
        public LiveTimelineLensFlareSetting lensFlareSetting;
        public float maxForcalSize;
        public byte isUseMirrorScanMotionDictionary;
        public byte isUseGameSettingToParticle;
        public Vector3f StageArenaPosition;
        public byte IsChangedCharaLayerOnlyMirrorRendering;
        public byte IsRenderMirrorObjectOnlyOnBaseCamera;
        public byte UseDepthOnlyCube;
        public int DepthOnlyCubeCount;
        public LiveTimelineStageObjectsSettings stageObjectsSettings;
        public LiveTimelineDebugSettings debugSettings;
    }
    [Serializable]
    public class LiveTimelineMultiCameraSettings
    {
        public int cameraNum;
    }
    [Serializable]
    public class LiveTimelineMonitorCameraSettings
    {
        public byte IsEnabledTextureWidthRate;
        public float TextureWidthRate;
    }
    [Serializable]
    public class PropsDataGroup
    {
        public string propsName;
        public byte isCharaProps;
        public byte IsToonProp;
        public byte IsRichProp;
        public byte IsDepthWriteAlphaMesh;
        public int charaPropsMajorId;
        public int charaPropsMinorId;
        public string[] attachJointNames;
        public int[] AttachPropIdArray;
        public string[] AttachPropJointNameArray;
        public int attachJointNameCount;
        public byte hasShadow;
        public byte isInfluenceOfCharaHeight;
        public PropsConditionGroup[] propsConditionGroup;
        public int propsConditionGroupCount;
        public byte IsFlareCollisionEnabled;
        public byte isUseGenderDiffPropsId;
        public int MaleCharaPropsMajorId;
        public int MaleCharaPropsMinorId;
        public int FemaleCharaPropsMajorId;
        public int FemaleCharaPropsMinorId;
    }
    [Serializable]
    public class PropsConditionGroup
    {
        public PropsConditionData[] propsConditionData;
        public int propsConditionCount;
        public byte satisfiesAllConditions;
        public byte IsInvalid;
    }
    [Serializable]
    public class PropsConditionData
    {
        public int Type;
        public int Value;
    }
}
