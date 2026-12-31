Shader "KuruPlayer/SyntheticDepth"
{
    Properties
    {
        _MainTex ("Video", 2D) = "black" {}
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

            fixed4 frag(v2f_img i) : SV_Target
            {
                // Placeholder depth field. It is NOT a depth model: it is a
                // centre-weighted radial gradient modulated by luminance. It
                // exists only to validate the mesh warp / stereo / disocclusion
                // path before the real network is wired in.
                half2 c = ((half2)i.uv - 0.5h) * half2(1.0h, 1.7h);
                half radial = saturate(1.0h - length(c) * 1.15h);
                half lum = dot((half3)tex2D(_MainTex, i.uv).rgb, half3(0.2126h, 0.7152h, 0.0722h));
                half d = saturate(radial * 0.72h + lum * 0.38h + 0.06h);
                return fixed4(d, d, d, 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
