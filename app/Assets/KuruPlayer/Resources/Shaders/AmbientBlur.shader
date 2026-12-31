Shader "KuruPlayer/Blur"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
        _BlurRadius ("Blur Radius", Range(0, 8)) = 2.5
    }

    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        Pass
        {
            Name "HORIZONTAL"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float _BlurRadius;

            fixed4 frag(v2f_img i) : SV_Target
            {
                float2 d = float2(_MainTex_TexelSize.x * _BlurRadius, 0.0);
                fixed4 sum = tex2D(_MainTex, i.uv) * 0.2270270270;
                sum += tex2D(_MainTex, i.uv + d * 1.0) * 0.1945945946;
                sum += tex2D(_MainTex, i.uv - d * 1.0) * 0.1945945946;
                sum += tex2D(_MainTex, i.uv + d * 2.0) * 0.1216216216;
                sum += tex2D(_MainTex, i.uv - d * 2.0) * 0.1216216216;
                sum += tex2D(_MainTex, i.uv + d * 3.0) * 0.0540540541;
                sum += tex2D(_MainTex, i.uv - d * 3.0) * 0.0540540541;
                sum += tex2D(_MainTex, i.uv + d * 4.0) * 0.0162162162;
                sum += tex2D(_MainTex, i.uv - d * 4.0) * 0.0162162162;
                return sum;
            }
            ENDCG
        }

        Pass
        {
            Name "VERTICAL"
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;
            float _BlurRadius;

            fixed4 frag(v2f_img i) : SV_Target
            {
                float2 d = float2(0.0, _MainTex_TexelSize.y * _BlurRadius);
                fixed4 sum = tex2D(_MainTex, i.uv) * 0.2270270270;
                sum += tex2D(_MainTex, i.uv + d * 1.0) * 0.1945945946;
                sum += tex2D(_MainTex, i.uv - d * 1.0) * 0.1945945946;
                sum += tex2D(_MainTex, i.uv + d * 2.0) * 0.1216216216;
                sum += tex2D(_MainTex, i.uv - d * 2.0) * 0.1216216216;
                sum += tex2D(_MainTex, i.uv + d * 3.0) * 0.0540540541;
                sum += tex2D(_MainTex, i.uv - d * 3.0) * 0.0540540541;
                sum += tex2D(_MainTex, i.uv + d * 4.0) * 0.0162162162;
                sum += tex2D(_MainTex, i.uv - d * 4.0) * 0.0162162162;
                return sum;
            }
            ENDCG
        }
    }

    Fallback Off
}
