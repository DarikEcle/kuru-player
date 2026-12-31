Shader "KuruPlayer/VrVideo"
{
    Properties
    {
        _MainTex ("Video", 2D) = "black" {}
        // 0 = mono, 1 = side-by-side, 2 = over/under.
        _StereoLayout ("Stereo Layout", Float) = 0
        // 1 = per-eye source is equidistant fisheye (180), not equirect.
        _SourceFisheye ("Source Fisheye", Float) = 0
        // 1 = propagate source per-pixel transparency (alpha); else opaque.
        _VideoTransparency ("Video Transparency", Float) = 0
        // 0 = source alpha, 1 = picked-colour YCbCr key, 2 = alpha-packed matte.
        _TransparencyKeyMode ("Transparency Key Mode", Float) = 0
        _TransparencyKeyColor ("Transparency Key Color", Color) = (0.5,0.5,0.5,1)
        // Recalibrated Key strength (0..1).
        _TransparencyKeyTolerance ("Transparency Key Strength", Range(0,1)) = 0.12
        _EdgeSoftness ("Edge Softness", Range(0,1)) = 0.3
        _AreaPriority ("Area Priority", Range(0,1)) = 0
        _PackedChannel ("Alpha Packed Channel", Float) = 0
        _PackedInvert ("Alpha Packed Invert", Float) = 0
        _Is180 ("Is 180", Float) = 1
        _AutoConvergenceShift ("Auto Convergence Shift", Float) = 0
        _Sharpness ("Sharpness", Range(0, 2)) = 0
        _Saturation ("Saturation", Range(0.5, 1.6)) = 1
        _Contrast ("Contrast", Range(0.7, 1.5)) = 1
        _Gamma ("Gamma", Range(0.7, 1.5)) = 1
        _Deband ("Deband", Range(0, 0.1)) = 0
        _ColorIsolationHue ("Сolor Isolation Hue", Range(0, 1)) = 0
        _ColorIsolationMix ("Сolor Isolation Blend", Range(0, 1)) = 1
        _ColorIsolationWidth ("Сolor Isolation Width", Range(0, 1)) = 0.5
        _GlobalHue ("Global Hue", Range(0, 1)) = 0
        _TritoneMode ("Tritone Mode", Float) = 0
        _TriShadow ("Tritone Shadow", Color) = (0.043,0.035,0.118,1)
        _TriMid ("Tritone Mid", Color) = (0.0,0.847,0.839,1)
        _TriHigh ("Tritone High", Color) = (1.0,0.118,0.478,1)
        _TriMidPoint ("Tritone Mid Point", Range(0.2, 0.8)) = 0.5
        _UvScale ("UV Scale", Float) = 1
        _ViewDistance ("View Distance", Float) = 0
        _IpdShift ("IPD Shift", Float) = 0
        _NightOn ("Night On", Float) = 0
        _NightDarken ("Night Darken", Range(0, 1)) = 0.55
        _NightTint ("Night Tint", Range(0, 1)) = 0.45
        _NightBrightness ("Night Brightness", Range(0.2, 2)) = 1
        _NightBeam ("Night Beam", Range(0, 1)) = 0.35
        _NightFlashHeight ("Flashlight Height", Range(0, 1)) = 0.12
        _NightFlashlight ("Flashlight On", Float) = 1
        _NightUseDepth ("Night Depth", Float) = 0
        _NightSourceWorld ("Flashlight Source World", Vector) = (0, 0, 0, 0)
        _NightSourceDir ("Flashlight Direction", Vector) = (0, 0, 1, 0)
        _NightStyle ("Night Style", Float) = 0
        _NightMix ("Night Mix", Range(0, 1)) = 0.5
        _NeonGlow ("Kaleidoscope", Range(0, 1)) = 0.35
_FlipHorizontal ("Flip horizontal", Float) = 0
_FlipVertical ("Flip vertical", Float) = 0
_Rotate90CW ("Rotate 90 clockwise count", Float) = 0
        _NightNeonFillHue ("Neon Fill Hue", Range(0, 1)) = 0.58
        _NightNeonLineHue ("Neon Line Hue", Range(0, 1)) = 0.66
        _NightIrHue ("IR Fill Hue", Range(0, 1)) = 0.5
        _NightIrContrast ("IR Contrast", Range(0, 1)) = 0.65
        _HeadFwd ("Head Forward", Vector) = (0, 0, 1, 0)
        _HeadUp ("Head Up", Vector) = (0, 1, 0, 0)
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Background"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
        }

        Cull Off
        ZWrite Off
        ZTest LEqual
        // Straight-alpha colour, coverage accumulated into destination alpha
        // (One OneMinusSrcAlpha) so semi-transparent matte/key edges keep
        // their real coverage over the passthrough eye buffer (alpha 0).
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float _StereoLayout;
            float _SourceFisheye;
            float _VideoTransparency;
            float _TransparencyKeyMode;
            float4 _TransparencyKeyColor;
            float _TransparencyKeyTolerance;
            float _EdgeSoftness;
            float _AreaPriority;
            float _PackedChannel;
            float _PackedInvert;
            float3 _KeyHSV;
            float _Is180;
            float _AutoConvergenceShift;
            float _Sharpness;
            float _Saturation;
            float _Contrast;
            float _Gamma;
            float _Deband;
            float _ColorIsolationHue;
            float _ColorIsolationMix;
            float _ColorIsolationWidth;
            float _GlobalHue;
            float _TritoneMode;
            float4 _TriShadow;
            float4 _TriMid;
            float4 _TriHigh;
            float _TriMidPoint;
            float _UvScale;
            float _ViewDistance;
            float _IpdShift;
            float _NightOn;
            float _NightDarken;
            float _NightTint;
            float _NightBrightness;
            float _NightBeam;
            float _NightFlashHeight;
            float _NightFlashlight;
            float _NightUseDepth;
            float4 _NightSourceWorld;
            float4 _NightSourceDir;
            float _NightStyle;
            float _NightMix;
            float _NeonGlow;
            float _FlipHorizontal;
            float _FlipVertical;
            float _Rotate90CW;
            float _NightNeonFillHue;
            float _NightNeonLineHue;
            float _NightIrHue;
            float _NightIrContrast;
            float4 _HeadFwd;
            float4 _HeadUp;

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
                float3 world : TEXCOORD1;
                float3 dir : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                o.world = mul(unity_ObjectToWorld, v.vertex).xyz;
                // Object-space direction on the sphere; the mesh vertices are
                // unit vectors scaled by the sphere radius.
                o.dir = normalize(v.vertex.xyz);
                return o;
            }

            // Frame orientation before Kaleidoscope. rotate90 = 0..3 quarter-turns CW.
            float2 OrientUv(float2 uv, float flipH, float flipV, float rotate90)
            {
                float2 p = uv;
                int rot = ((int)rotate90) % 4;
                if (rot < 0) rot += 4;
                if (rot == 1)      p = float2(1.0 - uv.y, uv.x);
                else if (rot == 2) p = float2(1.0 - uv.x, 1.0 - uv.y);
                else if (rot == 3) p = float2(uv.y, 1.0 - uv.x);

                if (flipH > 0.5) p.x = 1.0 - p.x;
                if (flipV > 0.5) p.y = 1.0 - p.y;
                return p;
            }

            // Kaleidoscope UV folding inside one eye. amount=0 passthrough.
            float2 KaleidoscopeUv(float2 uv, float amount)
            {
                float k = saturate(amount);
                if (k <= 0.0001) return uv;

                float2 p = uv - 0.5;
                float r = length(p);
                float a = atan2(p.y, p.x);   // Unity atan2(y,x)
                float segments = lerp(2.0, 16.0, k);       // stronger wrapping
                float sector = 6.28318530718 / segments;
                float foldedA = abs(frac(a / sector + 0.5) - 0.5) * sector;
                float2 folded = 0.5 + r * float2(cos(foldedA), sin(foldedA));
                return clamp(folded, 0.0, 1.0);
            }

            float3 SampleSharp(float2 uv)
            {
                float3 c = tex2D(_MainTex, uv).rgb;

                if (_Sharpness > 0.001)
                {
                    float2 t = _MainTex_TexelSize.xy;
                    float3 n = tex2D(_MainTex, uv + float2(t.x, 0)).rgb;
                    float3 s = tex2D(_MainTex, uv - float2(t.x, 0)).rgb;
                    float3 e = tex2D(_MainTex, uv + float2(0, t.y)).rgb;
                    float3 w = tex2D(_MainTex, uv - float2(0, t.y)).rgb;
                    float3 blur = (n + s + e + w) * 0.25;
                    float3 sharper = c + (c - blur) * _Sharpness;

                    // Anti-ringing: never let the mask exceed the range of
                    // the taps. Otherwise a compressed edge overshoots past
                    // white and appears as a single-pixel speck.
                    float3 mn = min(c, min(min(n, s), min(e, w)));
                    float3 mx = max(c, max(max(n, s), max(e, w)));
                    c = clamp(sharper, mn, mx);
                }

                return c;
            }

            float3 HueRgb(float h)
            {
                float3 k = float3(1.0, 2.0 / 3.0, 1.0 / 3.0);
                float3 p = abs(frac(h + k) * 6.0 - 3.0);
                return saturate(p - 1.0);
            }

            // ---- IR film stock helpers (flat + VR shaders share this math) ----
            half IRLuma709(half3 c)
            {
                return dot(c, half3(0.2126, 0.7152, 0.0722));
            }

            // Soft shoulder above 0.8: highlights approach 1 asymptotically,
            // so bright/pink foliage keeps leaf texture instead of clipping.
            half IRHighlightRolloff(half x)
            {
                const half knee = (half)0.8;
                const half span = (half)0.2;
                half over = max(x - knee, (half)0.0);
                half rolled = knee + span * over / (over + span);
                return x <= knee ? x : rolled;
            }

            // Normalize a spectral preset to unit Rec.709 luminance before
            // scaling by IR energy. Exposure then follows irLuma only, never
            // the selected film stock/hue position.
            half3 IRNormalizeTone(half3 raw, half energy)
            {
                raw = max(raw, half3(0.0001, 0.0001, 0.0001));
                half luma = max(IRLuma709(raw), (half)0.02);
                return raw * (energy / luma);
            }

            // 850nm+ orthochromatic response: highlight shoulder plus
            // midtone microcontrast with a small positive lift. f(x) >= x,
            // so the mono stock never sinks below the IR energy map.
            half IROrthoCurve(half x)
            {
                x = IRHighlightRolloff(max(x, (half)0.0));
                return saturate(x + (half)0.28 * x * x * ((half)1.0 - x));
            }

            // Filmic S-curve for IR contrast: 0 = linear/soft (all half-tones
            // preserved), 1 = velvety shadows and glowing highlights. The
            // polynomial stays monotonic (no hard clipping).
            half IRFilmScalar(half x, half contrast)
            {
                x = IRHighlightRolloff(max(x, (half)0.0));
                half k = saturate(contrast) * (half)1.55;
                return saturate(x + k * x * ((half)1.0 - x) * (x - (half)0.5));
            }

            half3 IRFilmicChannels(half3 c, half contrast)
            {
                c = max(c, half3(0.0, 0.0, 0.0));
                c = half3(
                    IRHighlightRolloff(c.r),
                    IRHighlightRolloff(c.g),
                    IRHighlightRolloff(c.b));

                half k = saturate(contrast) * (half)1.55;
                c = c + k * c * (half3(1.0, 1.0, 1.0) - c) * (c - half3(0.5, 0.5, 0.5));
                return saturate(c);
            }

            // Anchor toned chroma to the scalar filmic luminance and soft-limit
            // out-of-gamut highlights by desaturating toward same-luma grey.
            // Output luminance depends only on IR energy, never on the fill
            // hue, so moving the hue fader never dims the frame.
            half3 IRStableFilmicTone(half3 baseColor, half contrast)
            {
                half target = IRFilmScalar(IRLuma709(baseColor), contrast);
                half3 graded = IRFilmicChannels(baseColor, contrast);
                half actual = max(IRLuma709(graded), (half)0.0001);
                graded *= target / actual;

                half peak = max(graded.r, max(graded.g, graded.b));
                half over = max(peak - (half)1.0, (half)0.0);
                half span = max(peak - target, (half)0.0001);
                half desat = saturate(over / span);
                return lerp(graded, half3(target, target, target), desat);
            }

            // Night filter: darken, cool grade, flashlight (head or controller
            // ray) and combinable styles. Edge detection reads source pixels,
            // including shadowed areas; styles are blended, not exclusive.
            float3 NightLook(float3 col, float2 uv, float3 world)
            {
                if (_NightOn < 0.5)
                    return col;

                float light = 1.0 - _NightDarken;
                if (_NightFlashlight > 0.5)
                {
                    float3 fwd = normalize(_NightSourceDir.xyz);
                    float3 source = _NightSourceWorld.xyz;
                    float3 toFragment = normalize(world - source);
                    float ang = acos(saturate(dot(toFragment, fwd)));

                    // Flashlight cone. Outside darkness can reach pure black;
                    // inside, light returns smoothly across the full cone.
                    float radius = lerp(0.14, 1.08, _NightBeam);
                    float beam = 1.0 - smoothstep(0.0, radius, ang);
                    light = lerp(1.0 - _NightDarken, 1.0, beam);
                }
                col *= light * _NightBrightness;

                // Cool night grade.
                col = lerp(col, col * float3(0.58, 0.74, 1.22), _NightTint);

                int styleBits = (int)_NightStyle;

                if (styleBits == 0)
                    return col;

                float3 styled = col;
                float2 t = _MainTex_TexelSize.xy;
                float3 lum = float3(0.2126, 0.7152, 0.0722);

                float lc = dot(tex2D(_MainTex, uv).rgb, lum);
                float lx = dot(tex2D(_MainTex, saturate(uv + float2(t.x, 0.0))).rgb, lum);
                float ly = dot(tex2D(_MainTex, saturate(uv + float2(0.0, t.y))).rgb, lum);
                float edge = saturate((abs(lc - lx) + abs(lc - ly)) * 3.0);

                if ((styleBits & 1) != 0)
                {
                    // Neon: hued retained fill + hued outlines, including
                    // shadowed edges. Kaleidoscope handles UV wrapping above.
                    float stride = t.x;
                    float l1 = dot(tex2D(_MainTex, saturate(uv + float2(stride, 0.0))).rgb, lum);
                    float l2 = dot(tex2D(_MainTex, saturate(uv + float2(stride * 2.0, 0.0))).rgb, lum);
                    float l3 = dot(tex2D(_MainTex, saturate(uv - float2(stride, 0.0))).rgb, lum);
                    float l4 = dot(tex2D(_MainTex, saturate(uv - float2(stride * 2.0, 0.0))).rgb, lum);
                    float glow = saturate((abs(lc - l1) + abs(lc - l2) +
                                           abs(lc - l3) + abs(lc - l4)) * 0.8);

                    float3 fillTint = HueRgb(_NightNeonFillHue);
                    float3 lineColor = HueRgb(_NightNeonLineHue);
                    float3 neonFill = fillTint * (0.10 + lc * 0.30);
                    float3 neonLine = lineColor * (0.18 + edge * 1.6 + glow * 1.2);
                    float3 neon = lerp(neonFill, neonLine, saturate(edge * 2.0 + glow * 0.5));
                    styled = lerp(styled, neon, _NightMix);
                }

                if ((styleBits & 2) != 0)
                {
                    // IR styles: Wood-effect energy map first, then balanced
                    // 590nm / 720nm / 850nm film stocks and a filmic contrast
                    // curve. All maths runs in half precision (Quest 3).
                    half3 src = (half3)saturate(col);

                    half foliage = saturate(src.g - max(src.r, src.b) * (half)0.7);
                    half sky = saturate(src.b - max(src.r, src.g) * (half)0.8);
                    half irLuma = dot(src, half3(0.35, 0.65, 0.0))
                        + foliage * (half)0.55 - sky * (half)0.45;
                    irLuma = max(irLuma, (half)0.0);

                    half huePos = saturate((half)_NightIrHue);

                    // 0.0 Blue IR / Goldie (590nm): warm golden-white foliage
                    // and sapphire shadows from the source channel swap.
                    half3 swapped = half3(src.b * (half)0.4, src.g * (half)0.7,
                        src.r * (half)1.15);
                    half3 gold = half3(1.05, 0.95, 0.75) * irLuma;
                    half goldMix = saturate(foliage * (half)2.2
                        + smoothstep((half)0.25, (half)0.85, irLuma) * (half)0.45);
                    half3 raw590 = lerp(swapped, gold, goldMix);
                    half3 preset590 = IRNormalizeTone(raw590, irLuma);

                    // 0.5 Kodak Aerochrome (720nm): crimson/magenta foliage,
                    // soft pink-white foliage highlights, deep teal-indigo sky.
                    half3 tealDeep = half3(0.08, 0.22, 0.35);
                    half3 magenta = half3(1.15, 0.25, 0.55);
                    half3 pinkHi = half3(1.08, 0.78, 0.86);
                    half foliageMask = saturate(foliage * (half)2.2
                        + smoothstep((half)0.08, (half)0.45, irLuma) * (half)0.55);
                    half hiMask = smoothstep((half)0.55, (half)0.92, irLuma)
                        * saturate(foliage * (half)2.5 + (half)0.25);
                    half3 raw720 = lerp(tealDeep, magenta, foliageMask);
                    raw720 = lerp(raw720, pinkHi, hiMask);
                    half3 preset720 = IRNormalizeTone(raw720, irLuma);

                    // 1.0 Full Spectrum (850nm+): orthochromatic mono with a
                    // faint warm-silver film tone (unit luminance) and
                    // compensated exposure.
                    half3 warmSilver = IRNormalizeTone(half3(1.0, 0.99, 0.97), (half)1.0);
                    half3 preset850 = warmSilver * IROrthoCurve(irLuma);

                    half3 irColor = huePos <= (half)0.5
                        ? lerp(preset590, preset720, smoothstep((half)0.0, (half)0.5, huePos))
                        : lerp(preset720, preset850, smoothstep((half)0.5, (half)1.0, huePos));

                    irColor = IRStableFilmicTone(irColor, (half)_NightIrContrast);
                    styled = lerp(styled, saturate(irColor), _NightMix);
                }

                if ((styleBits & 4) != 0)
                {
                    // HDR imitation; can run on top of Neon / IR.
                    float3 hdr = col / (1.0 + max(col, 0.0001));
                    hdr = pow(saturate(hdr), 0.82) * 1.45;
                    styled = lerp(styled, hdr, _NightMix);
                }

                return styled;
            }

            // ---- Visual post effects (shared with the flat screen) ----

            // Halation / bloom: a soft halo gathered from bright source pixels
            // around the current texel. The fader selects how many luminance
            // levels join the halo (highlights only at 0, most of the frame at
            // 1); the halo strength itself stays at maximum.
            float3 HalationHalo(float2 uv, float amount)
            {
                float2 t = _MainTex_TexelSize.xy * 14.0;

                float3 acc = 0.0;
                acc += tex2D(_MainTex, clamp(uv + float2( t.x,  0.0), 0.001, 0.999)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2(-t.x,  0.0), 0.001, 0.999)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2( 0.0,  t.y), 0.001, 0.999)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2( 0.0, -t.y), 0.001, 0.999)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2( t.x,  t.y), 0.001, 0.999)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2(-t.x,  t.y), 0.001, 0.999)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2( t.x, -t.y), 0.001, 0.999)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2(-t.x, -t.y), 0.001, 0.999)).rgb;
                acc *= 0.125;

                // Walk the inclusion threshold from specular-only down to
                // almost every pixel, so the fader widens the halo's reach
                // instead of dimming it.
                float luma = dot(acc, float3(0.2126, 0.7152, 0.0722));
                float threshold = lerp(0.95, 0.02, saturate(amount));
                float bright = smoothstep(threshold, threshold + 0.10, luma);

                float3 tint = float3(1.0, 0.60, 0.42);
                return acc * bright * 1.2 * lerp(tint, acc, 0.35);
            }

            float RgbHue(float3 c)
            {
                float mx = max(c.r, max(c.g, c.b));
                float mn = min(c.r, min(c.g, c.b));
                float d = mx - mn;

                if (d < 0.00001)
                    return 0.0;

                float h;
                if (mx == c.r)
                    h = (c.g - c.b) / d;
                else if (mx == c.g)
                    h = (c.b - c.r) / d + 2.0;
                else
                    h = (c.r - c.g) / d + 4.0;

                h /= 6.0;
                return h < 0.0 ? h + 1.0 : h;
            }

            float3 ApplyColorIsolation(float3 col, float hueSelect, float mixAmount)
            {
                if (hueSelect <= 0.0001)
                    return col;

                float strength = smoothstep(0.0, 0.04, hueSelect) * saturate(mixAmount);
                float targetHue = hueSelect;

                float hue = RgbHue(col);
                float dist = abs(frac(hue - targetHue + 0.5) - 0.5) * 2.0;

                // A wide band plus a chroma gate keeps the mask smooth, so
                // low-saturation pixels do not speckle the frame.
                float chroma = max(col.r, max(col.g, col.b)) - min(col.r, min(col.g, col.b));
                float luma = dot(col, float3(0.2126, 0.7152, 0.0722));
                float w = lerp(0.06, 0.55, saturate(_ColorIsolationWidth));
                float keep = 1.0 - smoothstep(w * 0.35, w, dist);
                keep *= smoothstep(0.10, 0.26, chroma);
                keep *= smoothstep(0.03, 0.14, luma);

                // Cut colours keep their full tonal range: a neutral grey of
                // the same luminance plus a gentle contrast curve. Shadows
                // stay black, highlights stay white, detail survives — no
                // lifted grey floor and no crush either.
                float shaped = luma * luma * (3.0 - 2.0 * luma);
                float3 mono = lerp(luma.xxx, shaped.xxx, 0.22);

                // Kept hue keeps its colour but gains a little punch.
                float3 vivid = saturate(lerp(luma.xxx, col, 1.3));

                return lerp(col, lerp(mono, vivid, keep), strength);
            }

            float3 ApplyTritone(float3 col, int mode)
            {
                if (mode <= 0)
                    return col;

                float luma = saturate(dot(col, float3(0.2126, 0.7152, 0.0722)));
                float m = saturate(_TriMidPoint);

                float3 graded;
                if (luma < m)
                {
                    float t = smoothstep(0.0, max(0.001, m), luma);
                    graded = lerp(_TriShadow.rgb, _TriMid.rgb, t);
                }
                else
                {
                    float t = smoothstep(m, 1.0, luma);
                    graded = lerp(_TriMid.rgb, _TriHigh.rgb, t);
                }

                graded *= 0.72 + 0.28 * luma;
                return graded;
            }

