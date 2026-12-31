// Opaque, unlit stylised shading for the controller "hands" (mittens and
// claws). The project has no lights at all, so the shape is read from a
// half-lambert key light fixed in view space plus a fresnel rim in the tint
// colour. The base colour comes from vertex colours, which lets one material
// draw a whole multi-part hand (cuff, body, trim, talon gradient) in a single
// pass. Opaque queue + ZWrite so the hands cover the video (the video and dome
// shaders never write depth) while still depth-sorting against the UI.
Shader "KuruPlayer/HandSkin"
{
    Properties
    {
        _RimColor ("Rim Color", Color) = (0.48, 0.80, 1, 1)
        _RimPower ("Rim Power", Range(0.5, 8)) = 2.4
        _RimStrength ("Rim Strength", Range(0, 2)) = 0.55
        _Gloss ("Gloss", Range(1, 128)) = 26
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Geometry"
            "RenderType" = "Opaque"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Cull Back
            ZWrite On
            ZTest LEqual

            CGPROGRAM
            #pragma target 3.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            fixed4 _RimColor;
            float _RimPower;
            float _RimStrength;
            float _Gloss;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                fixed4 color : COLOR;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 worldPos : TEXCOORD0;
                float3 worldNormal : TEXCOORD1;
                fixed4 color : COLOR;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                o.color = v.color;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                // View-space normal and view ray from the per-eye view matrix,
                // so both eyes see the same key light from their own angle.
                float3 worldN = normalize(i.worldNormal);
                float3 n = normalize(mul((float3x3)UNITY_MATRIX_V, worldN));
                float3 viewPos = mul(UNITY_MATRIX_V, float4(i.worldPos, 1.0)).xyz;
                float3 v = normalize(-viewPos);

                // Key light fixed to the viewer: upper-left, in front.
                float3 l = normalize(float3(-0.35, 0.55, -0.75));

                // Soft half-lambert ramp keeps the ambient side readable.
                float wrap = saturate(dot(n, l) * 0.55 + 0.45);
                float diffuse = lerp(0.32, 1.06, wrap);
                float bounce = saturate(-n.y) * 0.10;

                float rim = pow(1.0 - saturate(dot(n, v)), _RimPower) * _RimStrength;

                float3 h = normalize(l + v);
                float spec = pow(saturate(dot(n, h)), _Gloss) * 0.30;

                float3 albedo = i.color.rgb;
                float3 col = albedo * (diffuse + bounce)
                           + _RimColor.rgb * rim * (0.55 + 0.45 * albedo)
                           + _RimColor.rgb * spec;

                return fixed4(saturate(col), 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}
