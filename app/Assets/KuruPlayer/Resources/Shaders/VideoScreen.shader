Shader "KuruPlayer/VideoScreen"
{
    Properties
    {
        _MainTex ("Video", 2D) = "black" {}
        _VideoTransparency ("Video Transparency", Float) = 0
        _TransparencyKeyMode ("Transparency Key Mode", Float) = 0
        _TransparencyKeyColor ("Transparency Key Color", Color) = (0.5,0.5,0.5,1)
        _TransparencyKeyTolerance ("Transparency Key Strength", Range(0,1)) = 0.12
        _EdgeSoftness ("Edge Softness", Range(0,1)) = 0.3
        _AreaPriority ("Area Priority", Range(0,1)) = 0
        _PackedChannel ("Alpha Packed Channel", Float) = 0
        _PackedInvert ("Alpha Packed Invert", Float) = 0
        // 0 = not packed SBS 180 fisheye, 1 = packed SBS 180 fisheye,
        // 2 = over/under (packed alpha is SBS fisheye only).
        _PackedStereoLayout ("Packed Stereo Layout", Float) = 0
        // Flat cinema screen stereo: 0 = mono, 1 = side-by-side, 2 = top/bottom.
        _StereoLayout ("Flat Stereo Layout", Float) = 0
        _DepthTex ("Depth", 2D) = "gray" {}
        _DepthTexPrev ("Depth Prev", 2D) = "gray" {}
        _DepthBlend ("Depth Blend", Float) = 1
        _DepthEnabled ("Depth Enabled", Float) = 0
        _DepthScale ("Depth Scale", Float) = 0.18
        _DepthCenter ("Depth Center", Float) = 0.5
        _DepthContrast ("Depth Contrast", Float) = 1
        // Depth cutout: 1 = cut pixels by depth into transparent alpha.
        _DepthCutEnabled ("Depth Cut Enabled", Float) = 0
        _DepthCutFar ("Depth Cut Far To Near", Range(0, 1)) = 0
        _DepthCutNear ("Depth Cut Near To Far", Range(0, 1)) = 0
        _DepthCutNoise ("Depth Cut Noise Filter", Range(0, 1)) = 0
        // 1 = Meta-style: skip 3D geometry displacement, use only per-eye backward-warp stereo.
        _StereoWarp ("Stereo Warp", Float) = 0
        _Parallax ("Parallax", Float) = 0.035
        _Convergence ("Convergence", Float) = 0.5
        _AutoConvergenceShift ("Auto Convergence Shift", Float) = 0
        // Per-eye IPD trim for native stereo (flat SBS/OU, MVC 3D Blu-ray):
        // same sign and scale as VrVideo.shader; 0 at 64 mm.
        _IpdShift ("IPD Shift", Float) = 0
        _Overscan ("Overscan", Float) = 0.99
        _OcclusionAware ("Occlusion Aware", Float) = 1
        _DepthUvScale ("Depth UV Scale", Vector) = (1, 1, 0, 0)
        _DepthUvOffset ("Depth UV Offset", Vector) = (0, 0, 0, 0)
        _DepthZoom ("Depth Zoom", Float) = 1
        _DepthShift ("Depth Shift", Vector) = (0, 0, 0, 0)
        _Brightness ("Brightness", Range(0, 2)) = 1
        _EdgeFade ("Edge Fade", Float) = 0
        _EdgeFadeWidth ("Edge Fade Width", Range(0.001, 0.5)) = 0.12
        _VideoAspect ("Video Aspect", Float) = 1.7777778
        _MonoTex ("Mono Texture", Float) = 0
        // xy = source-space offset, zw = source-space size of the visible
        // picture after black-bar removal.
        _CropRect ("Crop Rect", Vector) = (0, 0, 1, 1)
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
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
        }

        Cull Off
        ZWrite Off
        ZTest LEqual
        // Straight-alpha colour over the destination, but accumulate coverage
        // into destination alpha (One OneMinusSrcAlpha). With passthrough the
        // eye buffer starts at alpha 0, so semi-transparent matte/key edges
        // keep their real coverage instead of alpha squared.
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
            float _VideoTransparency;
            float _TransparencyKeyMode;
            float4 _TransparencyKeyColor;
            float _TransparencyKeyTolerance;
            float _EdgeSoftness;
            float _AreaPriority;
            float _PackedChannel;
            float _PackedInvert;
            float _PackedStereoLayout;
            float _StereoLayout;
            float3 _KeyHSV;
            sampler2D _DepthTex;
            sampler2D _DepthTexPrev;
            float _DepthBlend;
            float _DepthEnabled;
            float _DepthScale;
            float _DepthCenter;
        float _DepthContrast = 1.0;
            float _DepthCutEnabled;
            float _DepthCutFar;
            float _DepthCutNear;
            float _DepthCutNoise;
            float4 _DepthTex_TexelSize;
        float _StereoWarp = 0.0;
            float _Parallax;
            float _Convergence;
            float _AutoConvergenceShift;
            float _IpdShift;
            float _Overscan;
            float _OcclusionAware;
            float4 _DepthUvScale;
            float4 _DepthUvOffset;
            float _DepthZoom;
            float2 _DepthShift;
            float _Brightness;
            // Debug: the depth map lives in an R8 target, so sampling it as
            // colour would show nothing but the red channel. Broadcast it.
            float _MonoTex;
            float _EdgeFade;
            float _EdgeFadeWidth;
            float _VideoAspect;
            float4 _CropRect;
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

            /// <summary>Cropped-frame UV -> original source UV.</summary>
            float2 CropUv(float2 uv)
            {
                return uv * _CropRect.zw + _CropRect.xy;
            }

            // Optional colour keying on top of real per-pixel alpha.
            // _TransparencyKeyMode: 0 = source alpha only, 1 = YCbCr key
            // against the picked colour. _TransparencyKeyTolerance carries
            // the recalibrated Key strength (0..1); its source-alpha role
            // stays a mode switch, not a tolerance.
            //
            // ExoPlayer/VideoPlayer frames live in sRGB RenderTextures. In a
            // Linear project hardware sampling returns linear light, while
            // the picked key colour is stored as sRGB UI values. Encode the
            // sampled pixel back to sRGB before BT.709 YCbCr conversion so
            // both sides compare in the same gamma encoding (luma preserved).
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

            // HSV distance with chroma protection and grey-key handling.
            // - If the key is achromatic (S < 0.15), hue is unstable; match
            //   on saturation + a small value term only.
            // - If the pixel is chromatic (S > 0.2), it is protected from
            //   being keyed out: its effective distance is increased so
            //   Area priority cannot cut it. Keeps dark hair, skin and
            //   clothes intact when keying a grey background.
            // - A small value-diff weight separates dark hair (V~0.2) from
            //   a mid-grey background (V~0.5).
            half ChromaKeyColorDiffProtected(half3 srgb, half3 keyHSV)
            {
                half3 pixelHSV = rgb2hsv(srgb);
                half keySat = keyHSV.y;
                half pixSat = pixelHSV.y;
                half pixVal = pixelHSV.z;
                half keyVal = keyHSV.z;

                // --- Case 1: grey / achromatic key (S < 0.15) -----------
                // Hue is noise for near-grey colours; ignore it. Match on
                // saturation closeness plus a small value term so dark hair
                // (low V) is not confused with mid-grey background.
                if (keySat < (half)0.15)
                {
                    half satDiff = abs(pixSat - keySat);
                    half valDiff = abs(pixVal - keyVal) * (half)0.25;
                    // Chroma protection: a pixel with noticeable saturation
                    // is clearly not the grey key; push it away.
                    half chromaProtection = smoothstep((half)0.15, (half)0.35, pixSat) * (half)0.35;
                    return satDiff + valDiff + chromaProtection;
                }

                // --- Case 2: chromatic key -------------------------------
                half hueDiff = abs(pixelHSV.x - keyHSV.x);
                hueDiff = min(hueDiff, (half)1.0 - hueDiff);
                half satDiff = abs(pixSat - keySat);
                half colorDiff = hueDiff + satDiff * (half)0.5;

                // Chroma protection: pixels with noticeable saturation are
                // protected from being keyed out, especially under Area
                // priority. Dark brown hair (S~0.3) gets +0.25, vivid
                // colours get +0.4.
                half chromaProtection = smoothstep((half)0.20, (half)0.45, pixSat) * (half)0.40;
                return colorDiff + chromaProtection;
            }

            half ChromaKeyNeighbor(float2 uv, float2 offset, half3 keyHSV, half threshold, half radius)
            {
                float3 raw = tex2D(_MainTex, uv + offset * radius * _MainTex_TexelSize.xy).rgb;
                // Use the same protected distance so the neighbourhood
                // detector agrees with the main keying decision.
                half colorDiff = ChromaKeyColorDiffProtected(SourceToSRGB((half3)raw), keyHSV);
                return colorDiff < threshold ? 1.0 : 0.0;
            }

            // 8-connected neighbourhood count of key-coloured neighbours.
            // Diagonal taps are weighted lighter to avoid double-counting on
            // straight borders. radius is measured in texels: 1 = the old
            // pixel-scale behaviour, larger values detect "inside a large
            // key-coloured area" instead of local pixel noise. Returns 0..1.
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
            // The 40%-scale matte is split into two horizontal halves for the
            // left eye (top/bottom centre) and four quadrants for the right
            // eye (the four corners). Packer coordinates are top-down; Unity
            // texture UV has Y pointing up, so convert Y at both ends.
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

            // Sample the packed matte at its own UV, never the colour at the
            // visible pixel. This is a matte unpack, not a chroma key.
            half EvaluatePackedMatte(float2 sourceUv, float2 eyeMin, float2 eyeMax, float eye)
            {
                // The packed layout is defined for side-by-side fisheye video.
                if (_PackedStereoLayout < 0.5 || _PackedStereoLayout > 1.5)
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

                // Matte level is the black point: values below it are fully
                // cut out. Edge softness adds a band above that point.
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
                half colorDiff = ChromaKeyColorDiffProtected(SourceToSRGB(rawSourceRgb), keyHSV);

                // Edge softness controls the width of the transition band:
                // 0% = crisp (~0.5% tolerance), 100% = wide (~70% tolerance).
                half edgeSoftness = clamp((half)_EdgeSoftness, (half)0.0, (half)1.0);
                half edgeWidth = lerp((half)0.005, strength * (half)0.7, edgeSoftness);
                edgeWidth = max(edgeWidth, (half)0.001);

                // Quintic smoothstep: a more gradual transition inside the
                // same transition band, without widening it. The wider
                // colour-difference span per step holds the edge from
                // growing while the falloff stays gentle.
                half t = saturate((colorDiff - (strength - edgeWidth)) / (2.0 * edgeWidth));
                half mask = t * t * t * (t * (t * 6.0 - 15.0) + 10.0);

                // Area priority: pixels surrounded by key colour (background)
                // are cut more aggressively, isolated pixels stay untouched.
                half areaPriority = clamp((half)_AreaPriority, (half)0.0, (half)1.0);
                if (areaPriority > 0.001)
                {
                    // The search radius grows with the fader: at 0 the old
                    // single-texel check, at 1 a bounded 8-tap window.
                    half sampleRadius = lerp((half)2.0, (half)16.0, areaPriority);
                    half neighborhood = ChromaNeighborhood8(uv, keyHSV,
                        strength * (half)1.3 + (half)0.03, sampleRadius);
                    // High connectivity raises the effective tolerance so
                    // key-coloured neighbourhoods are cut more aggressively;
                    // isolated pixels keep the base tolerance. Up to 8x at
                    // the top of the fader, which makes the fader clearly
                    // visible instead of a barely noticeable nudge.
                    half connectivity = neighborhood * areaPriority;
                    half adjustedTolerance = min((half)1.0,
                        strength * lerp((half)1.0, (half)8.0, connectivity));
                    half areaMask = smoothstep(adjustedTolerance - edgeWidth,
                                               adjustedTolerance + edgeWidth,
                                               colorDiff);
                    mask = min(mask, areaMask);
                }

                return mask;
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

            // Kaleidoscope UV folding. amount=0 passthrough; amount=1 max mirrored slices.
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

            float3 SampleVideo(float2 uv)
            {
                float4 s = tex2D(_MainTex, uv);

                if (_MonoTex > 0.5)
                    return s.rrr;

                float3 c = s.rgb;

                // Five-tap unsharp mask. The taps are clamped to the visible
                // rectangle so a cropped edge never pulls in black bars.
                if (_Sharpness > 0.001)
                {
                    float2 t = _MainTex_TexelSize.xy;
                    float2 lo = _CropRect.xy;
                    float2 hi = _CropRect.xy + _CropRect.zw;

                    float3 n = tex2D(_MainTex, clamp(uv + float2(t.x, 0), lo, hi)).rgb;
                    float3 p = tex2D(_MainTex, clamp(uv - float2(t.x, 0), lo, hi)).rgb;
                    float3 e = tex2D(_MainTex, clamp(uv + float2(0, t.y), lo, hi)).rgb;
                    float3 w = tex2D(_MainTex, clamp(uv - float2(0, t.y), lo, hi)).rgb;
                    float3 blur = (n + p + e + w) * 0.25;
                    float3 sharper = c + (c - blur) * _Sharpness;

                    // Anti-ringing: an unsharp mask may not invent a value
                    // brighter or darker than the five taps it came from.
                    // Compressed edges used to overshoot past white and show
                    // up as single-pixel "stars" that flashed for a frame.
                    float3 mn = min(c, min(min(n, p), min(e, w)));
                    float3 mx = max(c, max(max(n, p), max(e, w)));
                    c = clamp(sharper, mn, mx);
                }

                return c;
            }

            // ---- Visual post effects (single pass, cheap per-pixel maths) ----

            // Halation / bloom: a soft halo gathered from bright source pixels
            // around the current texel. The fader selects how many luminance
            // levels join the halo (highlights only at 0, most of the frame at
            // 1); the halo strength itself stays at maximum.
            float3 HalationHalo(float2 uv, float amount)
            {
                float2 lo = _CropRect.xy;
                float2 hi = _CropRect.xy + _CropRect.zw;
                float2 t = _MainTex_TexelSize.xy * 14.0;

                float3 acc = 0.0;
                acc += tex2D(_MainTex, clamp(uv + float2( t.x,  0.0), lo, hi)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2(-t.x,  0.0), lo, hi)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2( 0.0,  t.y), lo, hi)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2( 0.0, -t.y), lo, hi)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2( t.x,  t.y), lo, hi)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2(-t.x,  t.y), lo, hi)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2( t.x, -t.y), lo, hi)).rgb;
                acc += tex2D(_MainTex, clamp(uv + float2(-t.x, -t.y), lo, hi)).rgb;
                acc *= 0.125;

                // Walk the inclusion threshold from specular-only down to
                // almost every pixel, so the fader widens the halo's reach
                // instead of dimming it.
                float luma = dot(acc, float3(0.2126, 0.7152, 0.0722));
                float threshold = lerp(0.95, 0.02, saturate(amount));
                float bright = smoothstep(threshold, threshold + 0.10, luma);

                // Warm film-halation tint; a touch of the source colour keeps
                // coloured highlights glowing in their own hue.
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

            // Сolor Isolation: keep one hue band in full colour and cut everything
            // else to a neutral monochrome. hueSelect == 0 disables it, so
            // the fader doubles as the on/off control.
            float3 ApplyColorIsolation(float3 col, float hueSelect, float mixAmount)
            {
                if (hueSelect <= 0.0001)
                    return col;

                float strength = smoothstep(0.0, 0.04, hueSelect) * saturate(mixAmount);
                float targetHue = hueSelect;

                float hue = RgbHue(col);
                float dist = abs(frac(hue - targetHue + 0.5) - 0.5) * 2.0;

                float chroma = max(col.r, max(col.g, col.b)) - min(col.r, min(col.g, col.b));
                float luma = dot(col, float3(0.2126, 0.7152, 0.0722));
                float w = lerp(0.06, 0.55, saturate(_ColorIsolationWidth));
                float keep = 1.0 - smoothstep(w * 0.35, w, dist);

                // Chroma gate relaxes with width so muted/deep tones join the
                // kept band: at width=0 it is strict (chroma>0.26); at
                // width=1 it opens fully (chroma>0.02), letting desaturated
                // shades through.
                float chromaThreshold = lerp(0.26, 0.02, saturate(_ColorIsolationWidth));
                float chromaGate = smoothstep(0.02, chromaThreshold, chroma);
                keep *= chromaGate;

                // Luma gate, same idea — deep shadows are included when the
                // width is high. At width=0 shadows below 0.14 are cut; at
                // width=1 anything above 0.01 survives, so dark burgundy /
                // navy / forest green stay in the band.
                float lumaThreshold = lerp(0.14, 0.01, saturate(_ColorIsolationWidth));
                float lumaGate = smoothstep(0.01, lumaThreshold, luma);
                keep *= lumaGate;

                // Cut colours keep their full tonal range: a neutral grey of
                // the same luminance plus a gentle contrast curve. Shadows
                // stay black, highlights stay white, detail survives — no
                // lifted grey floor and no crush either.
                float shaped = luma * luma * (3.0 - 2.0 * luma);
                float3 mono = lerp(luma.xxx, shaped.xxx, 0.22);

                // Kept hue keeps its colour but gains a little punch; boost
                // more aggressively when width is high so the muted pixels
                // that now pass the gate still read as the kept hue instead
                // of washing out to grey.
                float vividBoost = lerp(1.3, 1.8, saturate(_ColorIsolationWidth));
                float3 vivid = saturate(lerp(luma.xxx, col, vividBoost));

                return lerp(col, lerp(mono, vivid, keep), strength);
            }

            // Tritone: map luminance onto three brand colours. Mid-point is
            // exposed as a uniform so each preset can move where the middle
            // tone sits (warm faces for the peach preset).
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

                // Keep a little of the original light/dark structure so the
                // grade does not flatten faces into flat colour bands.
                graded *= 0.72 + 0.28 * luma;
                return graded;
            }

            // Depth map UV: cropped frame -> source UV -> depth texture UV.
            float2 DepthUv(float2 uv)
            {
                return CropUv(uv) * _DepthUvScale.xy + _DepthUvOffset.xy;
            }

            // Depth cutout mask: 1 = keep the pixel, 0 = cut it away.
            // The map is 0 = far, 1 = near. _DepthCutFar removes low values
            // first (far -> near); _DepthCutNear removes high values first
            // (near -> far). _DepthCutNoise blends the decision depth with a
            // 3x3 smoothed copy and widens the feather band, which removes
            // speckled holes and shimmer on noisy depth maps. sample at the
            // canvas UV (same mapping as the vertex warp) so the cut follows
            // the displaced mesh.
            half DepthCutMask(float2 canvasUv)
            {
                float noise = saturate(_DepthCutNoise);
                float2 base = (canvasUv - 0.5) * _DepthZoom + 0.5 - _DepthShift;
                float2 duv = DepthUv(base);
                float mixBlend = saturate(_DepthBlend);
                float rawDepth;

                if (noise > 0.001)
                {
                    float2 t = _DepthTex_TexelSize.xy;
                    float sum = 0.0;
                    float wsum = 0.0;
                    [unroll] for (int y = -1; y <= 1; y++)
                    {
                        [unroll] for (int x = -1; x <= 1; x++)
                        {
                            float w = (x == 0 ? 2.0 : 1.0) * (y == 0 ? 2.0 : 1.0);
                            float2 offset = float2((float)x, (float)y) * t;
                            float2 su = saturate(duv + offset);
                            float dn = tex2D(_DepthTex, su).r;
                            float dp = tex2D(_DepthTexPrev, su).r;
                            sum += lerp(dp, dn, mixBlend) * w;
                            wsum += w;
                        }
                    }

                    float2 centerUv = saturate(duv);
                    float center = lerp(tex2D(_DepthTexPrev, centerUv).r,
                        tex2D(_DepthTex, centerUv).r, mixBlend);
                    rawDepth = lerp(center, sum / wsum, noise);
                }
                else
                {
                    float2 centerUv = saturate(duv);
                    rawDepth = lerp(tex2D(_DepthTexPrev, centerUv).r,
                        tex2D(_DepthTex, centerUv).r, mixBlend);
                }

                // Same contrast restoration as the vertex displacement.
                float d = saturate(_DepthCenter + (rawDepth - _DepthCenter) * _DepthContrast);

                // Fader 0 must cut nothing and fader 1 must cut everything;
                // shifting the thresholds by the feather band keeps both ends
                // exact while the transition stays smooth.
                float soft = lerp(0.002, 0.08, noise);
                float farEdge = _DepthCutFar * (1.0 + 2.0 * soft) - soft;
                float nearEdge = 1.0 - _DepthCutNear * (1.0 + 2.0 * soft) + soft;
                float keepFar = smoothstep(farEdge - soft, farEdge + soft, d);
                float keepNear = 1.0 - smoothstep(nearEdge - soft, nearEdge + soft, d);
                return (half)(keepFar * keepNear);
            }

            // Night filter: darken, cool grade, head-attached flashlight and
            // one optional look. Edge detection reads the source texture, so
            // Neon also outlines objects that sit in shadow.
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

            // Sharpens the depth falloff so near objects clearly separate from
            // far ones inside the flashlight cone.
            float lookupDepthCurve(float x)
            {
                x = saturate(x);
                return x * x * (3.0 - 2.0 * x);
            }

            // Night filter: darken, cool grade, depth-aware flashlight and
            // combinable styles. Edge detection reads source pixels, including
            // shadowed areas; output styles are blended instead of choosing one.
            float3 NightLook(float3 col, float2 uv, float3 world)
            {
                if (_NightOn < 0.5)
                    return col;

                // Outside the cone: ambient falloff. The cone itself (and the
                // depth lookup) is skipped entirely when the Flashlight switch
                // is off so Neon / IR / HDR run without its cost.
                float falloff = 1.0 - _NightDarken;
                float light = falloff;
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

                    // Depth-map flashlight: uv is the cropped source UV, so it maps
                    // straight into the depth texture. 1 = near, 0 = far. The
                    // attenuation is deliberately steep: only close geometry gets
                    // the bright cone, far geometry falls almost back into shadow.
                    float depthAtten = 1.0;
                    if (_NightUseDepth > 0.5)
                    {
                        float2 duv = saturate(uv * _DepthUvScale.xy + _DepthUvOffset.xy);
                        float rawNear = lerp(tex2D(_DepthTexPrev, duv).r,
                            tex2D(_DepthTex, duv).r, saturate(_DepthBlend));
                        float nearDepth = saturate(_DepthCenter + (rawNear - _DepthCenter) * _DepthContrast);
                        depthAtten = smoothstep(0.28, 0.84, nearDepth);
                        depthAtten = lookupDepthCurve(depthAtten);
                    }

                    // Outside the cone: ambient falloff. Inside: near surfaces get
                    // a strong lit boost, far surfaces barely pick up the beam.
                    float beamDepth = beam * lerp(0.04, 1.0, depthAtten);
                    float lit = lerp(falloff, 1.32, depthAtten);
                    light = lerp(falloff, lit, beamDepth);
                    // Soft outer spill, also depth-limited so fog/distance reads.
                    float spill = (1.0 - smoothstep(0.0, radius * 1.75, ang)) * 0.08 * depthAtten;
                    light += spill * (1.0 - falloff);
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
                float depth : TEXCOORD1;
                float3 world : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                float d = 0.5;
                float4 local = v.vertex;

                if (_DepthEnabled > 0.5)
                {
                    // Both maps describe frames from the past: the newest one
                    // is already ~85 ms old when it lands. Carry both along
                    // with the measured picture motion so their silhouettes
                    // line up with the frame on screen instead of leaving an
                    // old relief pasted over newly moved content.
                    float2 duvNew = (v.uv - 0.5) * _DepthZoom + 0.5 - _DepthShift;
                    float dNew = tex2Dlod(_DepthTex, float4(DepthUv(duvNew), 0, 0)).r;

                    float2 duvPrev = (v.uv - 0.5) * _DepthZoom + 0.5 - _DepthShift;
                    float dOld = tex2Dlod(_DepthTexPrev, float4(DepthUv(duvPrev), 0, 0)).r;

                    d = lerp(dOld, dNew, saturate(_DepthBlend));

                    // Optional contrast restoration around the centre: temporal
                    // smoothing softens local relief; this gives it back
                    // without touching spacing or motion.
                    d = saturate(_DepthCenter + (d - _DepthCenter) * _DepthContrast);

                    // Displace all the way to the border. The old flat 1.5%
                    // band was invisible with edge fade on, but with fade off
                    // it showed as a raised bevel around the whole picture.
                    // Local -Z points at the viewer, so near pixels move out.
                    // Pure backward-warp mode keeps the screen flat; per-eye
                    // stereo comes from _Parallax UV shifts in frag().
                    if (_StereoWarp < 0.5)
                        local.z -= (d - _DepthCenter) * _DepthScale;
                }

                o.pos = UnityObjectToClipPos(local);
                o.uv = v.uv;
                o.depth = d;
                o.world = mul(unity_ObjectToWorld, local).xyz;
                return o;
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

                float2 uv = i.uv;

                // Stereo eye 0 = left, 1 = right. Used by the flat stereo
                // layout split and the packed-alpha matte bounds.
                float stereoEye = 0.0;
                #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                stereoEye = (unity_StereoEyeIndex == 0) ? 0.0 : 1.0;
                #endif

                // Flat-screen stereo (flat SBS/OU, MVC / MV-HEVC packed SBS):
                // keep uv in per-eye local space through orientation,
                // kaleidoscope and crop, then select the eye half at sampling.
                // IPD trim for native stereo: the depth-converted path scales
                // its parallax below, while stereo has no depth map. Ipd > 64
                // pulls the left eye's sample right and the right eye's left.
                if (_StereoLayout > 0.5 && abs(_IpdShift) > 0.000001)
                {
                    float eyeSign = stereoEye > 0.5 ? -1.0 : 1.0;
                    float localShift = _StereoLayout < 1.5 ? _IpdShift * 2.0 : _IpdShift;
                    uv.x = clamp(uv.x + eyeSign * localShift, 0.001, 0.999);
                }

                if (_DepthEnabled > 0.5)
                {
                    // Left eye (index 0) sees near content to the right of the
                    // screen-plane position, the right eye mirrors it. Sampling
                    // a texture further left shifts its content right on screen,
                    // so the sign must be negative: with a positive sign the UV
                    // parallax fights the geometric one from the vertex warp and
                    // the brain reads the result as flat or inside-out.
                    float eye = 0.0;
                    #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
                    eye = (unity_StereoEyeIndex == 0) ? 1.0 : -1.0;
                    #endif

                    // Convergence is the depth that stays on the screen plane.
                    // It keeps near objects from being pushed off the edge
                    // and lets the zero
                    // parallax plane sit at the subject instead of at 0.5.
                    float shift = (i.depth - _Convergence) * _Parallax * eye;

                    // Overscan samples slightly inside the frame before the
                    // per-eye shift. Without it the two eyes clamp against the
                    // texture border and produce the bright edge smear that
                    // deep conversions are prone to.
                    float2 baseUv = (i.uv - 0.5) * _Overscan + 0.5;
                    float2 shifted = baseUv - float2(shift, 0.0);

                    if (_OcclusionAware > 0.5)
                    {
                        // If the shifted sample is clearly NEARER than the
                        // pixel being drawn, foreground from a neighbouring
                        // pixel has been pulled over a background one. Ease the
                        // shift back instead of smearing that edge.
                        float dHere = tex2D(_DepthTex, DepthUv(i.uv)).r;
                        float dThere = tex2D(_DepthTex, DepthUv(saturate(shifted))).r;
                        if (dThere > dHere + 0.18f)
                        {
                            shift *= 0.25f;
                            shifted = baseUv - float2(shift, 0.0);
                        }
                    }

                    uv.x = clamp(shifted.x, 0.002, 0.998);
                    uv.y = clamp(shifted.y, 0.002, 0.998);
                }

                // Auto-Convergence: apply the measured inter-eye shift
                // as a uv.x offset, clamped to the frame.
                if (_AutoConvergenceShift != 0.0)
                {
                    uv.x = clamp(uv.x + _AutoConvergenceShift, 0.002, 0.998);
                }

                // Frame orientation first; Kaleidoscope remaps source UV.
                // The mesh carries the canvas turn (Rebuild swaps width/height
                // for a 9:16 frame); the UV quarter-turn rotates the picture
                // inside that frame, so _Rotate90CW stays in the chain here.
                // Flip still applies.
                uv = OrientUv(uv, _FlipHorizontal, _FlipVertical, _Rotate90CW);
                uv = KaleidoscopeUv(uv, _NeonGlow);
                float2 srcUv = CropUv(uv);
                // Pick the eye half in the packed source texture after crop.
                // Kept in sync with the _StereoLayout comments at the top:
                // SBS eye 0 = left half; OU eye 0 = upper half (bottom-up UV).
                if (_StereoLayout > 0.5)
                {
                    if (_StereoLayout < 1.5)
                        srcUv.x = srcUv.x * 0.5 + stereoEye * 0.5;
                    else
                        srcUv.y = srcUv.y * 0.5 + (1.0 - stereoEye) * 0.5;
                }

                // Packed alpha is stored per eye in an SBS source frame. The
                // flat screen is normally hidden for VR clips, but keeping the
                // mapping here makes a flat SBS preview use the same matte.
                float packedEye = stereoEye;
                float2 packedEyeMin = float2(0.001, 0.001);
                float2 packedEyeMax = float2(0.499, 0.999);
                if (_StereoLayout > 1.5)
                {
                    // Top/bottom: left eye (0) is the upper half in bottom-up UV.
                    float topOffset = (1.0 - packedEye) * 0.5;
                    packedEyeMin.y += topOffset;
                    packedEyeMax.y += topOffset;
                }
                else if (_StereoLayout > 0.5)
                {
                    // Side-by-side: left eye (0) is the left half.
                    float sideOffset = packedEye * 0.5;
                    packedEyeMin.x += sideOffset;
                    packedEyeMax.x += sideOffset;
                }
                else
                {
                    // No stereo split configured: infer the half from the UV.
                    packedEye = srcUv.x < 0.5 ? 0.0 : 1.0;
                    packedEyeMin.x = packedEye * 0.5 + 0.001;
                    packedEyeMax.x = packedEye * 0.5 + 0.499;
                }

                // Source transparency + optional keying is resolved first: a
                // fully transparent pixel can leave before the colour chain
                // (sharpening, isolation, tritone, night beam, halo).
                float alpha = 1.0;
                if (_VideoTransparency > 0.5)
                {
                    float4 srcSample = tex2D(_MainTex, srcUv);
                    float sourceAlpha = saturate(srcSample.a);
                    half keyAlpha = EvaluateTransparencyKey((half3)srcSample.rgb, srcUv, packedEyeMin, packedEyeMax, packedEye);
                    alpha = sourceAlpha * (float)keyAlpha;

                    if (alpha <= 0.01)
                        return fixed4(0.0, 0.0, 0.0, 0.0);
                }

                // Depth cutout works independently of the alpha-packed/keying
                // switch: cut pixels become transparent so the room (with
                // passthrough on) or the ambient backdrop shows through.
                if (_DepthCutEnabled > 0.5)
                {
                    alpha *= (float)DepthCutMask(i.uv);
                    if (alpha <= 0.01)
                        return fixed4(0.0, 0.0, 0.0, 0.0);
                }

                float3 col = SampleVideo(srcUv);

                // Picture controls applied after sampling so they also affect
                // a static 2D source. Kept to the cheap operations the user
                // asked for: saturation, contrast, gamma and a light dither.
                float luma = dot(col, float3(0.2126, 0.7152, 0.0722));
                col = lerp(luma.xxx, col, _Saturation);
                col = (col - 0.5) * _Contrast + 0.5;
                col = pow(max(col, 0.0), 1.0 / max(0.05, _Gamma));

                // Visuals filters run first; the FILTERS grade follows so
                // its darkening and tint act on the isolated colour look.
                col = ApplyColorIsolation(col, _ColorIsolationHue, _ColorIsolationMix);
                col = ApplyTritone(col, (int)_TritoneMode);
                col = NightLook(col, CropUv(uv), i.world);


                if (_Deband > 0.0001)
                {
                    float noise = frac(sin(dot(i.pos.xy, float2(12.9898, 78.233))) * 43758.5453);
                    col += (noise - 0.5) * _Deband;
                }

                // A non-finite value from any stage would saturate to white
                // (or black) and flash as a single-pixel dot. NaN never equals
                // itself, so this cheap test turns it into black instead.
                col = (col == col) ? col : float3(0.0, 0.0, 0.0);
                col = saturate(col);

                // Last operation in the chain: after every other filter.
                col = saturate(ApplyGlobalHue(col, _GlobalHue));

                // Optional transparent border: the frame stays the same
                // rectangle and keeps its aspect, only the outermost band
                // fades out, so it melts into the ambient shell instead of
                // ending on a hard cut. uv.x is in width units, so it is
                // scaled by the aspect to get equal thickness in metres.
                if (_EdgeFade > 0.5)
                {
                    float2 border = min(i.uv, 1.0 - i.uv) * float2(_VideoAspect, 1.0);
                    alpha *= smoothstep(0.0, _EdgeFadeWidth, min(border.x, border.y));
                }

                // Light despill on semi-transparent key edges: pull the
                // boundary colour toward its own luminance to suppress
                // key-coloured fringes. Fully opaque pixels stay untouched.
                if (_VideoTransparency > 0.5 && _TransparencyKeyMode > 0.5 && _TransparencyKeyMode < 1.5 && alpha < 0.999)
                {
                    half despillLuma = dot((half3)col, half3(0.2126, 0.7152, 0.0722));
                    half despill = (1.0 - (half)alpha) * (half)0.45;
                    col = (float3)lerp((half3)col, half3(despillLuma, despillLuma, despillLuma), despill);
                }

                return fixed4(col * _Brightness, alpha);
            }
            ENDCG
        }
    }

    Fallback Off
}
