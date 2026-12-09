Shader "HD2/SoccerShield"
{
    // See-through soccer ball for the drop shield: 12 pentagons and 20 hexagons, all
    // the same faint shade, with bright seams, worked out from the direction out of the bubble's center, so it needs no
    // UVs or texture and stays sharp up close. Unlit, drawn on both sides (players stand
    // inside it). XR single-pass safe.
    Properties
    {
        _BaseColor ("Panels", Color) = (1, 0.8, 0.35, 0.14)
        _SeamColor ("Seams", Color) = (1, 0.85, 0.45, 0.85)
        _SeamWidth ("Seam half width (of the radius)", Range(0.002, 0.05)) = 0.0075
        _Rim ("Extra color at the outline", Range(0, 1)) = 0.35
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
        }

        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 ball : TEXCOORD0;
                float3 outward : TEXCOORD1;
                float3 toEye : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half4 _SeamColor;
                float _SeamWidth;
                half _Rim;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                float3 world = TransformObjectToWorld(input.positionOS.xyz);
                output.positionCS = TransformWorldToHClip(world);
                // Turned about z so a pentagon sits on top.
                float3 p = input.positionOS.xyz;
                output.ball = float3(p.x * 0.850651 + p.y * 0.525731, p.y * 0.850651 - p.x * 0.525731, p.z);
                output.outward = TransformObjectToWorldDir(p, false);
                output.toEye = GetWorldSpaceViewDir(world);
                return output;
            }

            // Pentagon and hexagon centers of a truncated icosahedron, each divided by its
            // face's distance from the middle: the face with the largest dot product is the
            // one a direction passes through. abs() folds the ball into one octant, leaving
            // three pentagons, four hexagons and three hexagons just across the fold.
            static const float PentA = 0.559745;  // 1 / length(0, 1, phi) / 0.939233
            static const float PentB = 0.905686;  // phi times that
            static const float HexOne = 0.631013; // 1 / sqrt(3) / 0.914956
            static const float HexA = 0.389987;   // HexOne / phi
            static const float HexB = 1.021000;   // HexOne * phi

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 d = abs(normalize(input.ball));

                float3 pents = d.yzx * PentA + d.zxy * PentB;
                float pent = max(pents.x, max(pents.y, pents.z));

                float3 smallPart = d.xyz * HexA;
                float3 largePart = d.zxy * HexB;
                float3 inside = largePart + smallPart;
                float3 across = largePart - smallPart;
                float middle = (d.x + d.y + d.z) * HexOne;

                // Best and second best hexagon.
                float hex = middle, second = -10.0;
                float v[6] = { inside.x, inside.y, inside.z, across.x, across.y, across.z };
                UNITY_UNROLL
                for (int i = 0; i < 6; i++)
                {
                    second = max(second, min(hex, v[i]));
                    hex = max(hex, v[i]);
                }

                // Distance to the nearest seam, about in units of the radius.
                float pentEdge = (pent - hex) / 0.692;
                float seam = min(abs(pentEdge), pent > hex ? 10.0 : (hex - second) / 0.780);
                float soft = max(fwidth(pentEdge), 0.0005);
                half seamLine = 1.0 - smoothstep(_SeamWidth - soft, _SeamWidth + soft, seam);

                half facing = abs(dot(normalize(input.outward), normalize(input.toEye)));
                half rim = pow(1.0 - facing, 3.0) * _Rim;
                return lerp(_BaseColor, _SeamColor, max(rim, seamLine));
            }
            ENDHLSL
        }
    }
}
