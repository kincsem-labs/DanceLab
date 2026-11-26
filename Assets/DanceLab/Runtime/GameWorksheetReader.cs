using System.Collections.Generic;
using Gallop.Live.Cutt;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>
    /// One scheduled motion clip for a performer, as the game authored it.
    /// </summary>
    public struct WorksheetSegment
    {
        public string clip;
        public int start;
        public int head;
        public int length;
        public float speed;
        public bool loop;
        public bool useSecondMotion;
    }

    /// <summary>
    /// One formation offset key, which is where a slot stands and which way it
    /// faces at a point in the concert.
    /// </summary>
    public struct FormationOffset
    {
        public int frame;
        public Vector3 position;
        public float rotationY;
        public float localRotationY;
        public bool visible;
        public int interpolateType;
        public int easingType;
    }

    /// <summary>
    /// Everything the concert's worksheet says: the clip schedule and the
    /// formation offsets.
    /// </summary>
    public class Worksheet
    {
        /// <summary>The clip schedule, indexed by the worksheet's slot order.</summary>
        public List<List<WorksheetSegment>> segments = new List<List<WorksheetSegment>>();

        /// <summary>
        /// The formation offsets, indexed the same way. The game's own stage
        /// positions for each slot.
        /// </summary>
        public List<List<FormationOffset>> offsets = new List<List<FormationOffset>>();

        /// <summary>
        /// The concert's authored camera track: where the camera sits, what it
        /// looks at and how wide the lens is.
        /// </summary>
        public CameraTrack camera = new CameraTrack();
    }

    /// <summary>
    /// Reads the installed concert worksheet, which is the game's own schedule of
    /// which motion clip each performer plays and when, and where each slot
    /// stands.
    ///
    /// The worksheet lives in the cutt bundle for the concert. It is the game's
    /// own LiveTimelineWorkSheet component, and the stub assembly carries a
    /// typetree-faithful copy of that class, so the bundle deserializes into
    /// real typed fields with no extraction step.
    /// </summary>
    public static class GameWorksheetReader
    {
        /// <summary>
        /// Reads the per-performer clip schedule for a concert. The result is
        /// indexed by the worksheet's own slot order, which runs centre, left one,
        /// right one, left two, right two.
        /// </summary>
        public static List<List<WorksheetSegment>> ReadSegments(
            GameMetaReader.MetaDb meta, string dataRoot, int musicId)
        {
            return Read(meta, dataRoot, musicId).segments;
        }

        /// <summary>Reads the schedule and the formation offsets in one pass.</summary>
        public static Worksheet Read(
            GameMetaReader.MetaDb meta, string dataRoot, int musicId)
        {
            var result = new Worksheet();
            var sheetName = $"cutt/cutt_son{musicId}/son{musicId}_camera";
            var row = meta.Lookup(sheetName) ?? meta.Lookup(sheetName.ToLowerInvariant());
            if (row == null)
            {
                Debug.LogWarning($"[dancelab] no worksheet bundle {sheetName}");
                return result;
            }

            var bundle = GameMetaReader.OpenBundle(row, dataRoot);
            if (bundle == null)
            {
                Debug.LogWarning($"[dancelab] worksheet bundle did not open: {sheetName}");
                return result;
            }

            var sheet = bundle.LoadAsset<LiveTimelineWorkSheet>(sheetName);
            if (sheet == null)
            {
                foreach (var candidate in bundle.LoadAllAssets<LiveTimelineWorkSheet>())
                {
                    sheet = candidate;
                    break;
                }
            }

            if (sheet == null)
            {
                Debug.LogWarning($"[dancelab] worksheet not found in {sheetName}");
                return result;
            }

            var slots = sheet.charaMotSeqList;
            if (slots == null)
            {
                Debug.LogWarning("[dancelab] worksheet has no charaMotSeqList");
                return result;
            }

            foreach (var slot in slots)
            {
                result.segments.Add(ReadSlot(slot));
            }

            ReadFormationOffsets(sheet.formationOffsetSet, result.offsets);
            ReadCameraTrack(sheet, result.camera);

            Debug.Log($"[dancelab] worksheet son{musicId}: {result.segments.Count} slots, " +
                      $"{CountSegments(result.segments)} segments, " +
                      $"{CountOffsets(result.offsets)} formation offsets, " +
                      $"{result.camera.positions.Count} camera pos keys, " +
                      $"{result.camera.lookAts.Count} look keys, " +
                      $"{result.camera.fovs.Count} fov keys");
            return result;
        }

        /// <summary>
        /// Reads the game's own stage positions for each slot. The worksheet
        /// names them by the slot's place on the stage, and the first five are
        /// the ones DanceLab renders.
        /// </summary>
        private static void ReadFormationOffsets(
            LiveTimelineFormationOffsetData set, List<List<FormationOffset>> result)
        {
            if (set == null)
            {
                return;
            }

            // the worksheet carries a stage track for every slot a concert can
            // have, so the first five are the ones DanceLab shows and the rest
            // are the game's own extra places
            var lists = new List<LiveTimelineKeyFormationOffsetDataList>
            {
                set.centerKeys, set.left1Keys, set.right1Keys, set.left2Keys, set.right2Keys,
                set.place06Keys, set.place07Keys, set.place08Keys, set.place09Keys, set.place10Keys,
                set.place11Keys, set.place12Keys, set.place13Keys, set.place14Keys, set.place15Keys,
                set.place16Keys, set.place17Keys, set.place18Keys, set.place19Keys, set.place20Keys
            };

            foreach (var list in lists)
            {
                var offsets = new List<FormationOffset>();
                if (list?.thisList != null)
                {
                    foreach (var key in list.thisList)
                    {
                        offsets.Add(new FormationOffset
                        {
                            frame = key.frame,
                            position = new Vector3(key.Position?.x ?? 0f, key.Position?.y ?? 0f, key.Position?.z ?? 0f),
                            rotationY = key.RotationY,
                            localRotationY = key.LocalRotationY,
                            visible = key.visible != 0,
                            interpolateType = key.interpolateType,
                            easingType = key.easingType
                        });
                    }
                }

                result.Add(offsets);
            }
        }

        /// <summary>
        /// Reads the concert's authored camera track. The camera's own position
        /// keys are character-relative offsets, so the track is kept as it was
        /// authored and resolved against the dancers at playback time.
        /// </summary>
        private static void ReadCameraTrack(LiveTimelineWorkSheet sheet, CameraTrack track)
        {
            if (sheet == null || track == null)
            {
                return;
            }

            var positions = sheet.cameraPosKeys?.thisList;
            if (positions != null)
            {
                foreach (var key in positions)
                {
                    track.positions.Add(new CameraPositionKey
                    {
                        frame = key.frame,
                        interpolateType = key.interpolateType,
                        setType = key.setType,
                        position = ToVector3(key.position),
                        charaPos = ToVector3(key.charaPos),
                        charaRelativeBase = key.charaRelativeBase,
                        charaRelativeParts = key.charaRelativeParts,
                    });
                }
            }

            var lookAts = sheet.cameraLookAtKeys?.thisList;
            if (lookAts != null)
            {
                foreach (var key in lookAts)
                {
                    track.lookAts.Add(new CameraLookAtKey
                    {
                        frame = key.frame,
                        interpolateType = key.interpolateType,
                        lookAtType = key.lookAtType,
                        position = ToVector3(key.position),
                        lookAtCharaPos = key.lookAtCharaPos,
                        lookAtCharaParts = key.lookAtCharaParts,
                        charaPos = ToVector3(key.charaPos),
                    });
                }
            }

            var fovs = sheet.cameraFovKeys?.thisList;
            if (fovs != null)
            {
                foreach (var key in fovs)
                {
                    track.fovs.Add(new CameraFovKey
                    {
                        frame = key.frame,
                        interpolateType = key.interpolateType,
                        fov = key.fov,
                    });
                }
            }
        }

        /// <summary>Converts a worksheet vector into a Unity vector.</summary>
        private static Vector3 ToVector3(Vector3f value)
        {
            if (value == null)
            {
                return Vector3.zero;
            }

            return new Vector3(value.x, value.y, value.z);
        }

        /// <summary>Counts every formation offset across the slots.</summary>
        private static int CountOffsets(List<List<FormationOffset>> slots)
        {
            var count = 0;
            foreach (var slot in slots)
            {
                count += slot.Count;
            }

            return count;
        }

        /// <summary>Reads one performer's list of scheduled clips.</summary>
        private static List<WorksheetSegment> ReadSlot(LiveTimelineCharaMotSeqData slot)
        {
            var segments = new List<WorksheetSegment>();
            if (slot?.keys?.thisList == null)
            {
                return segments;
            }

            foreach (var key in slot.keys.thisList)
            {
                var segment = ReadKey(key);
                if (!string.IsNullOrEmpty(segment.clip))
                {
                    segments.Add(segment);
                }
            }

            return segments;
        }

        /// <summary>Reads one scheduled clip entry.</summary>
        private static WorksheetSegment ReadKey(LiveTimelineKeyCharaMotionData key)
        {
            var segment = new WorksheetSegment
            {
                clip = key.motionName,
                start = key.frame,
                head = key.motionHeadFrame,
                length = key.playFrameLength,
                speed = key.playSpeed,
                loop = key.loop != 0,
                useSecondMotion = key.UseSecondMotion != 0
            };

            if (segment.speed <= 0f)
            {
                segment.speed = 1f;
            }

            return segment;
        }

        /// <summary>
        /// The worksheet stores the clip as a path such as son1005/anm_liv_son1005_1st,
        /// while the game's meta database indexes the bundle under the longer
        /// 3d/motion/live/body path. The bare asset name is the part both share.
        /// </summary>
        public static string ClipAssetName(string worksheetClip)
        {
            if (string.IsNullOrEmpty(worksheetClip))
            {
                return string.Empty;
            }

            var slash = worksheetClip.LastIndexOf('/');
            return slash >= 0 ? worksheetClip.Substring(slash + 1) : worksheetClip;
        }

        private static int CountSegments(List<List<WorksheetSegment>> slots)
        {
            var count = 0;
            foreach (var slot in slots)
            {
                count += slot.Count;
            }

            return count;
        }
    }
}
