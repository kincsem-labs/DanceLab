using System;
using System.Collections.Generic;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>
    /// Builds a concert's cast from the installed game files.
    ///
    /// The launcher's pick is the primary source, because it names the performer and
    /// dress for every one of the five slots. The game's master database is the
    /// fallback for a concert launched without a pick. The meta database supplies
    /// where each body prefab and motion clip lives on disk. Nothing here is
    /// shipped with DanceLab, so a concert the game adds later works without a new
    /// cast file.
    /// </summary>
    public static class RuntimeCastBuilder
    {
        /// <summary>The five standing spots DanceLab renders, in slot order.</summary>
        private static readonly string[] SlotGroups = { "center", "left1", "right1", "left2", "right2" };

        /// <summary>
        /// The worksheet's formation group for every slot a concert can have. A
        /// concert with more than five performers keeps its extra slots in the
        /// game's own place order, so the names run on to place06 and past it.
        /// </summary>
        private static readonly string[] AllSlotGroups =
        {
            "center", "left1", "right1", "left2", "right2",
            "place06", "place07", "place08", "place09", "place10",
            "place11", "place12", "place13", "place14", "place15",
            "place16", "place17", "place18", "place19", "place20"
        };

        private static readonly float[] FallbackX = { 0f, -1.6f, 1.6f, -3f, 3f };

        /// <summary>Builds the cast for one concert, or returns null when the install cannot supply it.</summary>
        /// <param name="worksheet">
        /// The concert's own clip schedule, indexed by the worksheet's slot order.
        /// A member takes the schedule for the slot she stands in, so a concert that
        /// switches clips mid-song plays the switch the way the game authored it.
        /// </param>
        public static CastBlob Build(string persistentRoot, int musicId, int maxMembers, IClipResolver resolver,
            LauncherSelection selection, List<List<WorksheetSegment>> worksheet = null)
        {
            if (resolver == null)
            {
                return null;
            }

            var members = new List<CastMemberDef>();
            if (selection != null && selection.slots != null)
            {
                BuildFromSelection(musicId, maxMembers, resolver, selection, members, worksheet);
            }

            if (members.Count == 0)
            {
                BuildFromMaster(persistentRoot, musicId, maxMembers, resolver, members, worksheet);
            }

            if (members.Count == 0)
            {
                BuildFromInstall(persistentRoot, musicId, maxMembers, resolver, members, worksheet);
            }

            if (members.Count == 0)
            {
                return null;
            }

            ApplyWorksheet(members, worksheet);

            return new CastBlob
            {
                routine = musicId + "_1st",
                timelineHz = 60f,
                segmentFrames = 0,
                formationResource = "",
                members = members.ToArray()
            };
        }

        /// <summary>
        /// Gives each performer the clip schedule the game authored for her slot.
        /// The worksheet's frame numbers are at the concert's timeline rate, which
        /// the routine records as its timeline hertz.
        /// </summary>
        private static void ApplyWorksheet(List<CastMemberDef> members,
            List<List<WorksheetSegment>> worksheet)
        {
            if (worksheet == null || worksheet.Count == 0)
            {
                return;
            }

            foreach (var member in members)
            {
                var slot = member.sequenceIndex;
                if (slot < 0 || slot >= worksheet.Count)
                {
                    continue;
                }

                var scheduled = worksheet[slot];
                if (scheduled == null || scheduled.Count == 0)
                {
                    continue;
                }

                var segments = new List<MotionSegment>();
                foreach (var segment in scheduled)
                {
                    segments.Add(new MotionSegment
                    {
                        clip = GameWorksheetReader.ClipAssetName(segment.clip),
                        start = segment.start,
                        head = segment.head,
                        length = segment.length,
                        speed = segment.speed,
                        loop = segment.loop,
                        useSecondMotion = segment.useSecondMotion
                    });
                }

                member.segments = segments.ToArray();
            }
        }

        /// <summary>The worksheet's formation group for one slot.</summary>
        private static string SlotGroupFor(int slot)
        {
            if (slot >= 0 && slot < AllSlotGroups.Length)
            {
                return AllSlotGroups[slot];
            }

            return "center";
        }

        /// <summary>The practice floor's fallback spot for one slot.</summary>
        private static float FallbackXFor(int slot)
        {
            if (slot >= 0 && slot < FallbackX.Length)
            {
                return FallbackX[slot];
            }

            // an extra slot keeps the row's own spacing, pushed out to the side
            var side = (slot % 2 == 0) ? 1f : -1f;
            var row = (slot - FallbackX.Length) / 2 + 1;
            return side * (3f + 1.4f * row);
        }

        /// <summary>
        /// The clip the concert's worksheet names for one slot. A worksheet's slot
        /// may hold several clips over the song, and the first is the one the slot
        /// opens on.
        /// </summary>
        private static string WorksheetMotion(List<List<WorksheetSegment>> worksheet, int slot)
        {
            if (worksheet == null || slot < 0 || slot >= worksheet.Count)
            {
                return null;
            }

            var scheduled = worksheet[slot];
            if (scheduled == null || scheduled.Count == 0)
            {
                return null;
            }

            return scheduled[0].clip;
        }

        /// <summary>Builds the cast from the launcher's per-slot pick.</summary>
        private static void BuildFromSelection(int musicId, int maxMembers, IClipResolver resolver,
            LauncherSelection selection, List<CastMemberDef> members, List<List<WorksheetSegment>> worksheet)
        {
            var ordered = new List<LauncherSlot>(selection.slots);
            ordered.Sort((a, b) => a.position.CompareTo(b.position));

            foreach (var pick in ordered)
            {
                if (members.Count >= maxMembers)
                {
                    break;
                }

                if (pick.chara_id <= 0)
                {
                    continue;
                }

                var slot = pick.position - 1;
                if (slot < 0 || slot >= SlotGroups.Length)
                {
                    continue;
                }

                var dress = new LiveDressRow { charaId = pick.chara_id, id = pick.dress_id };
                var bodyBundle = resolver.ResolveBodyBundle(pick.chara_id, dress);
                if (string.IsNullOrEmpty(bodyBundle))
                {
                    Debug.LogWarning($"[dancelab] music {musicId} performer {pick.chara_id} has no body prefab in the install");
                    continue;
                }

                var clip = resolver.ResolveClip(musicId, slot, WorksheetMotion(worksheet, slot));
                if (string.IsNullOrEmpty(clip))
                {
                    Debug.LogWarning($"[dancelab] music {musicId} performer {pick.chara_id} has no motion clip in the install");
                    continue;
                }

                members.Add(new CastMemberDef
                {
                    positionId = pick.position,
                    charaId = pick.chara_id,
                    bodyBundle = bodyBundle,
                    dressId = pick.dress_id,
                    color = "",
                    sequenceIndex = slot,
                    clip = clip,
                    slotGroup = SlotGroups[slot],
                    fallbackX = FallbackX[slot],
                    fallbackZ = 0f,
                    segments = new MotionSegment[0]
                });
            }
        }

        /// <summary>Builds the cast from the game's own formation table.</summary>
        private static void BuildFromMaster(string persistentRoot, int musicId, int maxMembers, IClipResolver resolver,
            List<CastMemberDef> members, List<List<WorksheetSegment>> worksheet)
        {
            using (var master = MasterDb.Open(persistentRoot))
            {
                if (master == null)
                {
                    return;
                }

                var rows = master.RecommendedFormation(musicId);
                if (rows.Count == 0)
                {
                    Debug.LogWarning($"[dancelab] concert {musicId} has no formation rows in the master database");
                    return;
                }

                foreach (var row in rows)
                {
                    var slot = row.positionId - 1;
                    if (slot < 0 || slot >= SlotGroups.Length)
                    {
                        continue;
                    }

                    if (members.Count >= maxMembers)
                    {
                        break;
                    }

                    var dress = master.Dress(row.dressId);
                    var bodyBundle = resolver.ResolveBodyBundle(row.charaId, dress);
                    if (string.IsNullOrEmpty(bodyBundle))
                    {
                        Debug.LogWarning($"[dancelab] concert {musicId} performer {row.charaId} has no body prefab in the install");
                        continue;
                    }

                    var clip = resolver.ResolveClip(musicId, slot, WorksheetMotion(worksheet, slot));
                    if (string.IsNullOrEmpty(clip))
                    {
                        Debug.LogWarning($"[dancelab] concert {musicId} performer {row.charaId} has no motion clip in the install");
                        continue;
                    }

                    members.Add(new CastMemberDef
                    {
                        positionId = row.positionId,
                        charaId = row.charaId,
                        bodyBundle = bodyBundle,
                        dressId = row.dressId,
                        color = dress.dressColorMain ?? "",
                        sequenceIndex = slot,
                        clip = clip,
                        slotGroup = SlotGroups[slot],
                        fallbackX = FallbackX[slot],
                        fallbackZ = 0f,
                        segments = new MotionSegment[0]
                    });
                }
            }
        }

        /// <summary>
        /// Builds the cast for a concert the game stores no cast for. The player
        /// picks the performers at run time in the original game, so the install
        /// only says which characters are allowed to appear. The permitted list is
        /// used when the concert has one, and otherwise the characters the install
        /// ships a live-usable outfit for fill the five slots.
        /// </summary>
        private static void BuildFromInstall(string persistentRoot, int musicId, int maxMembers, IClipResolver resolver,
            List<CastMemberDef> members, List<List<WorksheetSegment>> worksheet)
        {
            using (var master = MasterDb.Open(persistentRoot))
            {
                if (master == null)
                {
                    return;
                }

                var permitted = master.Permission(musicId);
                var candidates = new List<int>();
                foreach (var row in permitted)
                {
                    if (!candidates.Contains(row.charaId))
                    {
                        candidates.Add(row.charaId);
                    }
                }

                if (candidates.Count == 0)
                {
                    // the game lets the player choose anyone for this song, so the
                    // performers are the characters the install dresses for live
                    candidates = master.LiveDressOwners();
                }

                if (candidates.Count == 0)
                {
                    Debug.LogWarning($"[dancelab] concert {musicId} has no performers the install can dress");
                    return;
                }

                Debug.Log($"[dancelab] concert {musicId} has no stored cast; " +
                          $"building one from {candidates.Count} install performers");

                // the permitted list can name a character the install ships no body
                // for, such as a background mob, so the wider live list backs it up
                var pool = new List<int>(candidates);
                foreach (var charaId in master.LiveDressOwners())
                {
                    if (!pool.Contains(charaId))
                    {
                        pool.Add(charaId);
                    }
                }

                // the concert's worksheet says how many slots the concert has, and
                // a concert may have more than the five the practice room shows
                var slotCount = worksheet != null && worksheet.Count > 0
                    ? worksheet.Count
                    : SlotGroups.Length;

                var next = 0;
                for (var slot = 0; slot < slotCount && members.Count < maxMembers; slot++)
                {
                    var clip = resolver.ResolveClip(musicId, slot, WorksheetMotion(worksheet, slot));
                    if (string.IsNullOrEmpty(clip))
                    {
                        Debug.LogWarning($"[dancelab] concert {musicId} slot {slot} has no motion clip in the install");
                        continue;
                    }

                    // walk the pool until a performer the install can actually show
                    // is found, so a character without a body does not eat a slot
                    CastMemberDef member = null;
                    while (member == null && next < pool.Count)
                    {
                        var charaId = pool[next++];
                        var dress = master.RaceDress(charaId);
                        var bodyBundle = resolver.ResolveBodyBundle(charaId, dress);
                        if (string.IsNullOrEmpty(bodyBundle))
                        {
                            bodyBundle = resolver.ResolveBodyBundle(charaId, new LiveDressRow { charaId = charaId });
                        }

                        if (string.IsNullOrEmpty(bodyBundle))
                        {
                            Debug.LogWarning($"[dancelab] concert {musicId} performer {charaId} has no body prefab in the install");
                            continue;
                        }

                        member = new CastMemberDef
                        {
                            positionId = slot + 1,
                            charaId = charaId,
                            bodyBundle = bodyBundle,
                            dressId = dress.id,
                            color = dress.dressColorMain ?? "",
                            sequenceIndex = slot,
                            clip = clip,
                            slotGroup = SlotGroupFor(slot),
                            fallbackX = FallbackXFor(slot),
                            fallbackZ = 0f,
                            segments = new MotionSegment[0]
                        };
                    }

                    if (member == null)
                    {
                        Debug.LogWarning($"[dancelab] concert {musicId} has no performers the install can show");
                        break;
                    }

                    members.Add(member);
                }
            }
        }

        /// <summary>Finds the body prefab and motion clip a performer needs in the install.</summary>
        public interface IClipResolver
        {
            /// <summary>Returns the body prefab bundle name for a performer, or empty.</summary>
            string ResolveBodyBundle(int charaId, LiveDressRow dress);

            /// <summary>Returns the installed motion clip name for a concert slot, or empty.</summary>
            string ResolveClip(int musicId, int slot, string worksheetMotion);
        }

        /// <summary>
        /// Resolves assets by asking the install's meta database what actually exists,
        /// so the answer is always the shipped spelling on this machine.
        /// </summary>
        public sealed class InstallResolver : IClipResolver
        {
            private readonly HashSet<string> bodyNames = new HashSet<string>();
            private readonly HashSet<string> motionNames = new HashSet<string>();

            public InstallResolver(GameMetaReader.MetaDb meta)
            {
                if (meta == null)
                {
                    return;
                }

                // the install carries more body assets than a fixed cap allows, and a
                // cap that cuts the list leaves the higher character ids invisible
                foreach (var name in meta.NamesContaining("3d/chara/body/", 100000))
                {
                    bodyNames.Add(name);
                }

                foreach (var name in meta.NamesContaining("3d/motion/live/body/", 4000))
                {
                    motionNames.Add(name);
                }
            }

            /// <summary>The body prefab names the install carries, for diagnostics.</summary>
            public int BodyNameCount => bodyNames.Count;

            /// <summary>The live motion clip names the install carries, for diagnostics.</summary>
            public int MotionNameCount => motionNames.Count;

            public string ResolveBodyBundle(int charaId, LiveDressRow dress)
            {
                // a dress owned by a character gives that character's plain body pack
                var dressChara = dress.charaId;
                if (dressChara > 0 && dressChara != charaId)
                {
                    var owned = FindBody(dressChara, 0, dressChara);
                    if (!string.IsNullOrEmpty(owned))
                    {
                        return owned;
                    }
                }

                // the performer's own body folder is the first choice. A character
                // can ship only a sub-folder, so the dress's own sub is tried first
                // and the plain folder second.
                if (dress.bodyTypeSub > 0)
                {
                    var sub = FindBody(charaId, dress.bodyTypeSub, charaId);
                    if (!string.IsNullOrEmpty(sub))
                    {
                        return sub;
                    }
                }

                var own = FindBody(charaId, 0, charaId);
                if (!string.IsNullOrEmpty(own))
                {
                    return own;
                }

                // a shared body pack follows the dress's own body type
                if (dress.bodyType > 0)
                {
                    var shared = FindBody(dress.bodyType, 0, 0);
                    if (!string.IsNullOrEmpty(shared))
                    {
                        return shared;
                    }
                }

                return null;
            }

            private string FindBody(int folderKey, int sub, int wideKey)
            {
                var plain = $"3d/chara/body/bdy{folderKey:0000}_{sub:00}/pfb_bdy{folderKey:0000}_{sub:00}";
                if (bodyNames.Contains(plain))
                {
                    return plain;
                }

                var prefix = $"3d/chara/body/bdy{folderKey:0000}_{sub:00}/pfb_bdy{folderKey:0000}_{sub:00}_";
                foreach (var name in bodyNames)
                {
                    if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        return name;
                    }
                }

                if (wideKey > 0 && wideKey != folderKey)
                {
                    var wide = $"3d/chara/body/bdy{wideKey:0000}_00/pfb_bdy{wideKey:0000}_00";
                    if (bodyNames.Contains(wide))
                    {
                        return wide;
                    }
                }

                // a character may ship only a sub-folder, so any sub-folder's plain
                // prefab is the last answer for them
                var folderPrefix = $"3d/chara/body/bdy{folderKey:0000}_";
                foreach (var name in bodyNames)
                {
                    if (!name.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var slash = name.LastIndexOf('/');
                    if (slash < 0)
                    {
                        continue;
                    }

                    var leaf = name.Substring(slash + 1);
                    if (leaf.StartsWith("pfb_bdy", StringComparison.OrdinalIgnoreCase) &&
                        !leaf.Contains("cloth"))
                    {
                        return name;
                    }
                }

                return null;
            }

            public string ResolveClip(int musicId, int slot, string worksheetMotion)
            {
                var leaf = LeafForSlot(musicId, slot, worksheetMotion);
                if (leaf == null)
                {
                    return null;
                }

                var plain = $"3d/motion/live/body/son{musicId:0000}/{leaf}";
                if (motionNames.Contains(plain))
                {
                    // the runtime matches clips by their asset name, not by path
                    return leaf;
                }

                // the install may spell the slot with a different case, such as the
                // worksheet's uppercase R against the install's lowercase r, so look
                // for the same leaf without caring about case
                string match = null;
                foreach (var name in motionNames)
                {
                    var candidate = name.Substring(name.LastIndexOf('/') + 1);
                    if (!string.Equals(candidate, leaf, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (match != null)
                    {
                        // two bundles claim the slot, so neither can be trusted
                        return null;
                    }

                    match = candidate;
                }

                if (match != null)
                {
                    return match;
                }

                // the slot may only exist as a variant, so fall back to a prefix
                // match and accept it only when one bundle answers
                var prefix = leaf + "_";
                match = null;
                foreach (var name in motionNames)
                {
                    var candidate = name.Substring(name.LastIndexOf('/') + 1);
                    if (!candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (match != null)
                    {
                        return null;
                    }

                    match = candidate;
                }

                return match;
            }

            /// <summary>
            /// The clip a slot dances. The concert's own worksheet names the clip
            /// for every slot, and a concert may use any number of slots, so the
            /// worksheet is the source. The fixed slot naming is only the fallback
            /// for a concert whose worksheet is missing.
            /// </summary>
            private string LeafForSlot(int musicId, int slot, string worksheetMotion)
            {
                if (!string.IsNullOrEmpty(worksheetMotion))
                {
                    var leaf = worksheetMotion.Substring(worksheetMotion.LastIndexOf('/') + 1);
                    if (motionNames.Contains($"3d/motion/live/body/son{musicId:0000}/{leaf}"))
                    {
                        return leaf;
                    }

                    // the worksheet's spelling may differ from the install's by case
                    // alone, such as its uppercase R against the install's lowercase r
                    foreach (var name in motionNames)
                    {
                        var candidate = name.Substring(name.LastIndexOf('/') + 1);
                        if (string.Equals(candidate, leaf, StringComparison.OrdinalIgnoreCase))
                        {
                            return candidate;
                        }
                    }

                    // the worksheet's clip may be a variant the install spells
                    // differently, so a prefix match answers when one bundle does
                    string match = null;
                    foreach (var name in motionNames)
                    {
                        var candidate = name.Substring(name.LastIndexOf('/') + 1);
                        if (!candidate.StartsWith(leaf + "_", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (match != null)
                        {
                            return null;
                        }

                        match = candidate;
                    }

                    if (match != null)
                    {
                        return match;
                    }
                }

                var suffix = SlotSuffix(slot);
                if (suffix == null)
                {
                    return null;
                }

                return $"anm_liv_son{musicId:0000}_{suffix}";
            }

            private static string SlotSuffix(int slot)
            {
                switch (slot)
                {
                    case 0: return "1st";
                    case 1: return "2nd";
                    case 2: return "3rd";
                    case 3: return "l";
                    case 4: return "r";
                    default: return null;
                }
            }
        }
    }
}