// Optional colour keying on top of real per-pixel alpha.
// _TransparencyKeyMode: 0 = source alpha only, 1 = YCbCr key against
// the picked colour. _TransparencyKeyTolerance carries the recalibrated
// Key strength (0..1).
//
// ExoPlayer/VideoPlayer frames live in sRGB RenderTextures. In a Linear
// project hardware sampling returns linear light, while the picked key
// colour is stored as sRGB UI values. Encode the sampled pixel back to
// sRGB before BT.709 YCbCr conversion so both sides compare in the same
// gamma encoding (luma preserved).
half3 SourceToSRGB(half3 c)
{
#ifdef UNITY_COLORSPACE_GAMMA
    return saturate(c);
#else
    half3 s = saturate(c);
    return max(half3(1.055, 1.055, 1.055) * pow(s, half3(0.41666667, 0.41666667, 0.41666667))
        - half3(0.055, 0.055, 0.055), half3(0.0, 0.0, 0.0));
#endif
}

// Branchless RGB -> HSV (H in 0..1, S in 0..1, V in 0..1).
half3 rgb2hsv(half3 c)
{
    half3 rc = saturate(c);
    half mx = max(rc.r, max(rc.g, rc.b));
    half mn = min(rc.r, min(rc.g, rc.b));
    half df = mx - mn;
    half h;
    if (df < 0.00001)
        h = 0.0;
    else
    {
        if (mx == rc.r) h = (rc.g - rc.b) / df;
        else if (mx == rc.g) h = (rc.b - rc.r) / df + 2.0f;
        else h = (rc.r - rc.g) / df + 4.0f;
        h /= 6.0f;
        h = h < 0.0 ? h + 1.0f : h;
    }
    half s = mx > 0.0 ? df / mx : 0.0;
    half v = mx;
    return half3(h, s, v);
}

