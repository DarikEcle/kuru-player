Shader "KuruPlayer/Extract"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _Saturation ("Saturation", Range(0, 2)) = 1.15
        _Gain ("Gain", Range(0, 4)) = 1.0
        _SrcRect ("Source Rect", Vector) = (0, 0, 1, 1)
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
            float _Saturation;
            float _Gain;
            float4 _SrcRect;

            fixed4 frag(v2f_img i) : SV_Target
            {
                // Cropped ambient: sample only the kept picture rect, so
                // removed black bars cannot darken the glow behind it.
                float2 uv = i.uv * _SrcRect.zw + _SrcRect.xy;
                float3 c = tex2D(_MainTex, uv).rgb;
                float l = dot(c, float3(0.2126, 0.7152, 0.0722));
                c = lerp(l.xxx, c, _Saturation) * _Gain;
                return fixed4(c, 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
