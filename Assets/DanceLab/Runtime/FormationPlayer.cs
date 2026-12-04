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

        /// <summary>
        /// True when the key carries a position the dancer can stand at. A key
        /// beyond the sentinel distance is the game's placeholder for "no
        /// position here", and a key above the jump ceiling or below the floor
        /// is not a place a dancer can be.
        /// </summary>
        public bool IsUsable(float sentinelDistance, float jumpCeiling, float stageBase)
        {
            if (Mathf.Abs(x) > sentinelDistance || Mathf.Abs(z) > sentinelDistance)
            {
                return false;
            }

            // a concert's track carries both conventions: early keys are in
            // the game's stage space, where the stage base is still on the
            // height, and later keys have the base already taken off. a key
            // that sits on the floor in either convention is a place on the
            // floor.
            if (y == 0f)
            {
                return true;
            }

            var height = y - stageBase;
            return height <= jumpCeiling && height >= 0f;
        }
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

                for (var di = 0; di < source.Count && di < 24; di++)
                {
                    var dk = source[di];
                    Debug.Log($"[dancelab] FKEY {groups[slot]} f={dk.frame} t={(dk.frame / timelineHz):F3} " +
                              $"x={dk.position.x:F3} y={dk.position.y:F3} z={dk.position.z:F3} " +
                              $"vis={dk.visible} rotY={dk.rotationY:F2}");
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
                        interp = offset.interpolateType,
                        easing = offset.easingType,
                        curve = null
                    });
                }

                keys.Sort(delegate(FormationKey a, FormationKey b) { return a.time.CompareTo(b.time); });
                tracks[groups[slot]] = keys;
            }
        }

        /// <summary>
        /// The concert's stage base height in the game's world. The lab floor
        /// sits at y=0, so a formation's height is measured from the stage it
        /// was authored against. A concert whose stage is 34.26 m up carries
        /// every formation key at that height.
        /// </summary>
        public float stageBaseHeight;

        /// <summary>
        /// Distance beyond which a formation offset is the game's placeholder
        /// rather than a position on the stage.
        /// </summary>
        public const float SentinelDistance = 50f;

        /// <summary>
        /// Height beyond which a formation offset is not a jump but bad data.
        /// </summary>
        public const float JumpCeiling = 2f;

        /// <summary>
        /// Returns the authored placement for one slot at one song time, or false
        /// when that slot has no track.
        ///
        /// Keys carrying an impossible position are skipped, so the dancer keeps
        /// the last place she could stand. A key the concert marked as a hold
        /// cuts to its own position in one frame, which is how the game plays it.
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

            // an unusable key is skipped, and the search walks back to the last
            // key the dancer could stand at
            while (index >= 0 && !keys[index].IsUsable(SentinelDistance, JumpCeiling, stageBaseHeight))
            {
                index--;
            }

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

            // the stage the concert was authored against sits above the lab
            // floor, so the height comes down to the floor the dancer stands on.
            // a key that is already on the floor carries no stage height, so
            // nothing comes off it.
            if (position.y != 0f)
            {
                position.y -= stageBaseHeight;
            }

            visible = current.visible != 0;
            return true;
        }

        /// <summary>
        /// Describes a change of place that the concert asked for by holding a
        /// key, so the change can be logged instead of being invisible.
        /// </summary>
        public struct FormationCut
        {
            public float frame;
            public float time;
            public Vector3 from;
            public Vector3 to;
            public float distance;
        }

        /// <summary>
        /// Returns the cuts the concert asked for in one group, in time order. A
        /// cut is a span the concert marked as a hold, so the dancer changes
        /// place in one frame rather than travelling.
        /// </summary>
        public List<FormationCut> Cuts(string group)
        {
            return CutsIn(group, 0f, float.MaxValue);
        }

        /// <summary>
        /// The cuts the concert asked for in one group, within a time window.
        /// The camera needs the cut that lands on a given moment, not every cut
        /// in the concert, so the window is the song time the camera is at.
        /// </summary>
        public List<FormationCut> CutsIn(string group, float fromTime, float toTime)
        {
            var cuts = new List<FormationCut>();
            List<FormationKey> keys;
            if (!tracks.TryGetValue(group ?? "", out keys) || keys.Count < 2)
            {
                return cuts;
            }

            for (var i = 1; i < keys.Count; i++)
            {
                var previous = keys[i - 1];
                var current = keys[i];
                if (current.interp != 0)
                {
                    continue;
                }

                if (current.time < fromTime || current.time > toTime)
                {
                    continue;
                }

                if (!current.IsUsable(SentinelDistance, JumpCeiling, stageBaseHeight))
                {
                    continue;
                }

                // a hidden key's position is the game's collapse point rather than
                // a place on stage, so the move into it is not a cut the dancer
                // should make
                if (current.visible == 0)
                {
                    continue;
                }

                var from = previous.Position();
                var to = current.Position();
                var distance = Vector3.Distance(from, to);
                if (distance <= 0.0001f)
                {
                    continue;
                }

                cuts.Add(new FormationCut
                {
                    frame = current.frame,
                    time = current.time,
                    from = from,
                    to = to,
                    distance = distance
                });
            }

            return cuts;
        }

        /// <summary>
        /// Returns the changes of visibility the concert asked for in one group,
        /// within a time window. a visibility change puts a performer into or
        /// takes her out of the concert's shot, so the camera has to be ready
        /// for the cast that the shot will contain.
        /// </summary>
        public List<FormationCut> ShotChangesIn(string group, float fromTime, float toTime)
        {
            var changes = new List<FormationCut>();
            List<FormationKey> keys;
            if (!tracks.TryGetValue(group ?? "", out keys) || keys.Count < 2)
            {
                return changes;
            }

            for (var i = 1; i < keys.Count; i++)
            {
                var previous = keys[i - 1];
                var current = keys[i];
                if (current.time < fromTime || current.time > toTime)
                {
                    continue;
                }

                if (previous.visible == current.visible)
                {
                    continue;
                }

                changes.Add(new FormationCut
                {
                    frame = current.frame,
                    time = current.time,
                    from = previous.Position(),
                    to = current.Position(),
                    distance = Vector3.Distance(previous.Position(), current.Position())
                });
            }

            return changes;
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
        /// Works out how far the performer has travelled between two authored keys,
        /// using the concert's own interpolation type.
        ///
        /// The game's key type is LiveCameraInterpolateType: None = 0, Linear = 1,
        /// Curve = 2, Ease = 3. The game's consumer holds the current key's value
        /// whenever the next key's type is None, and only blends for the other
        /// three. A held key is a cut, so the performer changes place in one frame
        /// instead of sliding across the floor.
        /// </summary>
        private static float Interpolation(FormationKey current, FormationKey next, float time)
        {
            if (current == null || next == null)
            {
                return 0f;
            }

            // a held key is a cut, so the blend never starts
            if (next.interp == 0)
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

            // the game blends linearly for every other type
            return Mathf.Clamp01(raw);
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
