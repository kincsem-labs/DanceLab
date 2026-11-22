using System;
using System.Collections.Generic;
using UnityEngine;

// feeds the lab_postfx passes from the authored per-song postfx timeline
// (resources/dance/postfx_<song>.json, extracted from the game worksheet by
// tools/extract_postfx_corpus.py). the urp feature invokes this chain before
// camera post-processing: bloom(+diffusion) -> film1 -> film2 -> film3 ->
// radial -> tilt -> grade -> lensd; chroma stays last.
public class LabPostfxFeature : MonoBehaviour
{
    [Serializable] public class BloomKey { public float f, thr, inten, bsz, bdw, dblur, dbright, dthr, dsat, dcon; public int attr, bmode; }
    [Serializable] public class FilmKey
    {
        public float f, mode, fpow, dpow, dclip, ctype, cblend, cf, roll; public int attr, lm;
        public float fs_x, fs_y, fo_x, fo_y, fp_x, fp_y, fp_z, fp_w;
        public float c0_r, c0_g, c0_b, c0_a, c1_r, c1_g, c1_b, c1_a;
        public float c2_r, c2_g, c2_b, c2_a, c3_r, c3_g, c3_b, c3_a;
    }
    [Serializable] public class TiltKey { public float f, mode, q, ds, area, mblur, roll; public int attr; public float ofs_x, ofs_y; }
    [Serializable] public class RadialKey
    {
        public float f, pow, dpf, dpb, dcbl; public int attr, mbt, iter, ds;
        public float rofs_x, rofs_y, edir_x, edir_y;
        public float croll_0, earea_0, sarea_0;
        public float drect_x, drect_y, drect_z, drect_w;
    }
    [Serializable] public class Track<T> { public string source; public float hz; public List<T> keys = new List<T>(); }
    [Serializable] public class GradeKey
    {
        public float f, t, sat;
        public int en;
        public LutChannels lut = new LutChannels();
    }
    [Serializable] public class LutChannels
    {
        public string r = "";
        public string g = "";
        public string b = "";
    }
    [Serializable] public class LensdKey { public float f, t, inten, ix, iy, cx, cy, sc; public int attr; }
    [Serializable] public class FluKey { public float f, t, mpow, pow; public int en, attr; }
    [Serializable] public class VortKey { public float f, t, rv; public int en, attr; }
    [Serializable] public class Doc
    {
        public string source; public float hz;
        public List<BloomKey> bloom = new List<BloomKey>();
        public List<FilmKey> film1 = new List<FilmKey>();
        public List<FilmKey> film2 = new List<FilmKey>();
        public List<FilmKey> film3 = new List<FilmKey>();
        public List<TiltKey> tilt = new List<TiltKey>();
        public List<RadialKey> radial = new List<RadialKey>();
        public List<GradeKey> grade = new List<GradeKey>();
        public List<LensdKey> lensd = new List<LensdKey>();
        public List<FluKey> fluct = new List<FluKey>();
        public List<VortKey> vortex = new List<VortKey>();
    }

    public Shader bloomShader, filmShader, radialShader, tiltShader, gradeShader, lensdShader;
    public Shader chromaShader;
    public LabChromaFeature.ChromaTrack chromaTrack;
    public static LabPostfxFeature instance;
    public Doc doc;
    public float songTime;

    private Material bloomMat, filmMat, radialMat, tiltMat, gradeMat, lensdMat, chromaMat;
    private RenderTexture bloomHalf, bloomQuarter, bloomDiffuse;
    private Texture2D gradeCurveTex;

    // master postfx on/off, toggled at runtime from the UI. defaults to off
    // since the bloom stage breaks the render chain; set DANCE_POSTFX_ON=1 to enable.
    public static bool Enabled { get; set; } = false;
    public static bool Off => !Enabled;

    // runtime UI toggles (mirror) live on the bootstrap since it owns the driver;
    // kept here so the transport row stays one coherent group.
    public static bool MirrorOn { get; set; } = System.Environment.GetEnvironmentVariable("DANCE_MIRROR") == "1"
        || System.Environment.GetEnvironmentVariable("DANCE_MIRROR")?.ToLowerInvariant() == "true";

