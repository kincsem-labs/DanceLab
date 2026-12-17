using System.Collections.Generic;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>Holds the song-to-stage-id table shipped as a small resource blob.</summary>
    public sealed class StageMapBlob
    {
        public Dictionary<string, string> songs;
    }

    /// <summary>
    /// Chooses which stage a routine plays on. The synthetic practice room stays the
    /// default; DANCE_STAGE=&lt;stageId&gt; (for example live10112) opts into the game's
    /// own concert venue loaded from the local install. Unknown or absent values fall
    /// back to the room so a typo never blanks the scene.
    /// </summary>
    public static class StageSelector
    {
        public const string RoomStage = "room";

        public static string Select(string routineId)
        {
            var raw = System.Environment.GetEnvironmentVariable("DANCE_STAGE");
            if (string.IsNullOrEmpty(raw))
            {
                return RoomStage;
            }

            var wanted = raw.Trim().ToLowerInvariant();
            if (wanted == RoomStage)
            {
                return RoomStage;
            }

            var map = LoadMap();
            if (map != null && !string.IsNullOrEmpty(routineId))
            {
                var song = routineId.Split('_')[0];
                if (map.songs != null &&
                    map.songs.TryGetValue(song, out var stageId) &&
                    stageId.ToLowerInvariant() == wanted)
                {
                    return stageId;
                }
            }

            // accept any well-formed live venue id directly even if the song table
            // does not list it, so stages from newer installs remain selectable
            if (wanted.StartsWith("live") && wanted.Length > 4)
            {
                return wanted;
            }

            Debug.LogWarning($"[dancelab] unknown stage '{raw}', falling back to the practice room");
            return RoomStage;
        }

        public static StageMapBlob LoadMap()
        {
            var asset = Resources.Load<TextAsset>("dance/stages");
            if (asset == null)
            {
                return null;
            }
            return JsonUtility.FromJson<StageMapBlob>(asset.text);
        }
    }
}
