using System;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>
    /// File-backed per-frame positioning log for debugging dancer placement.
    /// Enabled with DANCE_POS_LOG set to a writable file path. Every pose frame
    /// appends one row per slot with the authored target, the composed world
    /// spot, the clip-root correction and the rendered host position, so a
    /// teleport can be traced to the channel that wrote it without screenshots.
    /// </summary>
    internal static class PositioningDebugLog
    {
        private static StreamWriter writer;
        private static string path;

        internal static bool Enabled => !string.IsNullOrEmpty(path);

        internal static void Configure()
        {
            if (writer != null)
            {
                return;
            }

            path = Environment.GetEnvironmentVariable("DANCE_POS_LOG");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            try
            {
                writer = new StreamWriter(path, append: false) { AutoFlush = true };
                writer.WriteLine(
                    "t,slot,authored_x,authored_z,has_authored,visible,concert_visible," +
                    "host_x,host_y,host_z,world_x,world_y,world_z,corr_x,corr_z," +
                    "body_x,body_y,body_z,footL_x,footL_y,footL_z,footR_x,footR_y,footR_z," +
                    "root_x,root_y,root_z,top_y,inst_yaw_deg");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[dancelab] positioning log unavailable at {path}: {e.Message}");
                path = null;
                writer = null;
            }
        }

        // Pose-geometry extras (drawn-mesh bounds top and instance yaw) ride at
        // the end of every row so they can be compared per frame against the
        // root/body channels: a silhouette pop with a still root names either a
        // deep fold (bounds drop) or a facing flicker (yaw jump). NaN prints as
        // an empty field so CSV consumers see missing rather than a false zero.
        private static string Field(float value)
        {
            return float.IsNaN(value) ? "" : value.ToString("F3", CultureInfo.InvariantCulture);
        }

        internal static void Row(
            double time,
            string slot,
            Vector3? authored,
            bool visible,
            bool concertVisible,
            Vector3 host,
            Vector3 world,
            Vector2 rootCorrection,
            Vector3 body,
            Vector3 leftFoot,
            Vector3 rightFoot,
            Vector3 clipRoot,
            float topBoundsY = float.NaN,
            float instanceYawDeg = float.NaN)
        {
            if (!Enabled)
            {
                return;
            }

            var a = authored ?? Vector3.zero;
            writer.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0:F4},{1},{2:F4},{3:F4},{4},{5},{6},{7:F4},{8:F4},{9:F4},{10:F4},{11:F4},{12:F4},{13:F4},{14:F4}," +
                "{15:F4},{16:F4},{17:F4},{18:F4},{19:F4},{20:F4},{21:F4},{22:F4},{23:F4},{24:F4},{25:F4},{26:F4}," +
                "{27},{28}",
                time,
                slot,
                a.x, a.z,
                authored.HasValue ? 1 : 0,
                visible ? 1 : 0,
                concertVisible ? 1 : 0,
                host.x, host.y, host.z,
                world.x, world.y, world.z,
                rootCorrection.x, rootCorrection.y,
                body.x, body.y, body.z,
                leftFoot.x, leftFoot.y, leftFoot.z,
                rightFoot.x, rightFoot.y, rightFoot.z,
                clipRoot.x, clipRoot.y, clipRoot.z,
                Field(topBoundsY),
                Field(instanceYawDeg)));
        }

        internal static void Event(double time, string slot, string kind, string detail)
        {
            if (!Enabled)
            {
                return;
            }

            writer.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0:F4},{1},EVENT,{2},{3}",
                time,
                slot,
                kind,
                detail));
        }

        internal static void Close()
        {
            writer?.Dispose();
            writer = null;
        }
    }
}
