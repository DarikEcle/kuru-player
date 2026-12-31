// Composites the offscreen supersampled UI RenderTexture over the scene.
// The UI pass stores premultiplied RGB and true coverage alpha, so a single
// "One OneMinusSrcAlpha" blend is exact (transparent areas leave the scene
// untouched, soft shadows/anti-aliased edges blend correctly).
Shader "KuruPlayer/UIComposite"
{
    Properties
    {
        _MainTex ("UI Texture", 2D) = "black" {}
        _MipBias ("Mip Bias", Range(-2, 0)) = -0.55
        _Sharpness ("Sharpness", Range(0, 2)) = 0.55
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest LEqual
        Blend One OneMinusSrcAlpha

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            sampler2D _MainTex;
            float _MipBias;
            float _Sharpness;

            float4 SampleUi(float2 uv)
            {
                // Slightly sharper mip level than geometric footprint: keeps
                // text readable when the panel is viewed a little farther
                // away while mipmaps still suppress aliasing up close.
                return tex2Dbias(_MainTex, float4(uv, 0.0, _MipBias));
            }

            v2f vert(appdata v)
            {
                v2f o;
                o.vertex = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float4 c = SampleUi(i.uv);
                float2 stepUv = fwidth(i.uv) * 0.8;
                float4 n = SampleUi(i.uv + float2(stepUv.x, 0.0));
                float4 s = SampleUi(i.uv - float2(stepUv.x, 0.0));
                float4 e = SampleUi(i.uv + float2(0.0, stepUv.y));
                float4 w = SampleUi(i.uv - float2(0.0, stepUv.y));
                float4 blur = (n + s + e + w) * 0.25;
                // Unsharp mask on the premultiplied RGBA image; RGB stays
                // bounded by coverage alpha so edges never halo over the scene.
                float4 outc = c + (c - blur) * _Sharpness;
                outc.rgb = clamp(outc.rgb, 0.0, 1.0);
                outc.a = saturate(outc.a);
                outc.rgb = min(outc.rgb, outc.a);
                return fixed4(outc.rgb, outc.a);
            }
            ENDCG
        }
    }

    Fallback Off
}