    // comma-separated stage whitelist from DANCE_POSTFX_STAGES; empty = all run
    private static bool StageOn(string name)
    {
        var spec = System.Environment.GetEnvironmentVariable("DANCE_POSTFX_STAGES");
        if (string.IsNullOrEmpty(spec)) return true;
        foreach (var part in spec.Split(','))
        {
            var t = part.Trim();
            if (t.Length > 0 && t == name) return true;
        }
        return false;
    }
    public void RunChainUrp(RenderTexture src, RenderTexture tmp)
    {
        if (Off || doc == null || bloomShader == null) { Graphics.Blit(src, tmp); return; }

        float fr = songTime * (doc.hz > 0 ? doc.hz : 60f);
        RenderTexture cur = src;
        RenderTexture dst = tmp;

        if (StageOn("bloom"))
        {
            cur = RunBloom(cur, tmp, fr);
            // RunBloom wrote the bloom output into tmp (= dst). Swapping cur
            // with dst here is a no-op (both are tmp), so every later stage
            // would blit src==dst and corrupt the chain. Point dst at the
            // other RT (src) so stages alternate between the two ping-pong
            // targets instead.
            dst = src;
        }
        if (StageOn("film"))
        {
            foreach (var ft in new[] { doc.film1, doc.film2, doc.film3 })
                if (ft != null && ft.Count > 0) { RunFilm(cur, dst, ft, fr); Swap(ref cur, ref dst); }
        }
        if (StageOn("radial") && HasRadial(fr)) { RunRadial(cur, dst, fr); Swap(ref cur, ref dst); }
        if (StageOn("flu") && doc.fluct != null && doc.fluct.Count > 0 && Smp(doc.fluct, fr).en != 0)
        { RunFluctuation(cur, dst, fr); Swap(ref cur, ref dst); }
        if (StageOn("tilt") && HasTilt(fr)) { RunTilt(cur, dst, fr); Swap(ref cur, ref dst); }
        if (StageOn("vor") && doc.vortex != null && doc.vortex.Count > 0 && Smp(doc.vortex, fr).en != 0)
        { RunVortex(cur, dst, fr); Swap(ref cur, ref dst); }
        if (StageOn("grade") && doc.grade != null && doc.grade.Count > 0) { RunGrade(cur, dst, fr); Swap(ref cur, ref dst); }
        if (StageOn("lensd") && doc.lensd != null && doc.lensd.Count > 0 && Math.Abs(Smp(doc.lensd, fr).inten) > 0.001f)
        { RunLensd(cur, dst, fr); Swap(ref cur, ref dst); }

        // the game composites chromatic aberration after the graded image, so the
        // chroma pass owns the final blit when it is attached to this chain.
        if (StageOn("chroma") && chromaShader != null && chromaTrack != null
            && chromaTrack.keys != null && chromaTrack.keys.Count >= 2)
        {
            RunChroma(cur, src, fr);
        }
        else if (!ReferenceEquals(cur, src))
        {
            Graphics.Blit(cur, src);
        }

    }

    private static void Swap(ref RenderTexture a, ref RenderTexture b) { var t = a; a = b; b = t; }

    private RenderTexture RunBloom(RenderTexture src, RenderTexture tmp, float fr)
    {
        if (bloomMat == null) bloomMat = new Material(bloomShader);
        var k = Smp(doc.bloom, fr);
        bloomMat.SetFloat("_Threshold", k.thr);
        bloomMat.SetFloat("_Intensity", k.inten);
        bloomMat.SetFloat("_BlurSize", k.bsz);
        // pass 0: threshold downsample to half res
        EnsureRt(ref bloomHalf, src.width / 2, src.height / 2);
        Graphics.Blit(src, bloomHalf, bloomMat, 0);
        // pass 1: neutral downsample to quarter res (the game keeps this level)
        EnsureRt(ref bloomQuarter, src.width / 4, src.height / 4);
        Graphics.Blit(bloomHalf, bloomQuarter, bloomMat, 1);
        // passes 2/3: separated gaussian blur on the quarter-res bloom
        RenderTexture tmpQ = RenderTexture.GetTemporary(bloomQuarter.width, bloomQuarter.height, 0, bloomQuarter.format);
        Graphics.Blit(bloomQuarter, tmpQ, bloomMat, 2);
        Graphics.Blit(tmpQ, bloomQuarter, bloomMat, 3);
        RenderTexture.ReleaseTemporary(tmpQ);
        // diffusion texture: neutral quarter-res downsample of src (the decoded
        // diffusion pyramid reads _RgbTex with ~1.5 mip bias ≈ quarter res)
        bool diffuse = (k.attr & 0x20000) != 0;
        float filmPower = 0f;
        if (diffuse)
        {
            EnsureRt(ref bloomDiffuse, src.width / 4, src.height / 4);
            Graphics.Blit(src, bloomDiffuse, bloomMat, 1);
            var fp = Smp(doc.film1, fr);
            filmPower = fp.fpow;
        }
        // pass 4: additive composite, pass 5: screen blend. the game switches
        // on the authored blend mode (_BloomIsScreenBlend). pass 6: diffusion
        // composite replaces the plain composite when attr bit 0x20000 is set.
        bloomMat.SetTexture("_BloomTex", bloomQuarter);
        if (diffuse)
        {
            bloomMat.SetTexture("_DiffuseTex", bloomDiffuse);
            bloomMat.SetFloat("_FilmPower", filmPower);
            Graphics.Blit(src, tmp, bloomMat, 6);
        }
        else
        {
            Graphics.Blit(src, tmp, bloomMat, k.bmode == 1 ? 5 : 4);
        }
        return tmp;
    }

