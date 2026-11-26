using System.Collections.Generic;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>
    /// One camera position key, as the game authored it. The position is an
    /// offset from a character anchor when setType is Character, not a world
    /// point.
    /// </summary>
    public struct CameraPositionKey
    {
        public int frame;
        public int interpolateType;
        public int setType;
        public Vector3 position;
        public Vector3 charaPos;
        public int charaRelativeBase;
        public int charaRelativeParts;
    }

    /// <summary>
    /// One camera look-at key, as the game authored it.
    /// </summary>
    public struct CameraLookAtKey
    {
        public int frame;
        public int interpolateType;
        public int lookAtType;
        public Vector3 position;
        public int lookAtCharaPos;
        public int lookAtCharaParts;
        public Vector3 charaPos;
    }

    /// <summary>
    /// One camera field-of-view key, as the game authored it.
    /// </summary>
    public struct CameraFovKey
    {
        public int frame;
        public int interpolateType;
        public float fov;
    }

    /// <summary>
    /// The concert's authored camera track: where the camera sits, what it
    /// looks at and how wide the lens is, sampled by frame.
    /// </summary>
    public class CameraTrack
    {
        public List<CameraPositionKey> positions = new List<CameraPositionKey>();
        public List<CameraLookAtKey> lookAts = new List<CameraLookAtKey>();
        public List<CameraFovKey> fovs = new List<CameraFovKey>();

        // the stage base height in the game's world; the lab floor sits at y=0
        // so both camera and dancers drop it
        public float stageHeight;

        /// <summary>Whether the track carries anything worth applying.</summary>
        public bool HasData => positions.Count > 0 || lookAts.Count > 0 || fovs.Count > 0;

        /// <summary>
        /// One camera anchor: a key that carries the tracked character's world
        /// position, plus the slot the key tracks.
        /// </summary>
        public struct CameraAnchor
        {
            /// <summary>The frame the anchor key sits on.</summary>
            public int frame;

            /// <summary>The tracked character's world position at that key.</summary>
            public Vector3 charaPos;

            /// <summary>The slot index the key tracks, or -1 when it tracks none.</summary>
            public int slot;
        }

        /// <summary>
        /// Samples the last camera key at or before a frame whose charaPos is
        /// non-zero. The game stores the tracked character's world position in
        /// each character-relative key; a zero charaPos means the key does not
        /// carry one, so the previous carrying key is the anchor.
        ///
        /// Position keys are searched before look-at keys, because the position
        /// track is the one that carries a tracked-character anchor from the
        /// first key of the concert.
        /// </summary>
        public bool LatestAnchor(int frame, out CameraAnchor anchor)
        {
            anchor = default(CameraAnchor);
            var found = false;

            for (var i = 0; i < positions.Count; i++)
            {
                var key = positions[i];
                if (key.frame > frame)
                {
                    break;
                }
                // a key carries a world anchor when its tracked-character
                // position is not fully zero; the game re-anchors per authored
                // space (stage keys carry the stage height, move keys carry
                // the floor-space world position)
                if (key.charaPos != Vector3.zero)
                {
                    anchor.frame = key.frame;
                    anchor.charaPos = key.charaPos;
                    anchor.slot = FirstSlotInMask(key.charaRelativeBase);
                    found = true;
                }
            }

            if (found)
            {
                return true;
            }

            for (var i = 0; i < lookAts.Count; i++)
            {
                var key = lookAts[i];
                if (key.frame > frame)
                {
                    break;
                }
                if (key.charaPos != Vector3.zero)
                {
                    anchor.frame = key.frame;
                    anchor.charaPos = key.charaPos;
                    anchor.slot = FirstSlotInMask(key.lookAtCharaPos);
                    found = true;
                }
            }

            return found;
        }

        /// <summary>
        /// Samples the camera's world position for a frame. A Character-relative
        /// key is resolved against the anchor the slot flags select, which is
        /// what keeps the camera's travel independent of the dancer's travel.
        /// </summary>
        public bool EvaluatePosition(
            int frame,
            System.Func<int, Vector3> anchorForSlot,
            out Vector3 position)
        {
            position = Vector3.zero;
            if (positions.Count == 0)
            {
                return false;
            }

            var index = FindSegment(positions.Count, frame, k => positions[k].frame);
            var current = positions[index];
            var next = index + 1 < positions.Count ? positions[index + 1] : current;
            // the next key's interpolateType decides how the current value blends
            // into it (0 hold, 1 linear, 2 curve)
            var blend = Blend(current.frame, next.frame, frame, next.interpolateType);

            var value = Vector3.Lerp(current.position, next.position, blend);
            if (current.setType == 0)
            {
                position = value;
                return true;
            }

            var slot = FirstSlotInMask(current.charaRelativeBase);
            // the key's own charaPos is the tracked character's world position,
            // which is the anchor a character-relative key is measured from
            var anchor = anchorForSlot != null && slot >= 0 ? anchorForSlot(slot) : current.charaPos;
            // a character-relative key is an offset from the tracked character's
            // live position, so add the anchor back to get the world position
            position = anchor + value;
            return true;
        }

        /// <summary>
        /// Samples the camera's look-at target for a frame, in the same way.
        /// </summary>
        public bool EvaluateLookAt(
            int frame,
            System.Func<int, Vector3> anchorForSlot,
            out Vector3 target)
        {
            target = Vector3.zero;
            if (lookAts.Count == 0)
            {
                return false;
            }

            var index = FindSegment(lookAts.Count, frame, k => lookAts[k].frame);
            var current = lookAts[index];
            var next = index + 1 < lookAts.Count ? lookAts[index + 1] : current;
            var blend = Blend(current.frame, next.frame, frame, next.interpolateType);

            var value = Vector3.Lerp(current.position, next.position, blend);
            if (current.lookAtType == 0)
            {
                target = value;
                return true;
            }

            var slot = FirstSlotInMask(current.lookAtCharaPos);
            var anchor = anchorForSlot != null && slot >= 0 ? anchorForSlot(slot) : current.charaPos;
            // a character-relative look-at key is an offset from the tracked
            // character's live position, so add the anchor back
            target = anchor + value;
            return true;
        }

        /// <summary>
        /// Samples the authored field of view for a frame.
        /// </summary>
        public bool EvaluateFov(int frame, out float fov)
        {
            fov = 0f;
            if (fovs.Count == 0)
            {
                return false;
            }

            var index = FindSegment(fovs.Count, frame, k => fovs[k].frame);
            var current = fovs[index];
            var next = index + 1 < fovs.Count ? fovs[index + 1] : current;
            var blend = Blend(current.frame, next.frame, frame, current.interpolateType);
            fov = Mathf.Lerp(current.fov, next.fov, blend);
            return true;
        }

        /// <summary>
        /// The blend weight from the current key to the next one. Hold keeps
        /// the current value, the other modes move toward the next one.
        /// </summary>
        private static float Blend(int currentFrame, int nextFrame, int frame, int interpolateType)
        {
            // interpolateType 0 is a hold: the key's value stays until the next
            // key, so nothing blends toward it
            if (interpolateType == 0 || nextFrame <= currentFrame)
            {
                return 0f;
            }

            var t = (frame - currentFrame) / (float)(nextFrame - currentFrame);
            return Mathf.Clamp01(t);
        }

        /// <summary>
        /// Finds the key that owns a frame, which is the last key at or before
        /// it.
        /// </summary>
        private static int FindSegment(int count, int frame, System.Func<int, int> frameOf)
        {
            var index = 0;
            for (var i = 0; i < count; i++)
            {
                if (frameOf(i) <= frame)
                {
                    index = i;
                }
                else
                {
                    break;
                }
            }

            return index;
        }

        /// <summary>
        /// The lowest slot index a bitmask selects, which is the one the game
        /// anchors the camera to.
        /// </summary>
        private static int FirstSlotInMask(int mask)
        {
            if (mask <= 0)
            {
                return -1;
            }

            for (var slot = 0; slot < 32; slot++)
            {
                if ((mask & (1 << slot)) != 0)
                {
                    return slot;
                }
            }

            return -1;
        }
    }
}
