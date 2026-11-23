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
    /// Reads the installed concert worksheet, which is the game's own schedule of
    /// which motion clip each performer plays and when.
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
            var result = new List<List<WorksheetSegment>>();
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
                result.Add(ReadSlot(slot));
            }

            Debug.Log($"[dancelab] worksheet son{musicId}: {result.Count} slots, " +
                      $"{CountSegments(result)} segments");
            return result;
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
