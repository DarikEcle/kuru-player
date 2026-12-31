Shader "KuruPlayer/Dome"
{
    Properties
    {
        _AmbientTex ("Ambient Texture", 2D) = "black" {}
        _Intensity ("Intensity", Range(0, 2)) = 1
        _ScreenFovX ("Screen FOV X", Float) = 65
        _ScreenAspect ("Screen Aspect", Float) = 1.7777778
        _BackgroundScale ("Background Distance Scale", Range(0.2, 1.0)) = 0.95
        _YawLimit ("Yaw Limit", Float) = 115
        _PitchLimit ("Pitch Limit", Float) = 80
        _Falloff ("Falloff", Range(0.2, 3)) = 1.1
        _ProjectionMode ("Projection Mode", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Background"
            "RenderType" = "Background"
            "PreviewType" = "Skybox"
            "IgnoreProjector" = "True"
        }

        Cull Off
        ZWrite Off
        ZTest LEqual

        Pass
        {
            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            sampler2D _AmbientTex;
            float _Intensity;
            float _ScreenFovX;
            float _ScreenAspect;
            float _BackgroundScale;
            float _YawLimit;
            float _PitchLimit;
            float _Falloff;
            float _ProjectionMode;

            struct appdata
            {
                float4 vertex : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float weight : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);

                // The dome fills most of the background behind the video, so
                // its per-pixel cost is paid at the full eye-buffer resolution
                // (renderScale 1.5 means tens of millions of pixels). All the
                // direction maths (atan2 / asin / acos / pow) is evaluated once
                // per vertex on a tessellated mesh; the fragment shader is a
                // single texture tap plus a multiply and dither.
                float3 dir = normalize(v.vertex.xyz);
                float yaw = atan2(dir.x, dir.z);
                float pitch = asin(clamp(dir.y, -1.0, 1.0));
                float yawDeg = degrees(yaw);
                float pitchDeg = degrees(pitch);

                // Project the view direction onto the virtual video plane.
                // The ambient copy of the frame is placed at 0.95x the frame's
                // distance (same physical size, closer to the eye), so the
                // blur is magnified and wraps around the picture without
                // making the background larger than needed. Outside the video
                // the projection clamps, which keeps the glow continuous at
                // the seam.
                float z = max(dir.z, 0.001);
                float tanX = max(tan(radians(_ScreenFovX * 0.5)), 0.001);
                float tanY = tanX / max(_ScreenAspect, 0.1);
                float2 uv = (dir.xy / z) / float2(tanX, tanY) * (0.5 * _BackgroundScale) + 0.5;

                // The 180 modes wrap the blurred frame over a hemisphere:
                // equirectangular is linear in longitude/latitude, fisheye is
                // linear in the angle away from the frame centre.
                if (_ProjectionMode > 1.5)
                {
                    float radius = acos(clamp(dir.z, -1.0, 1.0)) / (UNITY_PI * 0.5);
                    float2 offset = dir.xy;
                    float len = length(offset);
                    offset = len > 1e-5 ? offset / len : float2(0.0, 1.0);
                    uv = 0.5 + 0.5 * radius * offset;
                }
                else if (_ProjectionMode > 0.5)
                {
                    uv = float2(0.5 + yaw / UNITY_PI, 0.5 + pitch / UNITY_PI);
                }

                // Fade the dome out into black at its borders so the mesh
                // boundary is never visible.
                float yawFade = 1.0 - smoothstep(0.82, 1.0, abs(yawDeg) / max(_YawLimit, 1.0));
                float pitchFade = 1.0 - smoothstep(0.82, 1.0, abs(pitchDeg) / max(_PitchLimit, 1.0));
                float fade = yawFade * pitchFade;

                // Keep full brightness at the screen edge, then fall off with
                // angular distance. This reads as light spilling out of the
                // image rather than a flat duplicated frame.
                float angDeg = degrees(acos(clamp(dir.z, -1.0, 1.0)));
                float outside = max(0.0, angDeg - _ScreenFovX * 0.5);
                float span = max(1.0, _YawLimit - _ScreenFovX * 0.5);
                float glow = saturate(1.0 - outside / span);

                o.uv = clamp(uv, 0.0, 1.0);
                o.weight = fade * (0.22 + 0.78 * pow(glow, _Falloff));
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 col = tex2D(_AmbientTex, i.uv).rgb * (_Intensity * i.weight);

                // Cheap ordered dither, no trig in the per-pixel path.
                float noise = frac(i.uv.x * 12.9898 + i.uv.y * 78.233) - 0.5;
                col += noise / 255.0;

                return fixed4(col, 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
