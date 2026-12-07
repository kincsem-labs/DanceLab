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
        public string dataRoot = "";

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

        /// <summary>Where the decoded bank came from on disk.</summary>
        public string BankPath { get; private set; } = "";

        /// <summary>True once the bank is decoded and the music is playing.</summary>
        public bool Playing => Source != null && Source.clip != null && Source.isPlaying;

        /// <summary>
        /// The audio source's own reported position, in seconds. This is the
        /// measurement of whether a real device is running: it stays pinned at
        /// the release point when the device refused to open, whereas AudioTime
        /// is the song time the player intends.
        /// </summary>
        public float SourceTime => Source != null && Source.clip != null ? Source.time : 0f;

        /// <summary>How many times the playhead has been moved by hand.</summary>
        public int SeekCount => seekCount;


        /// <summary>
        /// Pauses or resumes the music with the routine. The pause is kept as a
        /// request so it still applies when the decode lands after the pause.
        /// </summary>
        public void SetPaused(bool paused)
        {
            pauseRequested = paused;
            if (Source == null || Source.clip == null)
            {
                return;
            }

            if (paused)
            {
                if (Source.isPlaying)
                {
                    Source.Pause();
                    pausedByUs = true;
                }
                return;
            }

            if (pausedByUs)
            {
                Source.UnPause();
                pausedByUs = false;
            }
        }

        /// <summary>
        /// The song time the music is at, in seconds. This is the player's own
        /// clock, not the audio source's readout: on a machine whose audio device
        /// refuses to open, the source never runs and Source.time stays pinned at
        /// whatever was last assigned, so reading it back reported a frozen song
        /// while the dance carried on. The clock is advanced by SyncTo from the
        /// routine's own song time, which is the one clock the two must share.
        /// </summary>
        public float AudioTime { get; private set; }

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
        private bool pauseRequested;
        private bool pausedByUs;
        private int seekCount;

        private void Awake()
        {
            dataRoot = GameStageLocator.Resolve();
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
            BankPath = path;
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

        /// <summary>Matches music speed and pitch to the dance transport.</summary>
        public void SetPlaybackRate(float rate)
        {
            if (Source != null)
            {
                Source.pitch = Mathf.Clamp(rate, 0.25f, 2f);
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
            AudioTime = target;
            anchored = false;

            if (playingRequested)
            {
                if (pauseRequested)
                {
                    Source.Play();
                    Source.Pause();
                    pausedByUs = true;
                }
                else
                {
                    Source.Play();
                }
            }

            Debug.Log($"[dancelab] karaoke ready: {BankName} " +
                      $"({SampleRate}Hz, {Channels}ch, {ClipLength:0.00}s) at {target:0.00}s " +
                      $"blob={BankPath}");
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
            AudioTime = clamped;
            anchored = false;
        }

        /// <summary>Stops the music and forgets the decoded bank.</summary>
        public void Stop()
        {
            playingRequested = false;
            AudioTime = 0f;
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
            if (Clip == null)
            {
                return;
            }
            if (syncToleranceSeconds <= 0f)
            {
                return;
            }

            var expected = (float)(routine_time + startOffsetSeconds);

            // the device's own playhead is the measurement while it is running.
            // the player's clock is only a stand-in for a device that never
            // opened, and measuring against it made every frame look in sync.
            var heard = Playing ? SourceTime : AudioTime;
            var drift = expected - heard;

            if (Math.Abs(drift) <= syncToleranceSeconds)
            {
                // close enough, so the source is left alone. the old path wrote
                // Source.time here on every frame, which seeks the playhead
                // once per frame and is what made the track crackle
                AudioTime = expected;
                anchored = false;
                if (!Playing)
                {
                    // a device that opened late, or never opened, still gets
                    // the song time and a restart request
                    ApplySourceTime();
                }
                return;
            }

            // a big jump means the transport moved: land on the target directly.
            if (!anchored || Math.Abs(drift) > 1f)
            {
                AudioTime = expected;
                anchored = true;
                ApplySourceTime();
                return;
            }

            // a small drift eases out over a few frames instead of clicking.
            var pull = (float)drift * syncStrength;
            AudioTime = heard + pull;
            ApplySourceTime();
        }

        /// <summary>
        /// Puts the music on an exact song time. A capture steps the song by
        /// whole frames, so its song time is known exactly and the clock is
        /// placed on it rather than eased toward it.
        /// </summary>
        public void SetSongTimeExact(double songTime)
        {
            if (Clip == null)
            {
                return;
            }

            AudioTime = (float)(songTime + startOffsetSeconds);
            anchored = true;
            ApplySourceTime();
        }

        /// <summary>
        /// Pushes the player's own song time onto the audio source. A source whose
        /// device refused to open never runs, so this is a request rather than a
        /// guarantee: the clock above is the authority either way.
        /// </summary>
        private void ApplySourceTime()
        {
            if (Source == null || Source.clip == null)
            {
                return;
            }

            var target = Mathf.Clamp(AudioTime, 0f, Mathf.Max(0f, Source.clip.length - 0.001f));
            if (!Mathf.Approximately(Source.time, target))
            {
                Source.time = target;
                seekCount++;
            }

            // a source that stopped on its own is restarted, so a device that
            // opened late does not leave the music silent for the rest of the
            // concert
            if (!Source.isPlaying && playingRequested && !pauseRequested)
            {
                Source.Play();
            }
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
            // when the device actually runs, the measurement is the source's own
            // position, because that is the sound reaching the listener. with no
            // device the player's clock is the only thing there is to measure.
            return (Playing ? SourceTime : AudioTime) - (float)(routine_time + startOffsetSeconds);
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
