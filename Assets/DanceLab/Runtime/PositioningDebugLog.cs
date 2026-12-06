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
                    "host_x,host_y,host_z,world_x,world_y,world_z,corr_x,corr_z");
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[dancelab] positioning log unavailable at {path}: {e.Message}");
                path = null;
                writer = null;
            }
        }

        internal static void Row(
            double time,
            string slot,
            Vector3? authored,
            bool visible,
            bool concertVisible,
            Vector3 host,
            Vector3 world,
            Vector2 rootCorrection)
        {
            if (!Enabled)
            {
                return;
            }

            var a = authored ?? Vector3.zero;
            writer.WriteLine(string.Format(
                CultureInfo.InvariantCulture,
                "{0:F4},{1},{2:F4},{3:F4},{4},{5},{6},{7:F4},{8:F4},{9:F4},{10:F4},{11:F4},{12:F4},{13:F4},{14:F4}",
                time,
                slot,
                a.x, a.z,
                authored.HasValue ? 1 : 0,
                visible ? 1 : 0,
                concertVisible ? 1 : 0,
                host.x, host.y, host.z,
                world.x, world.y, world.z,
                rootCorrection.x, rootCorrection.y));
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