// BT.709 full-range YCbCr. Y is weighted luma; Cb/Cr are chroma.
half3 RGBToYCbCr709(half3 c)
{
    half y = dot(c, half3(0.2126, 0.7152, 0.0722));
    return half3(y,
        (c.b - y) * 0.53890924,
        (c.r - y) * 0.63500000);
}

// HSV hue+saturation distance (value/brightness ignored). Hue wraps around
// the circle (0 and 1 are adjacent).
half ChromaKeyColorDiff(half3 srgb, half3 keyHSV)
{
    half3 pixelHSV = rgb2hsv(srgb);
    half hueDist = abs(pixelHSV.x - keyHSV.x);
    hueDist = min(hueDist, 1.0 - hueDist);
    half satDist = abs(pixelHSV.y - keyHSV.y);
    return hueDist + satDist * 0.5;
}

half ChromaKeyNeighbor(float2 uv, float2 offset, half3 keyHSV, half threshold, half radius)
{
    float3 raw = tex2D(_MainTex, uv + offset * radius * _MainTex_TexelSize.xy).rgb;
    half colorDiff = ChromaKeyColorDiff(SourceToSRGB((half3)raw), keyHSV);
    return colorDiff < threshold ? 1.0 : 0.0;
}

// 8-connected neighbourhood count of key-coloured neighbours. Diagonal taps
// are weighted lighter to avoid double-counting on straight borders.
// radius is measured in texels: 1 = the old pixel-scale behaviour, larger
// values detect "inside a large key-coloured area" instead of local noise.
// Returns 0..1.
half ChromaNeighborhood8(float2 uv, half3 keyHSV, half threshold, half radius)
{
    half total = 0.0;
    total += ChromaKeyNeighbor(uv, float2(-1.0,  0.0), keyHSV, threshold, radius);
    total += ChromaKeyNeighbor(uv, float2( 1.0,  0.0), keyHSV, threshold, radius);
    total += ChromaKeyNeighbor(uv, float2( 0.0, -1.0), keyHSV, threshold, radius);
    total += ChromaKeyNeighbor(uv, float2( 0.0,  1.0), keyHSV, threshold, radius);
    total += 0.7 * ChromaKeyNeighbor(uv, float2(-1.0, -1.0), keyHSV, threshold, radius);
    total += 0.7 * ChromaKeyNeighbor(uv, float2( 1.0, -1.0), keyHSV, threshold, radius);
    total += 0.7 * ChromaKeyNeighbor(uv, float2(-1.0,  1.0), keyHSV, threshold, radius);
    total += 0.7 * ChromaKeyNeighbor(uv, float2( 1.0,  1.0), keyHSV, threshold, radius);
    return total / 6.8;
}

