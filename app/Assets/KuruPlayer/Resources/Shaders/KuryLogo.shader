// KURU wordmark: crisp SDF alpha + baked colour plate, wrapped in a VHS
// tape layer — barrel-bulged tube optics, chromatic aberration, tape
// wobble, a rolling tracking band, head-switch noise, animated colour
// grain, dropout streaks, scanlines and mains flutter. Alpha comes from a
// signed distance field, so edges stay smooth at every distance thanks to
// fwidth-based one-pixel coverage. Output is premultiplied: aberration
// fringes add light outside the core outline, which the classic SrcAlpha
// blend cannot express.
Shader "KuruPlayer/KuryLogo"
{
    Properties
    {
        _MainTex ("Colour", 2D) = "white" {}
        _SdfTex ("SDF", 2D) = "white" {}
        _SdfWidth ("SDF Width (texels)", Float) = 1024
        _SdfHeight ("SDF Height (texels)", Float) = 456
        _SdfRange ("SDF Range (texels)", Float) = 12
        _Boost ("Colour Boost", Float) = 1.45
        _Floor ("Gradient Floor", Range(0, 1)) = 0.62
        _ColorA ("Gradient A", Color) = (0.80, 0.05, 0.62, 1)
        _ColorB ("Gradient B", Color) = (0.03, 0.62, 0.95, 1)
        _ColorC ("Gradient C", Color) = (0.07, 0.48, 0.98, 1)
        _ColorD ("Gradient D", Color) = (0.55, 0.08, 0.82, 1)
        _StopAB ("Stop A-B", Range(0, 1)) = 0.35
        _StopBC ("Stop B-C", Range(0, 1)) = 0.65
        _RimColor ("Rim Colour", Color) = (0.65, 0.90, 1.00, 1)
        _RimStrength ("Rim Strength", Range(0, 2)) = 0.22
        _RimPixels ("Rim Width (screen px)", Range(0.5, 6)) = 1.8
        // Positive values erode the glyph by that many screen pixels, which
        // keeps small wordmarks from reading as bold; negative values thicken.
        _EdgeBias ("Edge Bias (screen px)", Range(-1, 1)) = 0
        _GlowStrength ("Neon Glow", Range(0, 3)) = 0.55
        _GlowRadius ("Glow Radius (screen px)", Range(0.5, 8)) = 2.6
        _Pulse ("Brightness", Range(0, 2)) = 1
        _RgbSplit ("RGB Split", Range(0, 0.05)) = 0
        _Glitch ("Glitch", Range(0, 1)) = 0
        _GlitchSeed ("Glitch Seed", Float) = 0
        _Vhs ("VHS Amount", Range(0, 1)) = 0
        _VhsSeed ("VHS Seed", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Cull Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        // Premultiplied output: fringes add light where only a shifted
        // coverage sample exists, so the blend must not multiply again.
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            sampler2D _MainTex;
            sampler2D _SdfTex;
            float _SdfWidth;
            float _SdfHeight;
            float _SdfRange;
            float _Boost;
            float _Floor;
            float4 _ColorA;
            float4 _ColorB;
            float4 _ColorC;
            float4 _ColorD;
            float _StopAB;
            float _StopBC;
            float4 _RimColor;
            float _RimStrength;
            float _RimPixels;
            float _EdgeBias;
            float _GlowStrength;
            float _GlowRadius;
            float _Pulse;
            float _RgbSplit;
            float _Glitch;
            float _GlitchSeed;
            float _Vhs;
            float _VhsSeed;

            // SDF coverage at an arbitrary (possibly channel-shifted) UV,
            // sharing the edge ramp of the centre sample.
            half SdfCoverage(float2 suv, half px, half aa)
            {
                half sd = (half)tex2D(_SdfTex, saturate(suv)).r;
                half dist = (sd - 0.5h) * 2.0h * (half)_SdfRange;
                half d = (half)_EdgeBias * px - dist;
                return smoothstep(aa, -aa, d);
            }

            v2f vert (appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            fixed4 frag (v2f i) : SV_Target
            {
                float2 uv0 = i.uv;
                float2 uv = uv0;

                // ---- VHS tape transport and tube optics -----------------
                // Barrel bulge (the picture swells toward the glass edge),
                // slow skew wobble, interlace field jitter, a rolling
                // tracking band and the head-switch strip at the bottom
                // edge. Everything is scaled by _Vhs and stepped by
                // _VhsSeed, which the UI advances at ~24 fps.
                float bandMask = 0.0;
                float bandNoise = 0.0;
                float headSwitch = 0.0;
                if (_Vhs > 0.001)
                {
                    float2 c = uv - 0.5;
                    uv = 0.5 + c * (1.0 - 0.22 * _Vhs * dot(c, c));

                    float wob = sin(uv.y * 7.0 + _VhsSeed * 2.31) +
                                0.6 * sin(uv.y * 19.0 - _VhsSeed * 1.73);
                    uv.x += wob * 0.0016 * _Vhs * (1.3 - uv.y);
                    uv.y += (step(0.5, frac(_VhsSeed * 0.3183)) - 0.5) * 0.0014 * _Vhs;

                    float bandY = frac(_VhsSeed * 0.0213);
                    bandNoise = frac(sin(floor(uv.y * 96.0) * 91.17 + _VhsSeed * 53.71) * 43758.5453);
                    bandMask = exp(-(uv.y - bandY) * (uv.y - bandY) * 480.0) * step(0.3, bandNoise);
                    uv.x += (bandNoise - 0.5) * 0.014 * bandMask;

                    headSwitch = smoothstep(0.055, 0.0, uv.y);
                    float hsRow = floor(uv0.y * 180.0);
                    uv.x += (frac(sin(hsRow * 17.31 + _VhsSeed * 91.37) * 2453.71) - 0.5)
                            * 0.024 * headSwitch;
                }

                // Glitch: horizontal tear bands. Deterministic from the seed
                // so only a few rows jump per burst; saturate keeps the edges
                // from sampling outside the plate.
                if (_Glitch > 0.001)
                {
                    float band = floor(uv.y * 30.0);
                    float rnd = frac(sin(band * 12.9898 + _GlitchSeed * 78.233) * 43758.5453);
                    float gate = step(1.0 - _Glitch * 0.55, rnd);
                    uv.x = saturate(uv.x + (rnd * 2.0 - 1.0) * _Glitch * 0.055 * gate);
                }

                // Warps can push a sample past the plate; those pixels are
                // empty rather than wrapped.
                float inQ = step(0.0, uv.x) * step(uv.x, 1.0) * step(0.0, uv.y) * step(uv.y, 1.0);

                // One screen pixel expressed in SDF texels. Measured on the
                // un-warped UV so tears and warps do not inflate edge width.
                half2 fwUv = (half2)fwidth(i.uv);
                half2 texelStep = half2(fwUv.x * (half)_SdfWidth,
                                        fwUv.y * (half)_SdfHeight);
                half px = max(max(texelStep.x, texelStep.y), 1e-4h);

                // Analytic SDF edge on the centre sample; a single
                // fwidth-based coverage ramp in half precision. d is negative
                // inside the outline, so the reversed smoothstep edges give
                // full alpha inside. A positive _EdgeBias erodes the outline
                // (negative dilates), measured in screen pixels.
                half sd = (half)tex2D(_SdfTex, uv).r;
                half dist = (sd - 0.5h) * 2.0h * (half)_SdfRange;
                half d = (half)_EdgeBias * px - dist;
                half aa = max(fwidth(d), 1e-4h);
                half aG = smoothstep(aa, -aa, d) * (half)inQ;

                // Chromatic aberration: the code drives _RgbSplit on glitch
                // bursts; _Vhs keeps a tape floor under it, swollen inside
                // the tracking band and the head-switch strip. The coverage
                // itself splits, so red/blue ghosts reach outside the glyph.
                float split = _RgbSplit + _Vhs * 0.0026 + bandMask * 0.005 + headSwitch * 0.006;
                half aR = aG;
                half aB = aG;
                if (split > 0.0001)
                {
                    aR = SdfCoverage(uv + float2(split, split * 0.18), px, aa) * (half)inQ;
                    aB = SdfCoverage(uv - float2(split, split * 0.18), px, aa) * (half)inQ;
                }

                // Colour plate sampled with the same split: cyan/magenta
                // fringe on the gradients inside the glyph.
                half3 baked;
                if (split > 0.0001)
                {
                    half3 cR = (half3)tex2D(_MainTex, saturate(uv + float2(split, 0))).rgb;
                    half3 cG = (half3)tex2D(_MainTex, uv).rgb;
                    half3 cB = (half3)tex2D(_MainTex, saturate(uv - float2(split, 0))).rgb;
                    baked = half3(cR.r, cG.g, cB.b) * (half)_Boost;
                }
                else
                {
                    baked = (half3)tex2D(_MainTex, uv).rgb * (half)_Boost;
                }

                half3 grad = (half3)_ColorA.rgb;
                grad = lerp(grad, (half3)_ColorB.rgb, smoothstep(0.0h, (half)_StopAB, (half)uv.x));
                grad = lerp(grad, (half3)_ColorC.rgb, smoothstep((half)_StopAB, (half)_StopBC, (half)uv.x));
                grad = lerp(grad, (half3)_ColorD.rgb, smoothstep((half)_StopBC, 1.0h, (half)uv.x));

                half3 body = max(baked, grad * (half)_Floor);

                // Wide soft halo around every tube: the staple of a neon sign.
                // abs(dist) is the distance to the outline in texels, so the
                // falloff stays constant on screen at any logo size.
                half glow = exp(-abs(dist) / (px * max((half)_GlowRadius, 0.001h)));
                body += grad * glow * (half)_GlowStrength;

                half rim = saturate(1.0h - abs(dist) / (px * max((half)_RimPixels, 0.001h)));
                rim *= rim;
                body += (half3)_RimColor.rgb * rim * (half)_RimStrength;

                // ---- VHS tape texture -----------------------------------
                if (_Vhs > 0.001)
                {
                    // Per-cell grain, tinted per channel: tape noise is never
                    // grey. uv0 keeps the cells stable under the warps.
                    float2 gp = floor(uv0 * float2(320.0, 180.0));
                    float g1 = frac(sin(dot(gp, float2(127.1, 311.7)) + _VhsSeed * 43.71) * 43758.5453);
                    float g2 = frac(sin(dot(gp + 41.3, float2(269.5, 183.3)) + _VhsSeed * 57.13) * 43758.5453);
                    body.r *= 1.0 + (g1 - 0.5) * 0.34;
                    body.b *= 1.0 + (g2 - 0.5) * 0.30;
                    body.g *= 1.0 + (frac(g1 * 7.31) - 0.5) * 0.22;

                    // Dropout streaks: rare bright horizontal dashes.
                    float row = floor(uv0.y * 48.0);
                    float sr = frac(sin(row * 91.33 + _VhsSeed * 71.13) * 43758.5453);
                    float dash = step(1.0 - 0.055, sr) *
                                 (1.0 - smoothstep(0.0, 0.22, abs(uv0.x - frac(sr * 71.7))));
                    body += dash * 0.55;

                    // The tracking band drags brightness with it.
                    body += bandMask * (0.20 + 0.55 * bandNoise);

                    // Head-switch strip: crushed bright noise.
                    body = lerp(body, half3(0.90h, 0.90h, 0.95h) * (0.30h + 0.70h * (half)bandNoise),
                                headSwitch * 0.55);

                    // Scanlines, one every ~3 screen pixels.
                    float pxH = 1.0 / max(fwidth(i.uv.y), 1e-5);
                    body *= 1.0 - 0.14 * (0.5 + 0.5 * sin(uv0.y * pxH * 2.0943951));

                    // Glass vignette: the tube darkens toward the corners.
                    float vr = length((uv0 - 0.5) * float2(1.7, 2.1));
                    body *= 1.0 - 0.20 * smoothstep(0.45, 1.05, vr);

                    // Mains flutter of the whole frame.
                    body *= 1.0 + (frac(sin(_VhsSeed * 12.9898) * 43758.5453) - 0.5) * 0.12;
                }

                // ---- Premultiplied composition ---------------------------
                half wR = saturate(aR - aG);
                half wB = saturate(aB - aG);
                half alpha = saturate(aG + wR + wB);

                // Fringes keep the glyph colour, pushed warm / cool like tape
                // ghosting; each weight only covers where that channel's
                // shifted edge lies outside the core outline.
                half3 bodyR = body * half3(1.00h, 0.45h, 0.85h) + half3(0.06h, 0.00h, 0.03h);
                half3 bodyB = body * half3(0.45h, 0.75h, 1.00h) + half3(0.00h, 0.02h, 0.06h);
                half3 rgb = body * aG + bodyR * wR + bodyB * wB;

                half4 tint = (half4)i.color;
                rgb *= tint.rgb * tint.a * (half)_Pulse;
                alpha *= tint.a;

                return fixed4(rgb, alpha);
            }
            ENDCG
        }
    }
    Fallback Off
}
