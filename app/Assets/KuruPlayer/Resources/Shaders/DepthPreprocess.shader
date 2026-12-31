Shader "KuruPlayer/DepthPreprocess"
{
    Properties
    {
        _MainTex ("Video", 2D) = "black" {}
        _Mean ("Mean", Vector) = (0.485, 0.456, 0.406, 0)
        _Std ("Std", Vector) = (0.229, 0.224, 0.225, 0)
    }

    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _Mean;
            float4 _Std;
            float4 _VideoScale;
            float4 _VideoOffset;

            float4 frag(v2f_img i) : SV_Target
            {
                // Aspect-fit: the source may be 720p, 1080p, 4:3 or wider, and
                // is never stretched to fill the network input.
                float2 uv = (i.uv - _VideoOffset.xy) / max(_VideoScale.xy, 0.0001);
                float inside = step(0.0, uv.x) * step(uv.x, 1.0) *
                               step(0.0, uv.y) * step(uv.y, 1.0);

                float3 c = tex2D(_MainTex, saturate(uv)).rgb * inside;

                // Keep the network input in 0..1 here. The ARGB32 target is a
                // UNORM texture, so signed ImageNet-normalised values were
                // clamped to zero and FillInput() then normalised them a second
                // time. Passing raw RGB through makes the model see the exact
                // input it was exported for, once, with no clipped negatives.
                return float4(c, 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