// Packed alpha layout (SBS fisheye).
// The 40%-scale matte is split into two horizontal halves for the left eye
// (top/bottom centre of the frame) and four quadrants for the right eye
// (the four corners). The packer uses top-down image coordinates, while
// Unity texture UV has Y pointing up; convert Y at both ends of the mapping.
float2 PackedAlphaMaskUv(float2 eyeUv, float eye)
{
    float2 p = float2(saturate(eyeUv.x), saturate(1.0 - eyeUv.y));
    float2 q;

    if (eye < 0.5)
    {
        // Left eye: upper half -> bottom-centre, lower half -> top-centre.
        if (p.y < 0.5)
            q = float2(0.4 + 0.2 * p.x, 0.8 + 0.4 * p.y);
        else
            q = float2(0.4 + 0.2 * p.x, 0.4 * p.y - 0.2);
    }
    else
    {
        // Right eye: four quadrants -> four corners.
        float2 quad = float2(
            p.x < 0.5 ? p.x * 2.0 : (p.x - 0.5) * 2.0,
            p.y < 0.5 ? p.y * 2.0 : (p.y - 0.5) * 2.0);

        if (p.x < 0.5)
        {
            if (p.y < 0.5)
                q = float2(0.9 + 0.1 * quad.x, 0.8 + 0.2 * quad.y);
            else
                q = float2(0.9 + 0.1 * quad.x, 0.2 * quad.y);
        }
        else
        {
            if (p.y < 0.5)
                q = float2(0.1 * quad.x, 0.8 + 0.2 * quad.y);
            else
                q = float2(0.1 * quad.x, 0.2 * quad.y);
        }
    }

    return float2(q.x, 1.0 - q.y);
}