    private void RunFilm(RenderTexture src, RenderTexture dst, List<FilmKey> track, float fr)
    {
        if (filmMat == null) filmMat = new Material(filmShader);
        var k = Smp(track, fr);
        float aspect = (float)dst.width / dst.height;
        float ang = k.roll * Mathf.Deg2Rad;
        filmMat.SetInt("_Mode", (int)k.mode);
        filmMat.SetFloat("_FilmPower", k.fpow);
        // the static camera supplies no depth texture, but depthPower is only a
        // scalar multiplier on the film equation, so the authored value stands.
        filmMat.SetFloat("_DepthPower", k.dpow);
        filmMat.SetFloat("_DepthClip", Mathf.Max(0f, 1.5f - k.dclip));
        filmMat.SetVector("_Roll", new Vector4(Mathf.Sin(ang), Mathf.Cos(ang), aspect, 1f));
        filmMat.SetVector("_Scale", new Vector4(k.fs_x != 0 ? 1f / k.fs_x : 0f, k.fs_y != 0 ? 1f / k.fs_y : 0f, 0f, 0f));
        filmMat.SetVector("_Offset", new Vector4(k.fo_x, k.fo_y, 0f, 0f));
        // filmOptionParam carries the vignette radius and softness
        filmMat.SetFloat("_Radius", k.fp_x);
        filmMat.SetFloat("_Soft", k.fp_y);
        filmMat.SetColor("_Color0", new Color(k.c0_r, k.c0_g, k.c0_b, k.c0_a));
        filmMat.SetColor("_Color1", new Color(k.c1_r, k.c1_g, k.c1_b, k.c1_a));
        filmMat.SetColor("_Color2", new Color(k.c2_r, k.c2_g, k.c2_b, k.c2_a));
        filmMat.SetColor("_Color3", new Color(k.c3_r, k.c3_g, k.c3_b, k.c3_a));
        filmMat.SetFloat("_ColorBlendFactor", k.cf);
        filmMat.SetInt("_Inverse", (k.attr & 0x100000) != 0 ? 1 : 0);
        bool valid = k.mode == 3 || k.mode == 4 || k.mode == 6
                     || ((k.mode == 1 || k.mode == 2 || k.mode == 5) && k.fpow > 0f)
                     || (k.mode == 7 && k.c0_a > 0f);
        if (!valid) { Graphics.Blit(src, dst); return; }
        filmMat.SetTexture("_MainTex", src);
        Graphics.Blit(src, dst, filmMat, 0);
    }

