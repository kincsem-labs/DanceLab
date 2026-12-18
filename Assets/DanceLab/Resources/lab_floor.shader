// The practice room's infinite floor (session-controls-v2 lane B).
//
// Procedural world-space checkerboard: the pattern is computed from the world
// XZ position, so the plane can follow the camera freely and the checker stays
// pinned to the floor instead of sliding with the quad. Built-in unlit on
// purpose: the room's previous shader resolved to Sprites/Default in the
// player (see the ROOM_FLOOR log), and built-in unlit is proven to render in
// this project's URP setup. Cells carry the settled near-field shades (235/214
// of 255) and fade to a dark far color so the horizon recedes and the toon-
// shaded characters stay the readable subject; an fwidth-based filter blends
// the checker to its mean where a cell shrinks below a pixel, which kills the
// grazing-angle aliasing a hard floor(mod(...)) parity produces.
Shader "dancelab/lab_floor"
{
    Properties
    {
        _NearLight ("Near Light Cell", Color) = (0.9216, 0.9216, 0.9216, 1)
        _NearDark  ("Near Dark Cell",  Color) = (0.8392, 0.8392, 0.8392, 1)
        _FarColor  ("Far Color",       Color) = (0.16, 0.16, 0.18, 1)
        _FadeStart ("Fade Start (m)",  Float) = 30
        _FadeEnd   ("Fade End (m)",    Float) = 220
        // written every frame by LabBootstrap.UpdateInfiniteFloor: reading the
        // camera position through this property keeps the fade correct under
        // URP, where _WorldSpaceCameraPos is not guaranteed for a bare
        // CGPROGRAM pass
        _CamPos    ("Camera Position", Vector) = (0, 0, 0, 0)
    }
    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }
        Pass
        {
            // the project runs a URP asset (GraphicsSettings m_CustomRenderPipeline),
            // and URP culls opaque geometry whose material has no pass in its own
            // light mode - an Untagged pass renders nothing here, which is what the
            // room overlay hit when it fell back to Sprites/Default
            Tags { "LightMode" = "UniversalForward" }
            Cull Back ZWrite On
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            fixed4 _NearLight;
            fixed4 _NearDark;
            fixed4 _FarColor;
            float _FadeStart;
            float _FadeEnd;
            float4 _CamPos;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 world : TEXCOORD0;
            };

            v2f vert(appdata_full v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                // one-metre cells, checker parity from the integer cell coords;
                // frac((x+y)*0.5)*2 keeps the parity right for negative world
                // coordinates, where fmod would return a negative modulus
                float2 cell = floor(i.world.xz);
                float parity = frac((cell.x + cell.y) * 0.5) * 2.0;
                fixed4 checker = lerp(_NearLight, _NearDark, parity);

                // pixel-footprint filter: below 0.5 m per pixel the checker is
                // fully resolved, above 2 m per pixel it blends to its mean so
                // the far field never shimmers
                float2 fw = fwidth(i.world.xz);
                float cellPx = max(fw.x, fw.y);
                float resolved = 1.0 - saturate((cellPx - 0.5) / 1.5);
                fixed4 mean = ( _NearLight + _NearDark ) * 0.5;
                fixed4 col = lerp(mean, checker, resolved);

                // distance fade toward the dark horizon color; _CamPos is set
                // from the lab camera every frame (see UpdateInfiniteFloor)
                float dist = distance(i.world, _CamPos.xyz);
                float fade = saturate((dist - _FadeStart) / max(_FadeEnd - _FadeStart, 0.001));
                col = lerp(col, _FarColor, fade);
                return fixed4(col.rgb, 1.0);
            }
            ENDCG
        }
    }
}