// Read the packed matte, never the colour at the visible pixel. This is what
// distinguishes alpha packing from a chroma key: the mask lives in the unused
// corners/centre strips of the SBS frame and is sampled at a different UV.
half EvaluatePackedMatte(float2 sourceUv, float2 eyeMin, float2 eyeMax, float eye)
{
    // The packed layout is defined for side-by-side fisheye video. Do not
    // apply it to mono/OU clips or to an ordinary colour-keyed video.
    if (_StereoLayout < 0.5 || _StereoLayout > 1.5 ||
        _SourceFisheye < 0.5 || _Is180 < 0.5)
        return 1.0;

    float2 eyeSize = max(eyeMax - eyeMin, float2(0.001, 0.001));
    float2 eyeUv = saturate((sourceUv - eyeMin) / eyeSize);
    float2 maskUv = PackedAlphaMaskUv(eyeUv, eye);
    half3 srgb = SourceToSRGB((half3)tex2D(_MainTex, maskUv).rgb);

    int channel = (int)(_PackedChannel + 0.5);
    half matte;
    if (channel == 1)
        matte = srgb.g;
    else if (channel == 2)
        matte = srgb.b;
    else if (channel == 3)
        matte = dot(srgb, half3(0.2126, 0.7152, 0.0722));
    else
        matte = srgb.r;

    if (_PackedInvert > 0.5)
        matte = 1.0 - matte;

    // Matte level is the black point: values below it are fully cut out.
    // Edge softness adds a transition band above that point.
    half level = clamp((half)_TransparencyKeyTolerance, (half)0.0, (half)0.98);
    half softness = clamp((half)_EdgeSoftness, (half)0.0, (half)1.0);
    half width = lerp((half)0.005, (half)0.5, softness);
    half high = min((half)1.0, level + width);
    return smoothstep(level, high, matte);
}

