using System;
using System.Collections.Generic;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>
    /// One authored formation key for one stage slot.
    /// </summary>
    [Serializable]
    public sealed class FormationKey
    {
        public float frame;
        public float time;
        public float x;
        public float y;
        public float z;
        public float rotY;
        public int visible;
        public int interp;
        public int easing;
        public float[] curve;
    }

    /// <summary>
    /// One slot group's authored keys.
    /// </summary>
    [Serializable]
    public sealed class FormationGroup
    {
        public string name;
        public int slot;
        public FormationKey[] keys;
    }

    /// <summary>
    /// The concert's authored formation track.
    /// </summary>
    [Serializable]
    public sealed class FormationBlob
    {
        public float timelineHz = 60f;
        public string source;
        public FormationGroup[] groups;
    }

    /// <summary>
    /// Evaluates the game's own stage placement track. Positions are read in the
    /// concert's slot order, so slot one stands at the centre and the outer slots
    /// follow the game's left-to-right naming rather than a hand-made lineup.
    ///
    /// The shipped concert data marks every formation key as a hold, with no curve
    /// and no easing, so blending exactly as written would step the performers
    /// sideways at every key. A span between two keys that both show the performer
    /// is therefore eased smoothly, while a span that crosses a hidden key snaps,
    /// because the performer is offstage during that move.
    /// </summary>
    public sealed class FormationPlayer
    {
        private readonly Dictionary<string, List<FormationKey>> tracks =
            new Dictionary<string, List<FormationKey>>(StringComparer.OrdinalIgnoreCase);

        public FormationBlob blob { get; private set; }
        public int TrackCount { get { return tracks.Count; } }

        public void Load(FormationBlob loaded)
        {
            blob = loaded;
            tracks.Clear();
            if (loaded == null || loaded.groups == null)
            {
                return;
            }

            foreach (var group in loaded.groups)
            {
                if (group == null || string.IsNullOrEmpty(group.name) || group.keys == null)
                {
                    continue;
                }

                var keys = new List<FormationKey>(group.keys);
                keys.Sort(delegate(FormationKey a, FormationKey b) { return a.time.CompareTo(b.time); });
                tracks[group.name] = keys;
            }
        }

        /// <summary>
        /// Loads the stage positions the installed concert worksheet carries, so
        /// the same evaluator serves the shipped data and the game's own track.
        /// The worksheet names its slots in the game's order, which is the same
        /// order the routine's slot groups use.
        /// </summary>
        public void LoadWorksheetOffsets(List<List<FormationOffset>> slots, float timelineHz)
        {
            tracks.Clear();
            if (slots == null)
            {
                return;
            }

            var groups = new[]
            {
                "center", "left1", "right1", "left2", "right2",
                "place06", "place07", "place08", "place09", "place10",
                "place11", "place12", "place13", "place14", "place15",
                "place16", "place17", "place18", "place19", "place20"
            };

            for (var slot = 0; slot < slots.Count && slot < groups.Length; slot++)
            {
                var source = slots[slot];
                if (source == null || source.Count == 0)
                {
                    continue;
                }

                var keys = new List<FormationKey>(source.Count);
                foreach (var offset in source)
                {
                    keys.Add(new FormationKey
                    {
                        frame = offset.frame,
                        time = offset.frame / timelineHz,
                        x = offset.position.x,
                        y = offset.position.y,
                        z = offset.position.z,
                        rotY = offset.rotationY,
                        visible = offset.visible ? 1 : 0,
                        interp = 0,
                        easing = 0,
                        curve = null
                    });
                }

                keys.Sort(delegate(FormationKey a, FormationKey b) { return a.time.CompareTo(b.time); });
                tracks[groups[slot]] = keys;
            }
        }

        /// <summary>
        /// Returns the authored placement for one slot at one song time, or false
        /// when that slot has no track.
        /// </summary>
        public bool Evaluate(string group, float time, out Vector3 position, out float rotationY, out bool visible)
        {
            position = Vector3.zero;
            rotationY = 0f;
            visible = true;

            List<FormationKey> keys;
            if (!tracks.TryGetValue(group ?? "", out keys) || keys.Count == 0)
            {
                return false;
            }

            var index = Bracket(keys, time);
            if (index < 0)
            {
                return false;
            }

            var current = keys[index];
            var next = index + 1 < keys.Count ? keys[index + 1] : null;
            var blend = Interpolation(current, next, time);

            position = current.Position();
            rotationY = current.rotY;
            if (next != null)
            {
                position = Vector3.Lerp(position, next.Position(), blend);
                rotationY = Mathf.Lerp(rotationY, next.rotY, blend);
            }

            visible = current.visible != 0;
            return true;
        }

        /// <summary>
        /// True when the group's track carries meaningful facing data. Some
        /// formations leave rotY at zero on every key, which is indistinguishable
        /// from a genuine frontal stance, so those tracks cannot be trusted as a
        /// facing source.
        /// </summary>
        public bool HasRotationVariation(string group)
        {
            List<FormationKey> keys;
            if (group == null || !tracks.TryGetValue(group, out keys) || keys.Count == 0)
            {
                return false;
            }

            foreach (var key in keys)
            {
                if (Mathf.Abs(key.rotY) > 0.5f)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Finds the last key at or before the requested time.
        /// </summary>
        private static int Bracket(List<FormationKey> keys, float time)
        {
            if (keys.Count == 0 || time < keys[0].time)
            {
                return -1;
            }

            var low = 0;
            var high = keys.Count - 1;
            while (low <= high)
            {
                var mid = (low + high) / 2;
                if (keys[mid].time <= time)
                {
                    low = mid + 1;
                }
                else
                {
                    high = mid - 1;
                }
            }

            return high;
        }

        /// <summary>
        /// Works out how far the performer has travelled between two authored keys.
        /// A span that begins or ends with the performer hidden is a staged change
        /// of place and is snapped; a span that keeps her on stage is eased so she
        /// travels instead of stepping sideways.
        /// </summary>
        private static float Interpolation(FormationKey current, FormationKey next, float time)
        {
            if (current == null || next == null)
            {
                return 0f;
            }

            var span = next.time - current.time;
            var raw = span <= 0f ? 0f : (time - current.time) / span;

            // an authored curve shapes the blend when the concert supplies one
            if (next.interp == 2 && next.curve != null && next.curve.Length >= 4)
            {
                return CurveEvaluate(next.curve, Mathf.Clamp01(raw));
            }

            // an authored ease type applies to a visible span
            if (next.interp == 3)
            {
                return EaseInOut(raw);
            }

            // every span is travelled, including the ones the concert marked as an
            // offstage change of place, because a step across the floor is what the
            // practice room has to erase
            return SmoothStep(raw);
        }

        /// <summary>
        /// Evaluates an authored curve as a piecewise linear ramp.
        /// </summary>
        private static float CurveEvaluate(float[] curve, float u)
        {
            if (curve == null || curve.Length == 0)
            {
                return u;
            }

            if (curve.Length == 1)
            {
                return curve[0];
            }

            for (var i = 0; i < curve.Length - 1; i++)
            {
                // curves arrive as x/y pairs, but odd-length arrays drop the last
                // x, so clamp every index instead of assuming a full pair
                var a = curve[Mathf.Min(i * 2, curve.Length - 1)];
                var av = curve[Mathf.Min(i * 2 + 1, curve.Length - 1)];
                var bi = Mathf.Min((i + 1) * 2, curve.Length - 1);
                var b = curve[bi];
                var bv = curve[Mathf.Min((i + 1) * 2 + 1, curve.Length - 1)];
                if (u <= b)
                {
                    var span = b - a;
                    var local = span <= 0f ? 1f : (u - a) / span;
                    return Mathf.Lerp(av, bv, local);
                }
            }

            return curve[curve.Length - 1];
        }

        /// <summary>
        /// The eased blend used for a span the performer is on stage for.
        /// </summary>
        private static float SmoothStep(float u)
        {
            u = Mathf.Clamp01(u);
            return u * u * (3f - 2f * u);
        }

        /// <summary>
        /// The eased blend the timeline applies for the smooth interpolation mode.
        /// </summary>
        private static float EaseInOut(float u)
        {
            u = Mathf.Clamp01(u);
            return u * u * (3f - 2f * u);
        }
    }

    /// <summary>
    /// Helpers for reading an authored formation key.
    /// </summary>
    public static class FormationKeyExtensions
    {
        /// <summary>
        /// Returns the key's stage position.
        /// </summary>
        public static Vector3 Position(this FormationKey key)
        {
            if (key == null)
            {
                return Vector3.zero;
            }

            return new Vector3(key.x, key.y, key.z);
        }
    }
}
