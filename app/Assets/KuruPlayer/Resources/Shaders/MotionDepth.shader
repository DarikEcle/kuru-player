Shader "KuruPlayer/MotionDepth"
{
    Properties
    {
        _MainTex ("Current frame", 2D) = "black" {}
        _PrevTex ("Previous frame", 2D) = "black" {}
        _PrevDepth ("Previous depth", 2D) = "gray" {}
        _HasPrev ("Has previous", Float) = 0
        _Blend ("Temporal blend", Float) = 0.35
        _MotionGain ("Motion gain", Float) = 7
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
            sampler2D _PrevDepth;
            float4 _MainTex_TexelSize;
            float _HasPrev;
            float _Blend;
            float _MotionGain;

            float Lum(float3 c)
            {
                return dot(c, float3(0.2126, 0.7152, 0.0722));
            }

            fixed4 frag(v2f_img i) : SV_Target
            {
                float3 current = tex2D(_MainTex, i.uv).rgb;
                float l = Lum(current);
                float depth;

                if (_HasPrev > 0.5)
                {
                    float2 t = _MainTex_TexelSize.xy * 1.5;

                    // Block motion between the two captured frames. When the
                    // camera pans, near objects slide further than the
                    // background, so a larger difference is a cheap (very
                    // approximate) near cue. No neural model is involved.
                    float m = 0.0;
                    m += abs(l - Lum(tex2D(_PrevTex, i.uv).rgb));
                    m += abs(Lum(tex2D(_MainTex, i.uv + float2(t.x, 0)).rgb) -
                             Lum(tex2D(_PrevTex, i.uv + float2(t.x, 0)).rgb));
                    m += abs(Lum(tex2D(_MainTex, i.uv - float2(t.x, 0)).rgb) -
                             Lum(tex2D(_PrevTex, i.uv - float2(t.x, 0)).rgb));
                    m += abs(Lum(tex2D(_MainTex, i.uv + float2(0, t.y)).rgb) -
                             Lum(tex2D(_PrevTex, i.uv + float2(0, t.y)).rgb));
                    m += abs(Lum(tex2D(_MainTex, i.uv - float2(0, t.y)).rgb) -
                             Lum(tex2D(_PrevTex, i.uv - float2(0, t.y)).rgb));
                    m *= 0.2;

                    // Local contrast gives still shots a little shape instead
                    // of a perfectly flat plane.
                    float ex = Lum(tex2D(_MainTex, i.uv + float2(t.x, 0)).rgb) -
                               Lum(tex2D(_MainTex, i.uv - float2(t.x, 0)).rgb);
                    float ey = Lum(tex2D(_MainTex, i.uv + float2(0, t.y)).rgb) -
                               Lum(tex2D(_MainTex, i.uv - float2(0, t.y)).rgb);
                    float edge = saturate(sqrt(ex * ex + ey * ey) * 1.5);

                    // 0.012 is the noise floor of the difference; without it
                    // film grain would push the whole frame forward.
                    float motion = saturate((m - 0.012) * _MotionGain);

                    float target = saturate(0.5 + motion * 0.42 + edge * 0.06 -
                                            length(i.uv - 0.5) * 0.08);

                    // Heavy temporal smoothing: a raw difference map flickers.
                    float previous = tex2D(_PrevDepth, i.uv).r;
                    depth = lerp(previous, target, saturate(_Blend));
                }
                else
                {
                    depth = 0.5;
                }

                return fixed4(depth, depth, depth, 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
