Shader "KuruPlayer/DepthWarp"
{
    Properties
    {
        _TargetTex ("New map", 2D) = "black" {}
        _PrevTex ("Shown map", 2D) = "white" {}
        _Blend ("Blend", Range(0, 1)) = 0.1
        _Shift ("Motion shift", Vector) = (0, 0, 0, 0)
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

            sampler2D _TargetTex;
            sampler2D _PrevTex;
            float _Blend;
            float2 _Shift;

            fixed4 frag(v2f_img i) : SV_Target
            {
                // The map already on screen belongs to an older video frame.
                // Translate it by the measured picture motion before blending,
                // so it keeps following the picture between two network maps.
                half2 uvPrev = saturate((half2)i.uv - (half2)_Shift);
                half previous = (half)tex2D(_PrevTex, uvPrev).r;
                half current = (half)tex2D(_TargetTex, i.uv).r;
                half blended = lerp(previous, current, (half)_Blend);
                return fixed4(blended, blended, blended, 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
