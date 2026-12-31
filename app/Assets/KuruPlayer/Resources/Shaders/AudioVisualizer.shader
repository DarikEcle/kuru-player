// Procedural, music-reactive visualizer ("Path of the Warrior").
// Modes (_Mode 0..7): 0 Assemblage Point, 1 Luminous Egg, 2 Dreaming,
// 3 Wind of Intent, 4 Silent Knowledge, 5 The Eagle, 6 Four Directions,
// 7 Sound Wave.
// Shapes (_Shape): 0 square, 1 circle, 2 180 degree sphere.
Shader "KuruPlayer/AudioVisualizer"
{
    Properties
    {
        _Mode ("Mode", Float) = 0
        _Shape ("Shape", Float) = 1
        _Palette ("Palette", Float) = 0
        _Hue ("Base Hue", Range(0, 1)) = 0.5
        _HueAuto ("Hue Auto", Float) = 1
        _Reactivity ("Reactivity", Range(0, 1)) = 0.7
        _Bass ("Bass", Float) = 0
        _LowMid ("Low Mid", Float) = 0
        _HighMid ("High Mid", Float) = 0
        _High ("High", Float) = 0
        _Kick ("Kick", Float) = 0
        _Snare ("Snare", Float) = 0
        _Hat ("Hat", Float) = 0
        _Rms ("RMS", Float) = 0
        _Centroid ("Centroid", Float) = 0
        _Beat ("Beat", Float) = 0
        _SpectrumTex ("Spectrum", 2D) = "black" {}
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
            "ForceNoShadowCasting" = "True"
        }

        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off
        ZWrite Off
        ZTest LEqual

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            float _Mode;
            float _Shape;
            float _Palette;
            float _Hue;
            float _HueAuto;
            float _Reactivity;
            float _Bass;
            float _LowMid;
            float _HighMid;
            float _High;
            float _Kick;
            float _Snare;
            float _Hat;
            float _Rms;
            float _Centroid;
            float _Beat;
            sampler2D _SpectrumTex;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            float Hash11(float n) { return frac(sin(n * 127.1) * 43758.5453); }

            float Hash21(float2 p)
            {
                p = frac(p * float2(123.34, 345.45));
                p += dot(p, p + 34.345);
                return frac(p.x * p.y);
            }

            float3 WarmRamp(float t)
            {
                t = saturate(t);
                float3 a = float3(0.42, 0.025, 0.006);
                float3 b = float3(1.0, 0.30, 0.025);
                float3 c = float3(1.0, 0.82, 0.48);
                return t < 0.5 ? lerp(a, b, t * 2.0) : lerp(b, c, (t - 0.5) * 2.0);
            }

            float3 CoolRamp(float t)
            {
                t = saturate(t);
                float3 a = float3(0.008, 0.022, 0.16);
                float3 b = float3(0.03, 0.42, 0.95);
                float3 c = float3(0.62, 0.95, 1.0);
                return t < 0.5 ? lerp(a, b, t * 2.0) : lerp(b, c, (t - 0.5) * 2.0);
            }

            float3 Palette(float t, float warmBias)
            {
                float3 w = WarmRamp(t);
                float3 c = CoolRamp(t);
                if (_Palette > 1.5) return c;
                if (_Palette > 0.5) return w;
                return lerp(c, w, saturate(warmBias));
            }

            float3 Hsv2Rgb(float3 c)
            {
                float3 p = abs(frac(c.xxx + float3(0.0, 2.0 / 3.0, 1.0 / 3.0)) * 6.0 - 3.0);
                return c.z * lerp(float3(1.0, 1.0, 1.0), saturate(p - 1.0), c.y);
            }

            float SpectrumAt(float x)
            {
                return tex2D(_SpectrumTex, float2(saturate(x), 0.5)).r;
            }

            float3 HueShift(float3 c, float shift)
            {
                float angle = shift * 6.2831853;
                float cs = cos(angle);
                float sn = sin(angle);
                float3 k = float3(0.57735027, 0.57735027, 0.57735027);
                return c * cs + cross(k, c) * sn + k * dot(k, c) * (1.0 - cs);
            }

            // ---------------------------------------------------------------
            // Mode 0: Assemblage Point - endless light tunnel
            // ---------------------------------------------------------------
            float3 ModePoint(float2 p, float r, float a, float t)
            {
                float react = saturate(_Reactivity);
                float bass = saturate(_Bass * react);
                float lowmid = saturate(_LowMid * react);
                float high = saturate(_High * react);
                float rms = saturate(_Rms * react);
                float beat = saturate(_Beat * react);

                float ang = atan2(-p.x, p.y);
                float angN = ang / 6.2831853 + 0.5;
                float expand = 1.0 + 0.10 * rms + 0.03 * bass;
                float rr = r / expand;
                float move = t * 1.05;
                float depth = log(rr + 0.055) * 4.6 - move;
                float rot = ang + t * 0.28 + depth * 0.16;

                float spokes = 0.5 + 0.5 * sin(rot * 14.0);
                spokes *= spokes; spokes *= spokes; spokes *= spokes; spokes *= spokes;
                float rings = 0.5 + 0.5 * sin(depth * 6.2831853);
                rings *= rings; rings *= rings; rings *= rings; rings *= rings;
                float lattice = saturate(spokes * 0.75 + rings * 0.9 + spokes * rings * 1.1);

                float wall = saturate(rr * 1.12);
                float depthFade = smoothstep(0.0, 0.10, rr) * (0.25 + 0.85 * wall);
                float sp = SpectrumAt(0.5 + 0.5 * sin(ang + t * 0.27));
                float spGain = 0.78 + 0.78 * sp;

                float2 g = float2(angN * 24.0, depth * 2.6 + 3.0);
                float2 cell = floor(g);
                float2 f = frac(g);
                float h = Hash21(cell);
                float2 c = float2(0.32 + 0.36 * frac(h * 17.0), 0.32 + 0.36 * frac(h * 31.0));
                float dust = saturate(1.0 - length(f - c) * 5.2);
                dust *= dust; dust *= dust;
                dust *= step(0.55, h) * smoothstep(0.04, 0.18, rr) * smoothstep(1.25, 0.65, rr);

                float3 col = float3(0.008, 0.007, 0.020);
                float3 wallCol = Palette(saturate(0.24 + 0.42 * high + 0.25 * sp + 0.24 * wall + 0.14 * beat), 1.0);
                col += wallCol * lattice * spGain * depthFade * (0.72 + 0.80 * rms + 0.50 * bass + 0.50 * high);
                col += WarmRamp(saturate(0.32 + 0.52 * wall)) * (0.022 + 0.055 * sp) * (0.45 + 0.70 * rms) * (0.25 + 0.75 * wall);

                float core = exp(-rr * 17.0);
                float halo = 0.016 / (rr * rr + 0.009);
                col += float3(1.0, 0.88, 0.66) * core * (0.55 + 0.95 * beat + 0.70 * bass);
                col += WarmRamp(0.72) * halo * (0.42 + 0.50 * rms + 0.28 * beat) * 0.58;
                col += WarmRamp(saturate(0.58 + 0.3 * high)) * dust * spGain *
                       (0.58 + 0.60 * high + 0.38 * rms) * (0.4 + 0.6 * wall);
                return col;
            }

            // ---------------------------------------------------------------
            // Mode 1: Luminous Egg - living cocoon of braided light
            // ---------------------------------------------------------------
            float3 ModeEgg(float2 p, float r, float a, float t)
            {
                float react = saturate(_Reactivity);
                float bass = saturate(_Bass * react);
                float lowmid = saturate(_LowMid * react);
                float highmid = saturate(_HighMid * react);
                float high = saturate(_High * react);
                float rms = saturate(_Rms * react);
                float beat = saturate(_Beat * react);

                float3 base = float3(0.006, 0.010, 0.028) + float3(0.008, 0.03, 0.085) * exp(-r * 1.9);
                float breath = 0.5 + 0.5 * sin(t * 1.35);
                float size = 1.0 + 0.035 * breath + 0.04 * rms + 0.025 * bass;
                float2 q = p / float2(0.58 * size, 0.87 * size);
                float rr = length(q);
                float inside = saturate(1.0 - rr * rr);
                float z = sqrt(inside);

                float ang = atan2(q.x, z + 0.16);
                float angN = ang / 3.14159265 + 0.5;
                float spin = t * 0.35;

                float sA = sin(ang * 34.0 + spin * 2.2 + q.y * 2.2 + 1.6 * sin(q.y * 4.0 + t * 0.8));
                float sB = sin(ang * 19.0 - spin * 1.6 + q.y * 5.0 + 1.9 * sin(q.y * 3.0 - t * 0.6));
                float tA = 0.5 + 0.5 * sA; tA *= tA; tA *= tA; tA *= tA; tA *= tA;
                float tB = 0.5 + 0.5 * sB; tB *= tB; tB *= tB; tB *= tB;
                float mask = smoothstep(0.0, 0.28, inside) * (0.32 + 0.68 * z);
                float threads = (tA + tB * 0.8) * mask;

                float slide = q.y * 11.0 - t * 1.5;
                float bands = 0.5 + 0.5 * sin(slide + 2.2 * sin(ang * 4.0 + t * 0.7));
                bands *= bands; bands *= bands; bands *= bands; bands *= bands; bands *= bands; bands *= bands;
                bands *= mask * (0.55 + 0.45 * z);

                float2 g = float2(angN * 18.0 + t * 0.05, q.y * 9.0 + t * 0.35);
                float2 cell = floor(g);
                float2 f = frac(g);
                float h = Hash21(cell);
                float2 c = float2(0.3 + 0.4 * frac(h * 17.0), 0.3 + 0.4 * frac(h * 31.0));
                float spark = saturate(1.0 - length(f - c) * 5.5);
                spark *= spark; spark *= spark;
                spark *= step(0.45, h) * smoothstep(0.06, 0.5, inside);
                float tw = 0.35 + 0.65 * (0.5 + 0.5 * sin(t * (1.5 + 2.0 * h) + h * 45.0));

                float rimR = 1.0 + 0.025 * sin(t * 1.3);
                float rim = exp(-abs(rr - rimR) * 16.0) * (0.42 + 0.45 * breath + 0.38 * rms + 0.20 * beat);
                float core = exp(-r * 8.5);
                float coreHalo = 0.016 / (r * r + 0.006);
                float3 coolCol = Palette(saturate(0.22 + 0.55 * z + 0.30 * high + 0.15 * sin(q.y * 4.0 + t * 0.9)),
                                         0.10 + 0.30 * (1.0 - highmid));
                float3 hot = lerp(coolCol, float3(1.0, 0.98, 0.93), saturate(0.3 + 0.7 * high));

                float3 col = base * (0.55 + 0.35 * z);
                col = lerp(col * 0.18, col, smoothstep(0.12, 0.55, rr));
                col += coolCol * threads * (0.72 + 0.85 * rms + 0.55 * lowmid + 0.35 * beat) * 2.45;
                col += hot * threads * (highmid * 0.95 + high * 1.30) * 1.2;
                col += coolCol * bands * (0.58 + 0.62 * lowmid + 0.45 * rms) * 1.75 * (0.5 + 0.5 * z);
                col += rim * lerp(coolCol, float3(0.95, 0.98, 1.0), 0.35 + 0.5 * high) * 1.35;
                col += float3(0.95, 0.97, 1.0) * core * (0.55 + 1.0 * beat + 0.55 * bass);
                col += WarmRamp(0.7) * coreHalo * (0.42 + 0.48 * rms + 0.35 * bass) * 0.65;
                col += lerp(coolCol, float3(1.0, 0.95, 0.85), 0.5) * spark * tw *
                       (0.65 + 0.65 * high + 0.35 * rms) * 1.6;
                return col;
            }

            // ---------------------------------------------------------------
            // Mode 2: Dreaming - flat transparent red-violet ripple
            // ---------------------------------------------------------------
            float3 ModeDream(float2 p, float r, float a, float t)
            {
                float react = saturate(_Reactivity);
                float bass = saturate(_Bass * react);
                float lowmid = saturate(_LowMid * react);
                float highmid = saturate(_HighMid * react);
                float high = saturate(_High * react);
                float rms = saturate(_Rms * react);
                float beat = saturate(_Beat * react);

                float tt = t * 0.42;
                float2 q = p * float2(1.0, 0.92);
                float2 warp = float2(
                    sin(q.y * 5.3 + tt * 0.8 + 1.3 * sin(q.x * 3.1 - tt * 0.5)),
                    cos(q.x * 4.7 - tt * 0.7 + 1.4 * sin(q.y * 3.7 + tt * 0.6)));
                float2 qq = q + warp * 0.08;

                float rad1 = length(qq + float2(0.12 * sin(tt * 0.4), 0.10 * cos(tt * 0.33)));
                float ph1 = rad1 * 22.0 - tt * 2.6;
                float ph2 = (qq.x * 0.82 + qq.y * 0.57) * 15.0 + tt * 1.9 + sin(ph1) * 1.35;
                float ph3 = (qq.x * 0.45 - qq.y * 0.89) * 19.0 - tt * 1.5 + sin(ph1 * 0.7) * 1.1;

                float l1 = 0.5 + 0.5 * sin(ph1);
                float l2 = 0.5 + 0.5 * sin(ph2);
                float l3 = 0.5 + 0.5 * sin(ph3);
                float c1 = l1 * l1; c1 *= c1; c1 *= c1;
                float c2 = l2 * l2; c2 *= c2; c2 *= c2;
                float c3 = l3 * l3; c3 *= c3; c3 *= c3;

                float shimmer = 0.5 + 0.5 * sin(ph2 * 1.7 - ph3 * 0.9 + ph1 * 0.4);
                float rip = saturate(c1 * (0.45 + 0.75 * c2) + c2 * c3 * 1.15 + c3 * 0.35);
                rip *= 0.62 + 0.55 * shimmer;

                float mixer = saturate(0.5 + 0.38 * sin(ph2 + ph1 * 0.5) + 0.10 * rms);
                float3 red = float3(1.0, 0.07, 0.20);
                float3 violet = float3(0.56, 0.09, 1.0);
                float3 col = lerp(red, violet, mixer) * rip * (1.0 + 0.72 * rms + 0.42 * bass + 0.25 * beat);
                col += float3(1.0, 0.32, 0.72) * c1 * c2 * (0.25 + 0.45 * c3) * 0.7;
                col += lerp(red, violet, 0.5) * (0.04 + 0.07 * l1 * l2 * c3) * (0.45 + 0.5 * rms);
                return col;
            }

            // ---------------------------------------------------------------
            // Mode 3: Wind of Intent - streaming white wind streaks
            // ---------------------------------------------------------------
            float3 ModeWind(float2 p, float r, float a, float t)
            {
                float react = saturate(_Reactivity);
                float bass = saturate(_Bass * react);
                float lowmid = saturate(_LowMid * react);
                float highmid = saturate(_HighMid * react);
                float high = saturate(_High * react);
                float rms = saturate(_Rms * react);
                float beat = saturate(_Beat * react);

                float3 base = float3(0.005, 0.008, 0.026) + float3(0.008, 0.022, 0.075) * exp(-r * 1.6);
                float ang = atan2(-p.x, p.y);
                float z = log(r + 0.06) * 3.4 - t * 1.0;
                float spin = t * 0.32;
                float sw = ang + spin + z * 0.55;

                float w1 = 0.5 + 0.5 * sin(sw * 9.0 + z * 2.3 + 1.4 * sin(z * 1.9 + t * 0.5));
                float w2 = 0.5 + 0.5 * sin(sw * 15.0 - z * 3.1 + 1.3 * sin(sw * 4.0 - z * 1.7 + t * 0.35));
                float w3 = 0.5 + 0.5 * sin(sw * 23.0 + z * 4.6 + 1.6 * sin(sw * 3.0 + z * 2.4 - t * 0.45));
                float w4 = 0.5 + 0.5 * sin(sw * 31.0 - z * 5.8 + 1.2 * sin(sw * 5.0 + z * 3.1 + t * 0.3));

                float c1 = w1 * w1; c1 *= c1; c1 *= c1; c1 *= c1;
                float c2 = w2 * w2; c2 *= c2; c2 *= c2; c2 *= c2;
                float c3 = w3 * w3; c3 *= c3; c3 *= c3; c3 *= c3;
                float c4 = w4 * w4; c4 *= c4; c4 *= c4; c4 *= c4;

                float depthFade = smoothstep(0.0, 0.10, r) * (0.30 + 0.70 * saturate(r));
                float white = (c1 * 1.0 + c2 * 0.85 + c3 * 0.65 + c4 * 0.45) * depthFade;

                float flow1 = p.y * 3.4 + sin(p.x * 2.6 + t * 0.41 + sin(p.x * 2.4 + t * 0.32) * 0.6) * 1.2 + z * 0.7;
                float flow2 = p.x * 3.1 + sin(p.y * 3.3 - t * 0.37 + sin(p.y * 3.1 - t * 0.27) * 0.5) * 1.0 - z * 0.5;
                float s1 = abs(sin(flow1 * 4.2 + t * 0.22));
                float s2 = abs(sin(flow2 * 3.9 - t * 0.18));
                float l1 = saturate(1.0 - s1); l1 *= l1; l1 *= l1; l1 *= l1; l1 *= l1;
                float l2 = saturate(1.0 - s2); l2 *= l2; l2 *= l2; l2 *= l2; l2 *= l2;
                float sheets = (l1 * 0.65 + l2 * 0.5) * smoothstep(1.05, 0.55, r);

                float3 windCol = Palette(saturate(0.24 + 0.26 * high + 0.25 * c1), 0.22);
                float3 col = base;
                col += windCol * sheets * (0.58 + 0.62 * lowmid + 0.52 * highmid + 0.38 * rms);
                col += float3(0.92, 0.96, 1.0) * white * (0.86 + 0.60 * rms + 0.50 * high + 0.32 * beat);
                col += float3(0.55, 0.75, 1.0) * c1 * c2 * depthFade * (0.42 + 0.45 * highmid) * 0.95;

                float beam = 0.5 + 0.5 * sin(a * 5.0 + r * 9.0 - t * 1.7 + 1.2 * sin(t * 0.23));
                float flash = beam * beam; flash *= flash; flash *= flash; flash *= flash;
                float reach = smoothstep(0.03, 0.16, r) * smoothstep(1.0, 0.45, r);
                float energy = saturate(beat * 0.42 + high * 0.38 + rms * 0.20);
                col += float3(0.88, 0.95, 1.0) * flash * reach * energy * 0.95;
                return col;
            }

            // ---------------------------------------------------------------
            // Mode 4: Silent Knowledge - thin world line with glints
            // ---------------------------------------------------------------
            float3 ModeSilent(float2 p, float r, float a, float t)
            {
                float react = saturate(_Reactivity);
                float bass = saturate(_Bass * react);
                float high = saturate(_High * react);
                float rms = saturate(_Rms * react);
                float beat = saturate(_Beat * react);
                float3 base = float3(0.002, 0.0025, 0.006);

                float breath = 0.5 + 0.5 * sin(t * 1.2566);
                float y0 = -0.015;
                float worldLine = exp(-abs(p.y - y0) * 190.0);
                float aura = exp(-abs(p.y - y0) * 9.0);
                float gain = 0.16 + 0.16 * breath + 0.62 * rms + 0.30 * bass;
                float3 col = base + float3(0.55, 0.72, 1.0) * worldLine * gain * 1.8;
                col += float3(0.10, 0.16, 0.30) * aura * (0.16 + 0.2 * breath + 0.3 * rms);

                float second = smoothstep(0.80, 0.95, 0.5 + 0.5 * sin(t * 0.16 + 1.4));
                float sy = 0.075 + 0.022 * sin(t * 0.19);
                col += float3(0.32, 0.48, 0.82) * second * exp(-abs(p.y - sy) * 260.0) *
                       (0.25 + 0.35 * breath + 0.25 * rms);

                float quiet = saturate(1.0 - rms * 1.4);
                float gx = p.x * 8.0 - t * 0.07;
                float cell = floor(gx);
                float f = frac(gx);
                float h = Hash11(cell * 1.31 + 0.7);
                float h2 = Hash11(cell * 2.17 + 3.3);
                float tw = saturate(0.5 + 0.5 * sin(t * (1.4 + 1.8 * h2) + h * 50.0));
                tw *= tw; tw *= tw; tw *= tw; tw *= tw; tw *= tw;
                float glint = exp(-abs(p.y - y0) * 120.0) * saturate(1.0 - abs(f - 0.5) * 4.0);
                glint *= glint; glint *= glint;
                float glintMask = step(0.38, h);
                col += float3(0.86, 0.93, 1.0) * glint * tw * glintMask * (0.5 + 0.95 * quiet + 0.35 * high) * 2.1;
                col += float3(0.26, 0.42, 0.78) * exp(-abs(p.y - y0) * 15.0) *
                       saturate(tw * 2.0) * glintMask * (0.10 + 0.28 * quiet);

                float gx2 = p.x * 4.2 + 1.7 - t * 0.04;
                float cell2 = floor(gx2);
                float f2 = frac(gx2);
                float h3 = Hash11(cell2 * 3.11 + 5.2);
                float pulse2 = saturate(0.5 + 0.5 * sin(t * (0.55 + 0.45 * Hash11(cell2 * 1.9 + 2.2)) + h3 * 40.0));
                pulse2 *= pulse2; pulse2 *= pulse2; pulse2 *= pulse2; pulse2 *= pulse2; pulse2 *= pulse2;
                float x2 = (f2 - 0.5) * 4.0;
                float splash = exp(-x2 * x2 * 1.6) * exp(-abs(p.y - y0) * 26.0) * pulse2 * step(0.45, h3);
                col += float3(0.72, 0.86, 1.0) * splash * (0.55 + 0.75 * quiet + 0.55 * high + 0.35 * beat) * 1.55;

                float travel = 0.5 + 0.5 * sin(p.x * 5.0 - t * 2.0);
                travel *= travel; travel *= travel; travel *= travel;
                float waveGlow = travel * exp(-abs(p.y - y0) * 34.0) * (0.20 + 0.55 * rms + 0.40 * beat);
                col += float3(0.5, 0.68, 1.0) * waveGlow * 0.85;
                return col;
            }

            // ---------------------------------------------------------------
            // Mode 5: The Eagle - black hole, photon ring, orbiting stars
            // ---------------------------------------------------------------
            float3 ModeEagle(float2 p, float r, float a, float t)
            {
                float react = saturate(_Reactivity);
                float bass = saturate(_Bass * react);
                float lowmid = saturate(_LowMid * react);
                float high = saturate(_High * react);
                float rms = saturate(_Rms * react);
                float beat = saturate(_Beat * react);

                float2 center = float2(0.10 + 0.12 * sin(t * 0.06), 0.04 + 0.09 * cos(t * 0.05));
                float2 d = p - center;
                float dr = length(d);
                float da = atan2(d.y, d.x);

                float holeR = 0.34 + 0.012 * sin(t * 0.35);
                float hole = smoothstep(holeR + 0.015, holeR - 0.02, dr);

                float3 col = float3(0.003, 0.003, 0.010) + float3(0.010, 0.008, 0.028) * exp(-dr * 1.2);

                float orbitBase = t * 0.085;
                float stars = 0.0;
                for (int k = 0; k < 3; k++)
                {
                    float fk = (float)k;
                    float rotA = -orbitBase * (1.0 + fk * 0.42);
                    float2 rd = float2(d.x * cos(rotA) - d.y * sin(rotA), d.x * sin(rotA) + d.y * cos(rotA));
                    float swirl = 0.22 / (dr + 0.12);
                    float2 q = float2(rd.x * cos(swirl) - rd.y * sin(swirl), rd.x * sin(swirl) + rd.y * cos(swirl));
                    float scale = 3.2 + fk * 3.1;
                    float2 g = q * scale + float2(fk * 13.7, fk * 7.3);
                    float2 cell = floor(g);
                    float2 f = frac(g);
                    float h = Hash21(cell + fk * 23.1);
                    float h2 = Hash21(cell * 1.7 + fk * 4.3 + 9.0);
                    float2 c = float2(0.2 + 0.6 * h, 0.2 + 0.6 * h2);
                    float rad = 0.05 + 0.09 * frac(h * 31.0);
                    float dd = length(f - c);
                    float star = saturate(1.0 - dd / rad);
                    star *= star; star *= star;
                    float tw = 0.55 + 0.45 * sin(t * (0.8 + 1.7 * h2) + h * 60.0 + fk * 2.0);
                    float density = step(0.52 - 0.08 * fk, frac(h * 13.0));
                    stars += star * tw * density * (0.62 + 0.45 * frac(h2 * 17.0));
                }
                float3 starCol = lerp(float3(0.78, 0.86, 1.0), float3(1.0, 0.86, 0.72), saturate(0.25 + 0.50 * high));
                col += starCol * stars * (0.95 + 0.40 * rms + 0.30 * high) * (1.0 - hole);

                float ringThin = exp(-abs(dr - holeR) * 72.0);
                float ringGlow = exp(-abs(dr - holeR) * 6.5);
                float ringHalo = exp(-abs(dr - holeR) * 2.4);
                float arcs = 0.5 + 0.5 * sin(da * 3.0 + t * 0.9 + log(dr + 0.05) * 9.0);
                arcs *= arcs; arcs *= arcs; arcs *= arcs;
                float3 ringCol = lerp(float3(1.0, 0.42, 0.12), float3(0.72, 0.42, 1.0), saturate(0.22 + 0.42 * high));
                float outside = 1.0 - hole;
                col += ringCol * ringThin * (1.12 + 0.50 * beat + 0.30 * rms) * outside;
                col += ringCol * ringGlow * 0.38 * (0.58 + 0.50 * rms + 0.35 * bass) * outside;
                col += ringCol * ringHalo * 0.15 * (0.55 + 0.32 * rms + 0.22 * lowmid) * outside;
                col += float3(1.0, 0.86, 0.66) * exp(-abs(dr - holeR * 1.015) * 150.0) *
                       (0.72 + 0.38 * beat + 0.30 * rms) * outside;
                col += ringCol * exp(-abs(dr - holeR - 0.085) * 20.0) * arcs *
                       (0.32 + 0.42 * lowmid + 0.30 * high) * 1.25 * outside;

                col *= lerp(1.0, 0.012, hole);
                return col;
            }

            // ---------------------------------------------------------------
            // Mode 6: Four Directions - mandala rings flying toward viewer
            // ---------------------------------------------------------------
            float3 ModeFour(float2 p, float r, float a, float t)
            {
                float react = saturate(_Reactivity);
                float bass = saturate(_Bass * react);
                float lowmid = saturate(_LowMid * react);
                float highmid = saturate(_HighMid * react);
                float high = saturate(_High * react);
                float rms = saturate(_Rms * react);
                float beat = saturate(_Beat * react);
                float3 base = float3(0.008, 0.006, 0.020) + float3(0.025, 0.012, 0.05) * exp(-r * 2.4);

                float3 nCol = float3(0.95, 0.16, 0.08);
                float3 eCol = float3(0.95, 0.78, 0.18);
                float3 sCol = float3(1.0, 0.36, 0.05);
                float3 wCol = float3(0.08, 0.42, 0.98);
                if (_Palette > 1.5)
                {
                    nCol = float3(0.15, 0.45, 0.95);
                    eCol = float3(0.35, 0.75, 1.0);
                    sCol = float3(0.55, 0.45, 1.0);
                    wCol = float3(0.85, 0.95, 1.0);
                }
                else if (_Palette > 0.5)
                {
                    nCol = float3(1.0, 0.22, 0.08);
                    eCol = float3(1.0, 0.55, 0.12);
                    sCol = float3(1.0, 0.82, 0.25);
                    wCol = float3(1.0, 0.95, 0.75);
                }

                float4 w;
                w.x = saturate(p.y) * (0.45 + 0.55 * bass);
                w.y = saturate(p.x) * (0.45 + 0.55 * lowmid);
                w.z = saturate(-p.y) * (0.45 + 0.55 * highmid);
                w.w = saturate(-p.x) * (0.45 + 0.55 * high);
                float wsum = max(0.001, w.x + w.y + w.z + w.w);
                float3 qCol = (nCol * w.x + eCol * w.y + sCol * w.z + wCol * w.w) / wsum;

                float totalEnergy = 0.25 + 0.55 * (bass + lowmid + highmid + high) * 0.25 + 0.25 * rms + 0.25 * beat;
                float sp = SpectrumAt(0.5 + 0.5 * sin(a * 2.0 + t * 0.25));

                float u = log(r + 0.06) * 4.4 - t * 0.95;
                float rings = 0.0;
                for (int k = 0; k < 7; k++)
                {
                    float fk = (float)k;
                    float b = frac(u * 1.55 + fk / 7.0);
                    float band = saturate(1.0 - abs(b - 0.5) * 16.0);
                    band *= band;
                    float dir = frac(fk * 0.5) > 0.25 ? -1.0 : 1.0;
                    float segs = 6.0 + fk * 2.0;
                    float pat = 0.5 + 0.5 * sin(a * segs + t * dir * (0.45 + fk * 0.16) + fk * 1.3);
                    float p2 = pat * pat;
                    float p4 = p2 * p2;
                    float ticks = p4 * p4;
                    float ageFade = smoothstep(0.0, 0.16, b) * smoothstep(1.0, 0.84, b);
                    float bw = (0.30 + 0.70 * ticks) * (0.7 + 0.55 * sp);
                    rings += band * bw * ageFade * (0.55 + 0.55 * fk / 7.0);
                }
                float outerFade = smoothstep(1.05, 0.72, r);
                float3 col = base;
                col += qCol * rings * (0.50 + 0.10 * totalEnergy + 0.72 * rms + 0.35 * beat + 0.24 * bass) * 1.95 * outerFade;

                float rayBeam = saturate(0.5 + 0.5 * sin(a * 4.0));
                float rays = rayBeam * rayBeam; rays *= rays; rays *= rays; rays *= rays; rays *= rays;
                float pulse = 0.5 + 0.5 * sin(log(r + 0.06) * 7.0 - t * 2.4);
                pulse *= pulse; pulse *= pulse; pulse *= pulse;
                rays *= smoothstep(1.0, 0.08, r) * (0.35 + 0.65 * pulse) * (0.45 + 0.35 * rms);
                col += lerp(float3(1.0, 0.92, 0.8), qCol, 0.35) * rays * 1.05;

                float centre = exp(-r * 13.0);
                float halo = 0.016 / (r * r + 0.007);
                float cross = exp(-abs(p.x) * 220.0) * exp(-abs(p.y) * 22.0) +
                              exp(-abs(p.y) * 220.0) * exp(-abs(p.x) * 22.0);
                col += float3(1.0, 0.9, 0.74) * centre * (0.72 + 0.72 * beat + 0.42 * bass);
                col += WarmRamp(0.72) * halo * (0.42 + 0.34 * rms + 0.22 * beat) * 0.55;
                col += float3(1.0, 0.94, 0.82) * cross * (0.26 + 0.20 * beat + 0.15 * rms);
                return col;
            }

            // ---------------------------------------------------------------
            // Mode 7: Sound Wave - luminous ribbon waveforms
            // ---------------------------------------------------------------
            float3 WaveColor(float x)
            {
                x = saturate(x);
                float3 c0 = float3(0.06, 0.20, 1.0);
                float3 c1 = float3(0.35, 0.22, 1.0);
                float3 c2 = float3(0.98, 0.16, 0.72);
                float3 c3 = float3(1.0, 0.40, 0.16);
                if (x < 0.34) return lerp(c0, c1, x / 0.34);
                if (x < 0.68) return lerp(c1, c2, (x - 0.34) / 0.34);
                return lerp(c2, c3, (x - 0.68) / 0.32);
            }

            float3 ModeWave(float2 p, float r, float a, float t)
            {
                float react = saturate(_Reactivity);
                float bass = saturate(_Bass * react);
                float lowmid = saturate(_LowMid * react);
                float highmid = saturate(_HighMid * react);
                float high = saturate(_High * react);
                float rms = saturate(_Rms * react);
                float beat = saturate(_Beat * react);
                float kick = saturate(_Kick * react);
                float snare = saturate(_Snare * react);
                float hat = saturate(_Hat * react);

                float3 col = float3(0.008, 0.007, 0.022) + float3(0.014, 0.018, 0.050) * exp(-r * r * 2.2);
                float x = clamp(p.x, -1.0, 1.0);
                float sp = SpectrumAt(x * 0.5 + 0.5);
                float energy = 0.35 * bass + 0.25 * lowmid + 0.22 * highmid + 0.18 * high + 0.45 * kick + 0.35 * rms;
                float ampScale = 0.72 + 0.55 * energy + 0.30 * sp * (0.5 + 0.5 * react);

                for (int k = 0; k < 6; k++)
                {
                    float fk = (float)k;
                    float phase = fk * 1.73 + 0.35 * sin(fk * 2.1);
                    float waveA = sin(x * (2.1 + 0.42 * fk) + t * (0.55 + 0.07 * fk) + phase);
                    float waveB = sin(x * (4.6 + 0.30 * fk) - t * (0.42 + 0.05 * fk) + phase * 1.91);
                    float waveC = sin(x * (8.2 + 0.55 * fk) + t * (0.75 + 0.03 * fk) + phase * 0.67);
                    float env = 0.55 + 0.45 * sin(x * (1.15 + 0.21 * fk) + phase * 0.8 + t * 0.22);
                    float amp = (0.075 + 0.045 * frac(fk * 0.371 + 0.17)) * (0.45 + 0.55 * env) * ampScale;
                    float baseY = (fk - 2.5) * 0.045 + 0.035 * sin(x * 1.6 + phase + t * 0.19);
                    float centerY = baseY + amp * (waveA * 0.70 + waveB * 0.36 + waveC * 0.14);
                    float thick = (0.070 + 0.035 * env + 0.030 * sp + 0.045 * energy) * (0.65 + 0.35 * (0.5 + 0.5 * waveA));
                    float v = (p.y - centerY) / thick;
                    float vAbs = abs(v);
                    float insideBand = 1.0 - smoothstep(0.88, 1.0, vAbs);
                    float falloff = exp(-v * v * 2.6);
                    float threadPhase = v * 5.5 + 0.55 * sin(x * 3.0 + t * 0.35 + fk * 1.2) + fk * 0.63;
                    float threads = 0.5 + 0.5 * cos(threadPhase * 6.2831853);
                    threads *= threads; threads *= threads; threads *= threads; threads *= threads;
                    float fine = 0.5 + 0.5 * cos(threadPhase * 18.8495559 + 1.3);
                    fine *= fine; fine *= fine; fine *= fine;
                    float ribbon = insideBand * falloff * (threads * 0.85 + fine * 0.15 + 0.08);
                    float packet = 0.72 + 0.28 * sin(x * (2.4 + 0.35 * fk) - t * (0.8 + 0.11 * fk) + fk * 2.3);
                    float bandReact = 0.75 + 0.25 * bass + 0.35 * kick + 0.30 * sp + 0.20 * rms;
                    float colT = frac(0.13 + 0.17 * fk + 0.25 * sin(x * 0.9 + fk * 1.4 + t * 0.12) + 0.10 * energy);
                    float3 ribbonCol = WaveColor(colT);
                    ribbonCol = lerp(ribbonCol, float3(1.0, 0.92, 0.96),
                        saturate(falloff * falloff * 0.35 + 0.22 * snare + 0.18 * hat));
                    col += ribbonCol * ribbon * packet * bandReact * (0.82 + 0.20 * fk);
                    float halo = exp(-v * v * 0.75) * (1.0 - smoothstep(1.2, 2.6, vAbs));
                    col += ribbonCol * halo * 0.09 * bandReact;
                }

                float seam = exp(-abs(p.y + 0.02) * 34.0) * exp(-p.x * p.x * 0.8);
                col += float3(0.75, 0.82, 1.0) * seam * (0.12 + 0.18 * rms + 0.12 * kick + 0.10 * hat);
                return col;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float2 uv = saturate(i.uv);
                float2 p = (uv - 0.5) * 2.0;
                float r = length(p);
                float a = atan2(p.y, p.x);
                float t = _Time.y;

                float mask;
                if (_Shape < 0.5)
                {
                    float edge = min(1.0 - abs(p.x), 1.0 - abs(p.y));
                    mask = smoothstep(0.0, 0.035, edge);
                }
                else if (_Shape < 1.5)
                {
                    mask = smoothstep(1.0, 0.948, r);
                }
                else
                {
                    float rim = max(abs(uv.x - 0.5), abs(uv.y - 0.5)) * 2.0;
                    mask = 1.0 - smoothstep(0.965, 1.0, rim);
                }

                float3 col;
                if (_Mode < 0.5)
                    col = ModePoint(p, r, a, t);
                else if (_Mode < 1.5)
                    col = ModeEgg(p, r, a, t);
                else if (_Mode < 2.5)
                    col = ModeDream(p, r, a, t);
                else if (_Mode < 3.5)
                    col = ModeWind(p, r, a, t);
                else if (_Mode < 4.5)
                    col = ModeSilent(p, r, a, t);
                else if (_Mode < 5.5)
                    col = ModeEagle(p, r, a, t);
                else if (_Mode < 6.5)
                    col = ModeFour(p, r, a, t);
                else
                    col = ModeWave(p, r, a, t);

                float react = saturate(_Reactivity);
                float kick = saturate(_Kick * react);
                float snare = saturate(_Snare * react);
                float hat = saturate(_Hat * react);
                float energy = saturate(_Rms * 0.40 + _Bass * 0.20 + _High * 0.12 + _Beat * 0.10 +
                                        _Kick * 0.18 + _Snare * 0.12 + _Hat * 0.10) * react;
                col = 1.0 - exp(-max(col, 0.0) * (1.42 + 0.38 * kick));
                col *= 1.0 + 0.34 * kick;

                // Hue Auto: visible music-driven drift around the base hue.
                // Spectral balance, kicks and two faster LFOs move it
                // continuously; the old formula stayed within ~0.03 hue and
                // took almost a minute per cycle, so it looked disabled.
                float autoShift = _HueAuto * react *
                    (0.28 * (_Centroid - 0.5) +
                     0.24 * (_High - _Bass) +
                     0.12 * (_Kick - 0.20) +
                     0.13 * sin(t * 0.43) +
                     0.06 * sin(t * 1.05 + 1.7)) *
                    (0.45 + 0.55 * energy);
                col = max(HueShift(col, (_Hue - 0.5) + autoShift), 0.0);
                float gradeLum = dot(col, float3(0.2126, 0.7152, 0.0722));
                col = lerp(float3(gradeLum, gradeLum, gradeLum), col, 1.18 + 0.05 * energy + 0.06 * kick);

                // Contrast is inverse to musical impact; the minimum contrast
                // at full drive is raised slightly (0.93) so loud passages keep
                // some bite.
                float drive = saturate(energy * 0.62 + kick * 0.22 + snare * 0.38 + hat * 0.48);
                float contrast = lerp(1.56, 0.93, drive);
                col = saturate((col - 0.5) * contrast + 0.5);

                float alpha = mask;
                if (_Mode > 1.5 && _Mode < 2.5)
                {
                    float lum = max(col.r, max(col.g, col.b));
                    alpha = mask * saturate(lum * 2.3);
                }
                float dither = (Hash21(uv * 1024.0 + frac(t) * 37.0) - 0.5) / 255.0;
                col = max(col + dither, 0.0);
                return fixed4(col, alpha);
            }
            ENDCG
        }
    }

    Fallback Off
}