// Returns key opacity: 1 = keep pixel, 0 = cut out.
// Mode 1 = picked-colour keying via HSV distance (hue + saturation only,
// value/brightness ignored). _KeyHSV is precomputed on CPU from the
// picked key colour's RGB values.
// Mode 2 = alpha-packed matte channel (see EvaluatePackedMatte).
half EvaluateTransparencyKey(half3 rawSourceRgb, float2 uv, float2 eyeMin, float2 eyeMax, float eye)
{
    if (_TransparencyKeyMode > 1.5)
        return EvaluatePackedMatte(uv, eyeMin, eyeMax, eye);

    if (_TransparencyKeyMode < 0.5)
        return 1.0;   // source alpha only: no keying work

    half strength = clamp((half)_TransparencyKeyTolerance, (half)0.0, (half)1.0);
    if (strength <= 0.0001)
        return 1.0;

    half3 keyHSV = _KeyHSV;
    half colorDiff = ChromaKeyColorDiff(SourceToSRGB(rawSourceRgb), keyHSV);

    // Edge softness controls the width of the transition band:
    // 0% = crisp (~0.5% tolerance), 100% = wide (~70% tolerance).
    half edgeSoftness = clamp((half)_EdgeSoftness, (half)0.0, (half)1.0);
    half edgeWidth = lerp((half)0.005, strength * (half)0.7, edgeSoftness);
    edgeWidth = max(edgeWidth, (half)0.001);

    half mask = smoothstep(strength - edgeWidth, strength + edgeWidth, colorDiff);

    // Area priority: pixels surrounded by key colour (background) are cut
    // more aggressively, isolated pixels stay untouched.
    half areaPriority = clamp((half)_AreaPriority, (half)0.0, (half)1.0);
    if (areaPriority > 0.001)
    {
        // The search radius grows with the fader: at 0 the old single-texel
        // check, at 1 a bounded 8-tap window.
        half sampleRadius = lerp((half)2.0, (half)16.0, areaPriority);
        half neighborhood = ChromaNeighborhood8(uv, keyHSV,
            strength * (half)1.3 + (half)0.03, sampleRadius);
        // High connectivity raises the effective tolerance so key-coloured
        // neighbourhoods are cut more aggressively; isolated pixels keep the
        // base tolerance. Up to 4x at the top of the fader, which makes the
        // fader clearly visible instead of a barely noticeable nudge.
        half connectivity = neighborhood * areaPriority;
        half adjustedTolerance = min((half)1.0,
            strength * lerp((half)1.0, (half)4.0, connectivity));
        half areaMask = smoothstep(adjustedTolerance - edgeWidth,
                                   adjustedTolerance + edgeWidth,
                                   colorDiff);
        mask = min(mask, areaMask);
    }

    return mask;
}
// Per-eye source coordinates for an equidistant (180) fisheye frame.
// 'dir' is the sphere-space view direction; returns uv inside the eye
// rectangle, or black output pixels outside the fisheye disk.
float2 FisheyeSourceUv(float3 dir, float2 eyeMin, float2 eyeMax, float eyeSign, out bool outside)
{
    float3 d = normalize(dir);
    const float thetaMax = 1.5707963;   // 90 deg per eye = 180 deg field
    float theta = acos(clamp(d.z, -1.0, 1.0));

    outside = theta > thetaMax;

    if (outside)
        return float2(0.5, 0.5);

    float r = theta / thetaMax;
    float phi = atan2(d.y, d.x);
    float2 localUv = 0.5 + 0.5 * r * float2(cos(phi), sin(phi));

    // Focal zoom + IPD trim inside the per-eye disk. Pull-back (positive
    // _ViewDistance) widens the sampled FOV; rays outside the eye become
    // black/transparent instead of clamping to the source edge.
    float viewScale = _UvScale;
    if (abs(_ViewDistance) > 0.0001)
        viewScale *= 1.0 + _ViewDistance * 0.65;
    localUv = 0.5 + (localUv - 0.5) * viewScale;

    if (localUv.x < 0.0 || localUv.x > 1.0 || localUv.y < 0.0 || localUv.y > 1.0)
    {
        outside = true;
        return float2(0.5, 0.5);
    }

    localUv.x += eyeSign * _IpdShift;
    localUv = clamp(localUv, 0.0, 1.0);

    float2 uv = eyeMin + localUv * (eyeMax - eyeMin);
    return clamp(uv, eyeMin, eyeMax);
}


            // Final grade: rotate around the grey axis so luminance is kept
            // and neutral pixels stay neutral. 0 is a no-op.
            float3 ApplyGlobalHue(float3 col, float hue)
            {
                if (hue <= 0.0001)
                    return col;

                float angle = hue * 6.2831853;
                float c = cos(angle);
                float s = sin(angle);
                float3 axis = float3(0.57735027, 0.57735027, 0.57735027);
                return col * c + cross(axis, col) * s + axis * dot(axis, col) * (1.0 - c);
            }

fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float eye = 0.0;

                #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                eye = (float)unity_StereoEyeIndex;
                #endif

                float2 eyeMin = float2(0.001, 0.001);
                float2 eyeMax = float2(0.999, 0.999);

                bool overUnder = _StereoLayout > 1.5;
                bool sideBySide = _StereoLayout > 0.5 && !overUnder;

                if (overUnder)
                {
                    // Over/under: top half is the left eye, bottom is right.
                    eyeMin = float2(0.001, (1.0 - eye) * 0.5 + 0.001);
                    eyeMax = float2(0.999, (1.0 - eye) * 0.5 + 0.499);
                }
                else if (sideBySide)
                {
                    // Side-by-side: left half is the left eye.
                    eyeMin = float2(eye * 0.5 + 0.001, 0.001);
                    eyeMax = float2(eye * 0.5 + 0.499, 0.999);
                }

                float eyeSign = eye > 0.5 ? -1.0 : 1.0;

                float2 uv;
                bool dropPixel = false;

                if (_SourceFisheye > 0.5)
                {
                    // Source holds an equidistant fisheye disk per eye
                    // (180 fisheye) instead of equirectangular; remap the
                    // output direction into per-eye fisheye source UV.
                    uv = FisheyeSourceUv(i.dir, eyeMin, eyeMax, eyeSign, dropPixel);
                }
                else
                {
                    uv = i.uv;

                    if (overUnder)
                        uv.y = uv.y * 0.5 + (1.0 - eye) * 0.5;
                    else if (sideBySide)
                        uv.x = uv.x * 0.5 + eye * 0.5;

                    // Focal-length zoom and the IPD trim work inside the eye
                    // rectangle: the zoom centre is the middle of that eye, not
                    // the middle of the whole side-by-side frame, so a stereo
                    // clip can never bleed one eye into the other. View
                    // distance changes the sampled FOV for pull-back/forward.
                    float2 eyeCenter = (eyeMin + eyeMax) * 0.5;
                    float viewScale = _UvScale;
                    if (abs(_ViewDistance) > 0.0001)
                        viewScale *= 1.0 + _ViewDistance * 0.65;

                    uv = eyeCenter + (uv - eyeCenter) * viewScale;

                    if (abs(_ViewDistance) > 0.0001 &&
                        (uv.x < eyeMin.x || uv.x > eyeMax.x ||
                         uv.y < eyeMin.y || uv.y > eyeMax.y))
                    {
                        dropPixel = true;
                    }

                    uv = clamp(uv, eyeMin, eyeMax);
                    uv.x += eyeSign * _IpdShift;
                    uv = clamp(uv, eyeMin, eyeMax);
                }

                // Frame orientation + Kaleidoscope per eye. Both passthrough
                // at orientation=0 / amount=0.
                if (!dropPixel)
                {
                    float2 eyeSize = max(eyeMax - eyeMin, float2(0.001, 0.001));
                    float2 localUv = (uv - eyeMin) / eyeSize;
                    localUv = OrientUv(localUv, _FlipHorizontal, _FlipVertical, _Rotate90CW);
                    localUv = KaleidoscopeUv(localUv, _NeonGlow);
                    uv = eyeMin + localUv * eyeSize;
                    uv = clamp(uv, eyeMin, eyeMax);
                }

                // Auto-Convergence: shift uv.x by +/- the estimated
                // inter-eye offset, then clamp back into this eye's
                // rectangle.
                if (_AutoConvergenceShift != 0.0)
                {
                    uv.x += _AutoConvergenceShift * eyeSign;
                    uv = clamp(uv, eyeMin, eyeMax);
                }

                // Source per-pixel transparency + optional keying. dropPixel
                // pixels (e.g. outside the fisheye disk) and fully keyed
                // pixels are empty, so resolve them BEFORE the colour chain
                // and skip sharpening / isolation / tritone / night beam.
                float sourceAlpha = 1.0;

                if (_VideoTransparency > 0.5)
                {
                    if (dropPixel)
                        return fixed4(0.0, 0.0, 0.0, 0.0);

                    float4 srcSample = tex2D(_MainTex, uv);
                    float sourceHasAlpha = saturate(srcSample.a);
                    half keyAlpha = EvaluateTransparencyKey((half3)srcSample.rgb, uv, eyeMin, eyeMax, eye);
                    sourceAlpha = sourceHasAlpha * (float)keyAlpha;

                    if (sourceAlpha <= 0.01)
                        return fixed4(0.0, 0.0, 0.0, 0.0);
                }

                float3 col = dropPixel ? float3(0.0, 0.0, 0.0) : SampleSharp(uv);

                // Same cheap picture controls as the flat screen. Keeping them
                // here means a VR clip gets the same sharpening and colour as a
                // normal one without a second UI.
                float luma = dot(col, float3(0.2126, 0.7152, 0.0722));
                col = lerp(luma.xxx, col, _Saturation);
                col = (col - 0.5) * _Contrast + 0.5;
                col = pow(max(col, 0.0), 1.0 / max(0.05, _Gamma));

                if (!dropPixel)
                {
                    col = ApplyColorIsolation(col, _ColorIsolationHue, _ColorIsolationMix);
                    col = ApplyTritone(col, (int)_TritoneMode);
                }

                // FILTERS grade follows the Visuals filters.
                col = NightLook(col, uv, i.world);

                if (_Deband > 0.0001)
                {
                    float noise = frac(sin(dot(i.pos.xy, float2(12.9898, 78.233))) * 43758.5453);
                    col += (noise - 0.5) * _Deband;
                }

                // Light despill on semi-transparent key edges: pull the
                // boundary colour toward its own luminance to suppress
                // key-coloured fringes. Opaque pixels stay untouched.
                if (_VideoTransparency > 0.5 && _TransparencyKeyMode > 0.5 && _TransparencyKeyMode < 1.5 && sourceAlpha < 0.999)
                {
                    half lumaD = dot((half3)col, half3(0.2126, 0.7152, 0.0722));
                    half despill = (1.0 - (half)sourceAlpha) * (half)0.45;
                    col = (float3)lerp((half3)col, half3(lumaD, lumaD, lumaD), despill);
                }

                // NaN from any stage would saturate to white and flash as a
                // single-pixel dot; NaN never equals itself, so this keeps it
                // black instead.
                col = (col == col) ? col : float3(0.0, 0.0, 0.0);

                // Last operation in the chain: after every other filter.
                col = saturate(ApplyGlobalHue(saturate(col), _GlobalHue));

                return fixed4(col, sourceAlpha);
            }
            ENDCG
        }
    }

    Fallback Off
}