    private void RunRadial(RenderTexture src, RenderTexture dst, float fr)
    {
        if (radialMat == null) radialMat = new Material(radialShader);
        var k = Smp(doc.radial, fr);
        radialMat.SetVector("_Center", new Vector2(k.rofs_x, k.rofs_y));
        radialMat.SetVector("_Dir", new Vector2(k.edir_x, k.edir_y));
        radialMat.SetFloat("_RollDeg", k.croll_0);
        radialMat.SetFloat("_StartArea", k.sarea_0);
        radialMat.SetFloat("_EndArea", k.earea_0);
        radialMat.SetFloat("_Power", k.pow);
        radialMat.SetInt("_Iter", Mathf.Max(1, k.iter));
        radialMat.SetInt("_MoveType", k.mbt);
        radialMat.SetFloat("_Aspect", (float)src.width / src.height);
        // the game ping-pongs the blur buffer once per authored iteration, with
        // two temporary targets so the source and destination stay untouched.
        int iterations = Mathf.Max(1, k.iter);
        RenderTexture a = RenderTexture.GetTemporary(src.width, src.height, 0, src.format);
        RenderTexture b = RenderTexture.GetTemporary(src.width, src.height, 0, src.format);
        RenderTexture input = src;
        for (int i = 0; i < iterations; i++)
        {
            radialMat.SetTexture("_MainTex", input);
            Graphics.Blit(input, a, radialMat, 0);
            input = a;
            var t = a; a = b; b = t;
        }
        Graphics.Blit(input, dst);
        RenderTexture.ReleaseTemporary(a);
        RenderTexture.ReleaseTemporary(b);
    }

    private void RunTilt(RenderTexture src, RenderTexture dst, float fr)
    {
        if (tiltMat == null) tiltMat = new Material(tiltShader);
        var k = Smp(doc.tilt, fr);
        int pass = (int)k.q * 2 + (k.mode != 1 ? 1 : 0);
        tiltMat.SetFloat("_Area", k.area);
        tiltMat.SetFloat("_MaxBlur", k.mblur);
        tiltMat.SetVector("_Offset", new Vector2(k.ofs_x, k.ofs_y));
        tiltMat.SetFloat("_Roll", k.roll);
        tiltMat.SetTexture("_MainTex", src);
        Graphics.Blit(src, dst, tiltMat, Mathf.Clamp(pass, 0, 5));
    }

    private void RunGrade(RenderTexture src, RenderTexture dst, float fr)
    {
        if (gradeShader == null) { Graphics.Blit(src, dst); return; }
        var k = Smp(doc.grade, fr);
        if (k.en == 0) { Graphics.Blit(src, dst); return; }
        if (gradeMat == null) gradeMat = new Material(gradeShader);
        var reds = DecodeChannel(k.lut.r);
        var greens = DecodeChannel(k.lut.g);
        var blues = DecodeChannel(k.lut.b);
        if (reds == null || greens == null || blues == null)
        {
            Graphics.Blit(src, dst);
            return;
        }
        if (gradeCurveTex == null)
        {
            gradeCurveTex = new Texture2D(256, 3, TextureFormat.RGBA32, false, true);
            gradeCurveTex.filterMode = FilterMode.Bilinear;
            gradeCurveTex.wrapMode = TextureWrapMode.Clamp;
        }
        var pixels = new Color32[256 * 3];
        for (var i = 0; i < 256; i++)
        {
            pixels[i] = Gray(reds[i]);
            pixels[256 + i] = Gray(greens[i]);
            pixels[512 + i] = Gray(blues[i]);
        }
        gradeCurveTex.SetPixels32(pixels);
        gradeCurveTex.Apply(false, false);
        gradeMat.SetTexture("_CurveTex", gradeCurveTex);
        gradeMat.SetFloat("_Saturation", k.sat);
        gradeMat.SetTexture("_MainTex", src);
        Graphics.Blit(src, dst, gradeMat, 0);
    }

    private static Color32 Gray(float value)
    {
        var v = (byte)Mathf.Clamp(Mathf.RoundToInt(value * 255f), 0, 255);
        return new Color32(v, v, v, 255);
    }

