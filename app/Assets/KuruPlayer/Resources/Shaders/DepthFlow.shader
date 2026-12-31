Shader "KuruPlayer/DepthFlow"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "black" {}
    }

    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always

        // Pass 0: video frame -> 256x144 luma canvas (same aspect-fit as ZipDepth input).
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _VideoScale;
            float4 _VideoOffset;

            float4 frag(v2f_img i) : SV_Target
            {
                float2 uv = (i.uv - _VideoOffset.xy) / max(_VideoScale.xy, 0.0001);
                float inside = step(0.0, uv.x) * step(uv.x, 1.0) *
                               step(0.0, uv.y) * step(uv.y, 1.0);
                float3 c = tex2D(_MainTex, saturate(uv)).rgb * inside;
                float l = dot(c, float3(0.299, 0.587, 0.114));
                return float4(l, 0, 0, 1);
            }
            ENDCG
        }

        // Pass 1: box 2x downsample.
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;

            float4 frag(v2f_img i) : SV_Target
            {
                float2 t = _MainTex_TexelSize.xy * 0.5;
                float a = tex2D(_MainTex, i.uv + float2(-t.x, -t.y)).r;
                float b = tex2D(_MainTex, i.uv + float2( t.x, -t.y)).r;
                float c = tex2D(_MainTex, i.uv + float2(-t.x,  t.y)).r;
                float d = tex2D(_MainTex, i.uv + float2( t.x,  t.y)).r;
                return float4((a + b + c + d) * 0.25, 0, 0, 1);
            }
            ENDCG
        }

        // Pass 2: coarse-to-fine block matching. For every pixel of the current
        // level, returns (dx, dy, confidence, error). dx/dy are the backward
        // shift in *current level* pixels: cur(x) matches prev(x + d).
        Pass
        {
            CGPROGRAM
            #pragma target 4.5
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _CurTex;
            sampler2D _PrevTex;
            sampler2D _PrevFlow;
            float4 _CurTexSize;
            float4 _PrevTexSize;
            float _HasPred;
            float _PredScale;
            float _Radius;
            float _ErrRange;

            float Tap(float2 uv, float2 o)
            {
                return tex2Dlod(_CurTex, float4(uv + o * _CurTexSize.xy, 0, 0)).r;
            }

            float PatchError(float2 uv, float2 d)
            {
                // 5-tap cross instead of a 3x3 box: half the texture reads,
                // enough to keep the match stable on edges.
                float2 c = uv + d * _PrevTexSize.xy;
                float e = abs(tex2Dlod(_CurTex, float4(uv, 0, 0)).r -
                              tex2Dlod(_PrevTex, float4(c, 0, 0)).r);
                e += abs(Tap(uv, float2(1, 0)) -
                         tex2Dlod(_PrevTex, float4(c + _PrevTexSize.xy * float2(1, 0), 0, 0)).r);
                e += abs(Tap(uv, float2(-1, 0)) -
                         tex2Dlod(_PrevTex, float4(c - _PrevTexSize.xy * float2(1, 0), 0, 0)).r);
                e += abs(Tap(uv, float2(0, 1)) -
                         tex2Dlod(_PrevTex, float4(c + _PrevTexSize.xy * float2(0, 1), 0, 0)).r);
                e += abs(Tap(uv, float2(0, -1)) -
                         tex2Dlod(_PrevTex, float4(c - _PrevTexSize.xy * float2(0, 1), 0, 0)).r);
                return e * 0.2;
            }

            float4 frag(v2f_img i) : SV_Target
            {
                float2 uv = i.uv;
                float2 pred = _HasPred > 0.5
                    ? tex2Dlod(_PrevFlow, float4(uv, 0, 0)).rg * _PredScale
                    : float2(0, 0);

                float2 base = floor(pred + 0.5);
                float2 bestD = base;
                float bestErr = PatchError(uv, base);

                for (int dy = -6; dy <= 6; dy++)
                {
                    if (abs((float)dy) > _Radius)
                        continue;

                    for (int dx = -6; dx <= 6; dx++)
                    {
                        if (abs((float)dx) > _Radius)
                            continue;
                        if (dx == 0 && dy == 0)
                            continue;

                        float2 d = base + float2(dx, dy);
                        float e = PatchError(uv, d);

                        // Tiny bias toward the prediction: in flat patches all
                        // candidates tie at zero, and the flow must not drift.
                        if (e < bestErr - 0.0005)
                        {
                            bestErr = e;
                            bestD = d;
                        }
                    }
                }

                float conf = saturate(1 - bestErr / max(_ErrRange, 0.001));
                return float4(bestD.x, bestD.y, conf, bestErr);
            }
            ENDCG
        }

        // Pass 3: warp a depth map with the flow of the destination frame.
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _DepthTex;
            sampler2D _FlowTex;
            float4 _FlowTexSize;
            float _Fallback;

            float4 frag(v2f_img i) : SV_Target
            {
                float2 uv = i.uv;
                float4 flow = tex2D(_FlowTex, uv);
                // Low-confidence matches are noisy: fade their displacement
                // to zero instead of letting the depth ripple.
                float trust = smoothstep(0.10, 0.55, flow.b);
                float2 f = flow.rg * trust;
                float2 src = uv + f * _FlowTexSize.xy;
                float inside = step(0.0, src.x) * step(src.x, 1.0) *
                               step(0.0, src.y) * step(src.y, 1.0);
                float d = tex2Dlod(_DepthTex, float4(saturate(src), 0, 0)).r;
                return float4(inside > 0.5 ? d : _Fallback, 0, 0, 1);
            }
            ENDCG
        }

        // Pass 4: fuse the flow-predicted map with the fresh keyframe that was
        // warped into the same (current frame) coordinates.
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _PredTex;
            sampler2D _KeyTex;
            sampler2D _FlowTex;
            float _BaseWeight;
            float _Snap;

            float4 frag(v2f_img i) : SV_Target
            {
                float p = tex2D(_PredTex, i.uv).r;
                float k = tex2D(_KeyTex, i.uv).r;
                float conf = tex2D(_FlowTex, i.uv).b;
                float diff = abs(k - p);

                float w = _BaseWeight;
                w = max(w, 1 - conf);
                w = max(w, saturate((diff - 0.06) * 6));
                w = _Snap > 0.5 ? 1 : saturate(w);

                return float4(lerp(p, k, w), 0, 0, 1);
            }
            ENDCG
        }

        // Pass 5: edge-preserving smoothing of the flow field. Weighted 3x3
        // average of neighbouring motion vectors: weights combine match
        // confidence and displacement similarity, so jitter is removed while
        // motion boundaries between objects stay sharp.
        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            float4 _MainTex_TexelSize;

            float4 frag(v2f_img i) : SV_Target
            {
                float4 centre = tex2D(_MainTex, i.uv);
                float2 sum = centre.rg;
                float wsum = 1;

                for (int dy = -1; dy <= 1; dy++)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0)
                            continue;
                        float2 uv2 = i.uv + float2(dx, dy) * _MainTex_TexelSize.xy;
                        float4 n = tex2D(_MainTex, uv2);
                        float2 diff = n.rg - centre.rg;
                        float w = (n.b * n.b + 0.0001) * exp(-dot(diff, diff) * 0.25);
                        sum += n.rg * w;
                        wsum += w;
                    }
                }

                return float4(sum / wsum, centre.b, centre.a);
            }
            ENDCG
        }
    }

    Fallback Off
}
