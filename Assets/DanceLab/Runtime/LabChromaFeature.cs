using System;
using System.Collections.Generic;
using UnityEngine;

// feeds the lab_chroma shader from the authored per-song chroma timeline
// (resources/dance/chroma_<song>.json, decoded from the game worksheet).
// attaches to the main camera as an OnRenderImage pass, so it needs no
// renderer-asset wiring.
public class LabChromaFeature : MonoBehaviour
{
    [Serializable]
    public class ChromaKey
    {
        public float f;
        public bool on;
        public float[] r;
        public float[] g;
        public float[] b;
        public float pw;
        public float clip;
        public float fx;
    }

    [Serializable]
    public class ChromaTrack
    {
        public string source;
        public float hz;
        public List<ChromaKey> keys = new List<ChromaKey>();
    }

    public Shader shader;
    public static LabChromaFeature instance;
    public ChromaTrack track;
    public float songTime;

    private Material mat;

    private void OnRenderImage(RenderTexture src, RenderTexture dst)
    {
        if (System.Environment.GetEnvironmentVariable("DANCE_CHROMA_OFF") == "1"
            || track == null || track.keys == null || track.keys.Count < 2
            || shader == null)
        {
            Graphics.Blit(src, dst);
            return;
        }
        if (mat == null) mat = new Material(shader);
        ChromaKey k = Sample(track, songTime * track.hz);
        if (!k.on)
        {
            Graphics.Blit(src, dst);
            return;
        }
        // decoded packing: authored percent offsets -> fraction via *0.01,
        // axes packed as _OffsetColorX=(R.x,G.x,B.x)*.01, _OffsetColorY likewise;
        // amount = Clamp01(power*0.05) plays the shader's -Parameter.z role.
        const float K = 0.01f;
        float amount = Mathf.Clamp01(k.pw * 0.05f);
        mat.SetVector("_OffsetColorX", new Vector4(k.r[0] * K, k.g[0] * K, k.b[0] * K, 0f));
        mat.SetVector("_OffsetColorY", new Vector4(k.r[1] * K, k.g[1] * K, k.b[1] * K, 0f));
        mat.SetVector("_Parameter", new Vector4(0f, 0f, -amount, k.clip > 0f ? k.clip : 1f));
        Graphics.Blit(src, dst, mat);
    }

    // nearest-key bracket with linear interp between adjacent keys,
    // matching the worksheet's piecewise-linear track layout.
    public static ChromaKey Sample(ChromaTrack t, float frame)
    {
        var keys = t.keys;
        if (frame <= keys[0].f) return keys[0];
        if (frame >= keys[keys.Count - 1].f) return keys[keys.Count - 1];
        for (int i = 0; i < keys.Count - 1; i++)
        {
            if (frame >= keys[i].f && frame <= keys[i + 1].f)
            {
                float span = keys[i + 1].f - keys[i].f;
                float a = span > 0 ? (frame - keys[i].f) / span : 0f;
                return Lerp(keys[i], keys[i + 1], a);
            }
        }
        return keys[keys.Count - 1];
    }

    private static float L(float x, float y, float a) { return x + (y - x) * a; }

    private static ChromaKey Lerp(ChromaKey x, ChromaKey y, float a)
    {
        return new ChromaKey
        {
            f = L(x.f, y.f, a),
            on = a < 0.5f ? x.on : y.on,
            r = new[] { L(x.r[0], y.r[0], a), L(x.r[1], y.r[1], a) },
            g = new[] { L(x.g[0], y.g[0], a), L(x.g[1], y.g[1], a) },
            b = new[] { L(x.b[0], y.b[0], a), L(x.b[1], y.b[1], a) },
            pw = L(x.pw, y.pw, a),
            clip = L(x.clip, y.clip, a),
            fx = L(x.fx, y.fx, a)
        };
    }
}
