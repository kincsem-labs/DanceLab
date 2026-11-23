using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>
    /// Owns the background music for a concert: it resolves the game's karaoke bank
    /// for the concert id, decodes it off the main thread and plays it from a known
    /// song time so the routine and the music agree.
    ///
    /// The routine driver owns the choreography clock, so this player follows it
    /// rather than driving it: <see cref="SyncTo"/> nudges the audio source toward
    /// the routine's own song time whenever the two drift apart.
    /// </summary>
    public sealed class InstrumentalPlayer : MonoBehaviour
    {
        /// <summary>Where the game data lives on this machine.</summary>
        public string dataRoot =
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) +
            "/Umamusume/umamusume_Data/Persistent";

        /// <summary>The concert whose karaoke bank plays.</summary>
        public int songId = 1004;

        /// <summary>Song time the playback starts at, in seconds.</summary>
        public float startOffsetSeconds = 0f;

        /// <summary>Volume of the music bed.</summary>
        [Range(0f, 1f)] public float volume = 1f;

        /// <summary>
        /// How far the audio may drift from the routine clock before it is nudged
        /// back, in seconds. Zero disables the correction entirely.
        /// </summary>
        public float syncToleranceSeconds = 0.08f;

        /// <summary>How hard the nudge pulls the audio back onto the routine clock.</summary>
        [Range(0f, 1f)] public float syncStrength = 0.25f;

        /// <summary>The source the music plays through.</summary>
        public AudioSource Source { get; private set; }

        /// <summary>The clip carrying the decoded instrumental.</summary>
        public AudioClip Clip { get; private set; }

        /// <summary>The meta row name of the bank that was actually used.</summary>
        public string BankName { get; private set; }

        /// <summary>True once the bank is decoded and the music is playing.</summary>
        public bool Playing => Source != null && Source.clip != null && Source.isPlaying;

        /// <summary>
        /// The song time the audio itself believes it is at, in seconds. This is the
        /// figure a harness compares against the routine driver's own clock.
        /// </summary>
        public float AudioTime => Source != null && Source.clip != null ? Source.time : 0f;

        /// <summary>Sample rate of the decoded bank, in hertz.</summary>
        public int SampleRate { get; private set; }

        /// <summary>Channel count of the decoded bank.</summary>
        public int Channels { get; private set; }

        /// <summary>Length of the decoded bank, in seconds.</summary>
        public float ClipLength => Clip != null ? Clip.length : 0f;

        /// <summary>Raised on the main thread once the decode completes.</summary>
        public event Action<bool> Ready;

        /// <summary>Raised on the main thread when the decode fails.</summary>
        public event Action<string> Failed;

        private Task<PcmBuffer?> decodeTask;
        private CancellationTokenSource cancel;
        private int decodedSongId = -1;
        private bool anchored;
        private bool playingRequested;

        private void Awake()
        {
            var override_root = System.Environment.GetEnvironmentVariable("DANCE_DATA_ROOT");
            if (!string.IsNullOrEmpty(override_root))
            {
                dataRoot = override_root;
            }
        }

        /// <summary>
        /// Resolves the karaoke bank for the concert id and starts decoding it on a
        /// worker thread. Returns false when the meta database carries no bank.
        /// </summary>
        public bool BeginDecode()
        {
            // a decode is already running, so there is nothing left to start
            if (decodeTask != null)
            {
                return true;
            }

            var row = ResolveBankRow();
            if (row == null)
            {
                Fail($"no karaoke bank in the meta database for song {songId}");
                return false;
            }

            BankName = row.name;
            var path = Path.Combine(dataRoot, "dat", row.hash.Substring(0, 2), row.hash);
            if (!File.Exists(path))
            {
                Fail($"karaoke bank file missing on disk: {path}");
                return false;
            }

            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            decodedSongId = songId;

            // everything below is file io plus pure cpu work with no unity api, so
            // the whole job runs on a worker and never stalls the main thread.
            decodeTask = Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var bank = ReadBank(path, row.key);
                token.ThrowIfCancellationRequested();
                var waves = LiveAudio.ParseAfs2(bank);
                if (waves.Count == 0)
                {
                    throw new InvalidDataException("bank is not an afs2 container");
                }
                return (PcmBuffer?)LiveAudio.DecodeWavePcm(bank, waves[0]);
            }, token);

            Debug.Log($"[dancelab] karaoke bank {row.name} decoding on a worker");
            return true;
        }

        /// <summary>
        /// Reads the raw bank from disk and undoes the game's xor scramble when the
        /// meta row carries a key.
        /// </summary>
        public static byte[] ReadBank(string path, long key)
        {
            var bank = File.ReadAllBytes(path);
            if (LooksLikeAfs2(bank))
            {
                return bank;
            }
            if (key == 0)
            {
                return bank;
            }

            byte[] base_key =
            {
                0x53, 0x2B, 0x46, 0x31, 0xE4, 0xA7, 0xB9, 0x47, 0x3E, 0x7C, 0xFB
            };
            var key_bytes = BitConverter.GetBytes(key);
            var scramble = new byte[88];
            for (var i = 0; i < 11; i++)
            {
                for (var j = 0; j < 8; j++)
                {
                    scramble[i * 8 + j] = (byte)(base_key[i] ^ key_bytes[j]);
                }
            }
            for (var pos = 256; pos < bank.Length; pos++)
            {
                bank[pos] ^= scramble[(int)(pos % 88)];
            }
            return bank;
        }

        private static bool LooksLikeAfs2(byte[] bank)
        {
            return bank != null && bank.Length >= 4 &&
                   bank[0] == 'A' && bank[1] == 'F' && bank[2] == 'S' && bank[3] == '2';
        }

        /// <summary>
        /// Finds the karaoke bank row for the current song id, preferring the
        /// instrument-leaning _02 take and falling back to _01.
        /// </summary>
        public GameMetaReader.AssetRow ResolveBankRow()
        {
            using var meta = GameMetaReader.MetaDb.Open(Path.Combine(dataRoot, "meta"));
            if (meta == null)
            {
                return null;
            }

            // the concert's own takes in preference order: the instrument-leaning
            // oke_02, then oke_01, then the preview take, then any other bank the
            // install carries, so a concert whose oke_02 bundle was never downloaded
            // still plays something
            var banks = new List<string>();
            foreach (var name in meta.NamesUnder($"sound/l/{songId}/", 200))
            {
                if (name.EndsWith(".awb"))
                {
                    banks.Add(name);
                }
            }

            foreach (var suffix in new[] { $"_{songId}_oke_02.", $"_{songId}_oke_01.", $"_{songId}_preview_02." })
            {
                foreach (var name in banks)
                {
                    if (!name.Contains(suffix))
                    {
                        continue;
                    }

                    var row = meta.Lookup(name);
                    if (row != null && File.Exists(Path.Combine(dataRoot, "dat", row.hash.Substring(0, 2), row.hash)))
                    {
                        return row;
                    }
                }
            }

            foreach (var name in banks)
            {
                var row = meta.Lookup(name);
                if (row != null && File.Exists(Path.Combine(dataRoot, "dat", row.hash.Substring(0, 2), row.hash)))
                {
                    Debug.Log($"[dancelab] no oke or preview bank on disk for song {songId}; using {name}");
                    return row;
                }
            }

            return null;
        }

        /// <summary>
        /// Starts playback at the given song-time offset once the decode lands. Safe
        /// to call before the decode finishes; the playback begins when it is ready.
        /// </summary>
        public void PlayFrom(float songSeconds)
        {
            startOffsetSeconds = Mathf.Max(0f, songSeconds);
            playingRequested = true;

            if (decodeTask == null)
            {
                BeginDecode();
            }

            if (decodeTask != null && decodeTask.Status == TaskStatus.RanToCompletion)
            {
                CompleteDecode(decodeTask);
            }
        }

        private void Update()
        {
            if (decodeTask == null)
            {
                return;
            }

            if (decodeTask.IsFaulted)
            {
                var reason = decodeTask.Exception?.InnerException?.Message ?? "unknown decode failure";
                decodeTask = null;
                Fail(reason);
                return;
            }

            if (decodeTask.IsCompleted)
            {
                CompleteDecode(decodeTask);
            }
        }

        /// <summary>Moves the finished decode onto the audio source.</summary>
        private void CompleteDecode(Task<PcmBuffer?> task)
        {
            PcmBuffer? decoded;
            try
            {
                decoded = task.Result;
            }
            catch (Exception e)
            {
                decodeTask = null;
                Fail(e.InnerException?.Message ?? e.Message);
                return;
            }

            decodeTask = null;
            if (!decoded.HasValue || decoded.Value.samples == null || decoded.Value.samples.Length == 0)
            {
                Fail("karaoke decode produced no samples");
                return;
            }

            var pcm = decoded.Value;
            SampleRate = pcm.rate;
            Channels = pcm.channels;
            Clip = LiveAudio.ToClip(pcm, $"oke_{decodedSongId}");

            if (Source == null)
            {
                Source = gameObject.GetComponent<AudioSource>();
                if (Source == null)
                {
                    Source = gameObject.AddComponent<AudioSource>();
                }
            }
            Source.clip = Clip;
            Source.loop = false;
            Source.playOnAwake = false;
            Source.volume = volume;

            var target = Mathf.Clamp(startOffsetSeconds, 0f, Mathf.Max(0f, Clip.length - 0.001f));
            Source.time = target;
            anchored = false;

            if (playingRequested)
            {
                Source.Play();
            }

            Debug.Log($"[dancelab] karaoke ready: {BankName} " +
                      $"({SampleRate}Hz, {Channels}ch, {ClipLength:0.00}s) at {target:0.00}s");
            Ready?.Invoke(true);
        }

        /// <summary>
        /// Sets the clip position to an exact song time, in seconds. The sample grid
        /// is honoured to the nearest frame.
        /// </summary>
        public void SetSongTime(float songSeconds)
        {
            if (Source == null || Source.clip == null)
            {
                return;
            }
            var clamped = Mathf.Clamp(songSeconds, 0f, Mathf.Max(0f, Source.clip.length - 0.001f));
            Source.time = clamped;
            anchored = false;
        }

        /// <summary>Stops the music and forgets the decoded bank.</summary>
        public void Stop()
        {
            playingRequested = false;
            if (Source != null)
            {
                Source.Stop();
            }
            cancel?.Cancel();
            cancel?.Dispose();
            cancel = null;
            decodeTask = null;
        }

        /// <summary>
        /// Pulls the audio back toward the routine clock. The routine driver owns the
        /// choreography time, so this only corrects drift; it never advances the song.
        /// </summary>
        public void SyncTo(double routine_time)
        {
            if (Source == null || Source.clip == null || !Source.isPlaying)
            {
                return;
            }
            if (syncToleranceSeconds <= 0f)
            {
                return;
            }

            var expected = routine_time + startOffsetSeconds;
            var drift = expected - AudioTime;
            if (Math.Abs(drift) <= syncToleranceSeconds)
            {
                anchored = false;
                return;
            }

            // a big jump means the transport moved: land on the target directly.
            if (!anchored || Math.Abs(drift) > 1f)
            {
                Source.time = Mathf.Clamp((float)expected, 0f, Mathf.Max(0f, Source.clip.length - 0.001f));
                anchored = true;
                return;
            }

            // a small drift eases out over a few frames instead of clicking.
            var pull = (float)drift * syncStrength;
            Source.time = Mathf.Clamp(AudioTime + pull, 0f, Mathf.Max(0f, Source.clip.length - 0.001f));
        }

        /// <summary>
        /// The difference between the song time the audio reports and the routine
        /// clock, in seconds. A harness asserts this stays small.
        /// </summary>
        public float DriftAgainst(double routine_time)
        {
            if (Source == null || Source.clip == null)
            {
                return 0f;
            }
            return AudioTime - (float)(routine_time + startOffsetSeconds);
        }

        /// <summary>
        /// True when the audio agrees with the routine clock to within tolerance.
        /// The headless harness drives this from the player's own readings.
        /// </summary>
        public bool AlignedWith(double routine_time)
        {
            return Mathf.Abs(DriftAgainst(routine_time)) <= syncToleranceSeconds;
        }

        private void Fail(string reason)
        {
            Debug.LogWarning($"[dancelab] karaoke playback failed: {reason}");
            Failed?.Invoke(reason);
            Ready?.Invoke(false);
        }

        private void OnDestroy()
        {
            cancel?.Cancel();
            cancel?.Dispose();
            cancel = null;
        }
    }
}