    private static float[] DecodeChannel(string encoded)
    {
        if (string.IsNullOrEmpty(encoded)) return null;
        try
        {
            var bytes = Convert.FromBase64String(encoded);
            if (bytes.Length == 0 || bytes.Length % 2 != 0) return null;
            var values = new float[bytes.Length / 2];
            for (var i = 0; i < values.Length; i++)
            {
                values[i] = (bytes[i * 2] | (bytes[i * 2 + 1] << 8)) / 65535f;
            }
            return values;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private void RunChroma(RenderTexture src, RenderTexture dst, float fr)
    {
        // the chroma track carries its own timeline rate, so its frame is derived
        // from song time rather than the post-fx document rate.
        if (System.Environment.GetEnvironmentVariable("DANCE_CHROMA_OFF") == "1")
        {
            Graphics.Blit(src, dst);
            return;
        }
        if (chromaMat == null) chromaMat = new Material(chromaShader);
        float cfr = songTime * (chromaTrack.hz > 0 ? chromaTrack.hz : 60f);
        var k = LabChromaFeature.Sample(chromaTrack, cfr);
        if (!k.on)
        {
            Graphics.Blit(src, dst);
            return;
        }
        // decoded packing: authored percent offsets -> fraction via *0.01,
        // amount = Clamp01(power*0.05) plays the shader's -Parameter.z role.
        const float K = 0.01f;
        float amount = Mathf.Clamp01(k.pw * 0.05f);
        chromaMat.SetVector("_OffsetColorX", new Vector4(k.r[0] * K, k.g[0] * K, k.b[0] * K, 0f));
        chromaMat.SetVector("_OffsetColorY", new Vector4(k.r[1] * K, k.g[1] * K, k.b[1] * K, 0f));
        chromaMat.SetVector("_Parameter", new Vector4(0f, 0f, -amount, k.clip > 0f ? k.clip : 1f));
        chromaMat.SetTexture("_MainTex", src);
        Graphics.Blit(src, dst, chromaMat);
    }

    private void RunLensd(RenderTexture src, RenderTexture dst, float fr)
    {
        if (lensdShader == null) { Graphics.Blit(src, dst); return; }
        var k = Smp(doc.lensd, fr);
        if (lensdMat == null) lensdMat = new Material(lensdShader);
        // decoded lens-distortion math: the authored intensity becomes a tangent
        // of half the angle, negative intensity inverts the amount, and the scale
        // term is published as its reciprocal.
        float i = Mathf.Abs(k.inten);
        float i2 = i > 1f ? i * 1.6f : i;
        i2 = Mathf.Min(i2, 160f);
        float theta = i2 * 0.017453292f * 0.5f;
        float tan = Mathf.Tan(theta);
        if (k.inten < 0f && Mathf.Abs(tan) > 1e-6f) tan = 1f / tan;
        lensdMat.SetFloat("_K", tan);
        lensdMat.SetVector("_Center", new Vector4(k.cx, k.cy, 0f, 0f));
        float sc = k.sc != 0f ? 1f / k.sc : 1f;
        lensdMat.SetVector("_Scale", new Vector4(sc, sc, 0f, 0f));
        lensdMat.SetVector("_Axis", new Vector4(k.ix != 0f ? k.ix : 1f, k.iy != 0f ? k.iy : 1f, 0f, 0f));
        Graphics.Blit(src, dst, lensdMat, 0);
    }

    private void RunFluctuation(RenderTexture src, RenderTexture dst, float fr)
    {
        if (radialShader == null) { Graphics.Blit(src, dst); return; }
        var k = Smp(doc.fluct, fr);
        if (k.en == 0) { Graphics.Blit(src, dst); return; }
        if (radialMat == null) radialMat = new Material(radialShader);
        radialMat.SetVector("_Center", Vector2.zero);
        radialMat.SetVector("_Dir", Vector2.one);
        radialMat.SetFloat("_RollDeg", 0f);
        radialMat.SetFloat("_StartArea", 0.25f);
        radialMat.SetFloat("_EndArea", 1f);
        radialMat.SetFloat("_Power", k.mpow * 4f);
        radialMat.SetInt("_Iter", 1);
        radialMat.SetInt("_MoveType", 1);
        radialMat.SetFloat("_Aspect", (float)src.width / src.height);
        Graphics.Blit(src, dst, radialMat, 0);
    }

    private void RunVortex(RenderTexture src, RenderTexture dst, float fr)
    {
        if (tiltShader == null) { Graphics.Blit(src, dst); return; }
        var k = Smp(doc.vortex, fr);
        if (tiltMat == null) tiltMat = new Material(tiltShader);
        // the game's fork calls ApplyTiltShift(blurArea=6, maxBlurSize=RotVolume*4,
        // roll=0); it has no separate vortex pass.
        tiltMat.SetFloat("_Area", 6f);
        tiltMat.SetFloat("_MaxBlur", k.rv * 4f);
        tiltMat.SetVector("_Offset", Vector2.zero);
        tiltMat.SetFloat("_Roll", 0f);
        tiltMat.SetTexture("_MainTex", src);
        Graphics.Blit(src, dst, tiltMat, 2);
    }

    private bool HasRadial(float fr)
    {
        if (doc.radial == null || doc.radial.Count == 0) return false;
        if (Smp(doc.radial, fr).pow != 0f) return true;
        return doc.fluct != null && doc.fluct.Count > 0 && Smp(doc.fluct, fr).en != 0;
    }

    private bool HasTilt(float fr)
    {
        if (doc.tilt != null && doc.tilt.Count > 0) return true;
        return doc.vortex != null && doc.vortex.Count > 0 && Smp(doc.vortex, fr).en != 0;
    }

    private static void EnsureRt(ref RenderTexture rt, int w, int h)
    {
        if (rt != null && rt.width == w && rt.height == h) return;
        if (rt != null) rt.Release();
        rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32);
        rt.Create();
    }

    private void OnDestroy()
    {
        if (bloomHalf != null) bloomHalf.Release();
        if (bloomQuarter != null) bloomQuarter.Release();
        if (bloomDiffuse != null) bloomDiffuse.Release();
    }



    // ---- generic piecewise-linear sampler over homogeneous key lists ----
    public static T Smp<T>(List<T> keys, float frame) where T : class, new()
    {
        if (keys == null || keys.Count == 0) return new T();
        if (frame <= F(keys[0])) return keys[0];
        if (frame >= F(keys[keys.Count - 1])) return keys[keys.Count - 1];
        for (int i = 0; i < keys.Count - 1; i++)
        {
            float a = F(keys[i]), b = F(keys[i + 1]);
            if (frame >= a && frame <= b)
            {
                float t = b > a ? (frame - a) / (b - a) : 0f;
                return Blend(keys[i], keys[i + 1], t);
            }
        }
        return keys[keys.Count - 1];
    }

    private static float F(object k)
    {
        switch (k)
        {
            case BloomKey x: return x.f;
            case FilmKey x: return x.f;
            case TiltKey x: return x.f;
            case RadialKey x: return x.f;
            case GradeKey x: return x.f;
            case LensdKey x: return x.f;
            case FluKey x: return x.f;
            case VortKey x: return x.f;
            default: return 0f;
        }
    }

    private static T Blend<T>(T x, T y, float a) where T : class, new()
    {
        object o = x; object p = y;
        float L(float u, float v) => u + (v - u) * a;
        if (x is BloomKey bx)
        {
            var by = (BloomKey)p;
            return (T)(object)new BloomKey
            {
                f = L(bx.f, by.f), thr = L(bx.thr, by.thr), inten = L(bx.inten, by.inten),
                bsz = L(bx.bsz, by.bsz), bdw = L(bx.bdw, by.bdw), dblur = L(bx.dblur, by.dblur),
                dbright = L(bx.dbright, by.dbright), dthr = L(bx.dthr, by.dthr),
                dsat = L(bx.dsat, by.dsat), dcon = L(bx.dcon, by.dcon),
                attr = a < 0.5f ? bx.attr : by.attr, bmode = a < 0.5f ? bx.bmode : by.bmode
            };
        }
        if (x is FilmKey fx)
        {
            var fy = (FilmKey)p;
            return (T)(object)new FilmKey
            {
                f = L(fx.f, fy.f), mode = L(fx.mode, fy.mode), fpow = L(fx.fpow, fy.fpow),
                dpow = L(fx.dpow, fy.dpow), dclip = L(fx.dclip, fy.dclip),
                ctype = L(fx.ctype, fy.ctype), cblend = L(fx.cblend, fy.cblend),
                cf = L(fx.cf, fy.cf), roll = L(fx.roll, fy.roll),
                attr = a < 0.5f ? fx.attr : fy.attr, lm = a < 0.5f ? fx.lm : fy.lm,
                fs_x = L(fx.fs_x, fy.fs_x), fs_y = L(fx.fs_y, fy.fs_y),
                fo_x = L(fx.fo_x, fy.fo_x), fo_y = L(fx.fo_y, fy.fo_y),
                fp_x = L(fx.fp_x, fy.fp_x), fp_y = L(fx.fp_y, fy.fp_y),
                fp_z = L(fx.fp_z, fy.fp_z), fp_w = L(fx.fp_w, fy.fp_w),
                c0_r = L(fx.c0_r, fy.c0_r), c0_g = L(fx.c0_g, fy.c0_g), c0_b = L(fx.c0_b, fy.c0_b), c0_a = L(fx.c0_a, fy.c0_a),
                c1_r = L(fx.c1_r, fy.c1_r), c1_g = L(fx.c1_g, fy.c1_g), c1_b = L(fx.c1_b, fy.c1_b), c1_a = L(fx.c1_a, fy.c1_a),
                c2_r = L(fx.c2_r, fy.c2_r), c2_g = L(fx.c2_g, fy.c2_g), c2_b = L(fx.c2_b, fy.c2_b), c2_a = L(fx.c2_a, fy.c2_a),
                c3_r = L(fx.c3_r, fy.c3_r), c3_g = L(fx.c3_g, fy.c3_g), c3_b = L(fx.c3_b, fy.c3_b), c3_a = L(fx.c3_a, fy.c3_a)
            };
        }
        if (x is TiltKey tx)
        {
            var ty = (TiltKey)p;
            return (T)(object)new TiltKey
            {
                f = L(tx.f, ty.f), mode = L(tx.mode, ty.mode), q = L(tx.q, ty.q),
                ds = L(tx.ds, ty.ds), area = L(tx.area, ty.area), mblur = L(tx.mblur, ty.mblur),
                roll = L(tx.roll, ty.roll), attr = a < 0.5f ? tx.attr : ty.attr,
                ofs_x = L(tx.ofs_x, ty.ofs_x), ofs_y = L(tx.ofs_y, ty.ofs_y)
            };
        }
        if (x is RadialKey rx)
        {
            var ry = (RadialKey)p;
            return (T)(object)new RadialKey
            {
                f = L(rx.f, ry.f), pow = L(rx.pow, ry.pow), dpf = L(rx.dpf, ry.dpf),
                dpb = L(rx.dpb, ry.dpb), dcbl = L(rx.dcbl, ry.dcbl),
                attr = a < 0.5f ? rx.attr : ry.attr, mbt = a < 0.5f ? rx.mbt : ry.mbt,
                iter = (int)L(rx.iter, ry.iter), ds = (int)L(rx.ds, ry.ds),
                rofs_x = L(rx.rofs_x, ry.rofs_x), rofs_y = L(rx.rofs_y, ry.rofs_y),
                edir_x = L(rx.edir_x, ry.edir_x), edir_y = L(rx.edir_y, ry.edir_y),
                croll_0 = L(rx.croll_0, ry.croll_0),
                earea_0 = L(rx.earea_0, ry.earea_0), sarea_0 = L(rx.sarea_0, ry.sarea_0),
                drect_x = L(rx.drect_x, ry.drect_x), drect_y = L(rx.drect_y, ry.drect_y),
                drect_z = L(rx.drect_z, ry.drect_z), drect_w = L(rx.drect_w, ry.drect_w)
            };
        }
        if (x is GradeKey gx)
        {
            var gy = (GradeKey)p;
            return (T)(object)new GradeKey
            {
                f = L(gx.f, gy.f), t = L(gx.t, gy.t), sat = L(gx.sat, gy.sat),
                en = a < 0.5f ? gx.en : gy.en, lut = a < 0.5f ? gx.lut : gy.lut
            };
        }
        if (x is LensdKey ldx)
        {
            var ldy = (LensdKey)p;
            return (T)(object)new LensdKey
            {
                f = L(ldx.f, ldy.f), t = L(ldx.t, ldy.t), inten = L(ldx.inten, ldy.inten),
                ix = L(ldx.ix, ldy.ix), iy = L(ldx.iy, ldy.iy),
                cx = L(ldx.cx, ldy.cx), cy = L(ldx.cy, ldy.cy), sc = L(ldx.sc, ldy.sc),
                attr = a < 0.5f ? ldx.attr : ldy.attr
            };
        }
        if (x is FluKey flx)
        {
            var fly = (FluKey)p;
            return (T)(object)new FluKey
            {
                f = L(flx.f, fly.f), t = L(flx.t, fly.t), mpow = L(flx.mpow, fly.mpow),
                pow = L(flx.pow, fly.pow), en = a < 0.5f ? flx.en : fly.en,
                attr = a < 0.5f ? flx.attr : fly.attr
            };
        }
        if (x is VortKey vx)
        {
            var vy = (VortKey)p;
            return (T)(object)new VortKey
            {
                f = L(vx.f, vy.f), t = L(vx.t, vy.t), rv = L(vx.rv, vy.rv),
                en = a < 0.5f ? vx.en : vy.en, attr = a < 0.5f ? vx.attr : vy.attr
            };
        }
        return x;
    }
}
