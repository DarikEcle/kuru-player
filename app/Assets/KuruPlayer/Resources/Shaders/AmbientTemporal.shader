Shader "KuruPlayer/Temporal"
{
    Properties
    {
        _MainTex ("Current", 2D) = "white" {}
        _PrevTex ("Previous", 2D) = "black" {}
        _Blend ("Blend", Range(0.01, 1)) = 0.35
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
            sampler2D _PrevTex;
            float _Blend;

            fixed4 frag(v2f_img i) : SV_Target
            {
                float3 cur = tex2D(_MainTex, i.uv).rgb;
                float3 prev = tex2D(_PrevTex, i.uv).rgb;
                return fixed4(lerp(prev, cur, _Blend), 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
