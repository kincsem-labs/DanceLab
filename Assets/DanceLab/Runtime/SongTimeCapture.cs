using System;
using System.Collections;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace DanceLab.Runtime
{
    /// <summary>
    /// Deterministic capture: pauses the routine clock and steps it to explicit song
    /// times, writing one frame per tick, so the frame index maps linearly onto song
    /// time instead of stretching the window on a slow renderer.
    /// </summary>
    public sealed class SongTimeCapture : MonoBehaviour
    {
        public LabBootstrap bootstrap;
        public RoutineDriver driver;
        public ShotRecorder recorder;

        private string outputDir;
        private string tag;
        private double startTime;
        private double length;
        private int framesPerSecond;
        private bool done;

        public static SongTimeCapture Begin(LabBootstrap host)
        {
            var lenRaw = Environment.GetEnvironmentVariable("DANCE_CAP_LEN");
            if (string.IsNullOrEmpty(lenRaw))
            {
                return null;
            }

            var component = host.gameObject.AddComponent<SongTimeCapture>();
            component.bootstrap = host;
            component.driver = host.driver;
            component.recorder = host.gameObject.GetComponent<ShotRecorder>()
                                 ?? FindAnyObjectByType<ShotRecorder>();
            component.outputDir = Environment.GetEnvironmentVariable("DANCE_SHOT_DIR");
            if (string.IsNullOrEmpty(component.outputDir))
            {
                var root = Directory.GetParent(Application.dataPath);
                component.outputDir = root != null ? Path.Combine(root.FullName, "shots") : "shots";
            }
            Directory.CreateDirectory(component.outputDir);

            component.tag = Environment.GetEnvironmentVariable("DANCE_SHOT_TAG");
            if (string.IsNullOrEmpty(component.tag))
            {
                component.tag = "cap";
            }

            component.framesPerSecond = ParsePositive(
                Environment.GetEnvironmentVariable("DANCE_CAP_FPS"), 30);
            component.startTime = ParseDouble(Environment.GetEnvironmentVariable("DANCE_CAP_START"), 0.0);
            component.length = ParsePositive(lenRaw, 0.0);
            if (component.length <= 0.0 || component.recorder == null || component.driver == null)
            {
                Destroy(component);
                return null;
            }

            Debug.Log($"[dancelab] captime start={component.startTime:F2} len={component.length:F2} " +
                      $"fps={component.framesPerSecond} dir={component.outputDir}");
            component.StartCoroutine(component.Run());
            return component;
        }

        private static double ParseDouble(string raw, double fallback)
        {
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : fallback;
        }

        private static int ParsePositive(string raw, int fallback)
        {
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : fallback;
        }

        private static double ParsePositive(string raw, double fallback)
        {
            return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : fallback;
        }

        private IEnumerator Run()
        {
            // freeze the recorder's wall-clock schedule; every frame is driven below
            recorder.count = 0;
            driver.paused = true;

            // frame the cast once across the whole window as a fallback framing
            bootstrap.FrameCastAcross((float)startTime, (float)(startTime + length));

            var frames = Mathf.Max(1, Mathf.RoundToInt((float)length * framesPerSecond));
            for (var i = 0; i < frames; i++)
            {
                var songTime = startTime + i / (double)framesPerSecond;
                driver.StepTo(songTime);
                // the capture drives the routine by hand while the routine itself
                // is paused, so the music is synced here rather than from the
                // runtime update path, which a paused routine never reaches
                bootstrap.SyncMusicTo(songTime);
                // the routine was stepped after the frame's own late update, so
                // the camera is re-aimed here for the exact frame being written
                bootstrap.RefreshCameraFraming();
                yield return new WaitForEndOfFrame();

                Debug.Log(bootstrap.CaptureSyncLine(songTime));
                var path = Path.Combine(outputDir, $"{tag}_{i:D5}.jpg");
                if (!recorder.WriteFrame(path))
                {
                    Debug.LogWarning("[dancelab] captime frame write failed, aborting");
                    yield break;
                }
            }

            done = true;
            Debug.Log($"[dancelab] captime done frames={frames} song [{startTime:F2} .. {startTime + length:F2}]");

            // the capture run is finished, so shut the player down instead of
            // leaving it sitting on the window
            yield return new WaitForSecondsRealtime(0.5f);
            Application.Quit();
        }
    }
}
