// Analytic (SDF-style) antialiasing for the flat UI quads that used to be
// hard-edged: dividers, slider tracks, seek/volume fills and the small
// transport bars. A 1-unit-tall solid quad has no geometric samples to
// average, so during head motion its edge pops between pixel rows. This
// shader computes the distance to the quad edge in screen pixels and ramps
// the alpha over one pixel, which costs a handful of ALU ops on a tiny quad.
Shader "KuruPlayer/UILine"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1,1,1,1)
        _AA ("Edge softness (pixels)", Range(0.25, 3)) = 1
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

        Pass
        {
            Name "UILine"

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float4 color : COLOR;
            };

            // The sprite is still sampled so tinted sprites (the seek fill uses
            // the neon gradient) keep their colour ramp; the analytic edge is
            // multiplied on top of it.
            sampler2D _MainTex;
            float _AA;

            Varyings vert(Attributes v)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv;
                o.color = v.color;
                return o;
            }

            half4 frag(Varyings i) : SV_Target
            {
                // Distance to the nearest quad edge, measured in screen
                // pixels, then a one-pixel coverage ramp. Both axes are
                // handled, so thin horizontal and vertical lines behave the
                // same. All per-fragment math stays in half precision.
                half2 uv = (half2)i.uv;
                half2 fw = max((half2)fwidth(i.uv), half2(1e-5h, 1e-5h));
                half2 edgePx = min(uv, half2(1.0h, 1.0h) - uv) / fw;
                half coverage = saturate(min(edgePx.x, edgePx.y) / max((half)_AA, 0.01h) + 0.5h);

                half4 col = (half4)tex2D(_MainTex, i.uv) * (half4)i.color;
                col.a *= coverage;
                return col;
            }
            ENDHLSL
        }
    }

    Fallback Off
}
