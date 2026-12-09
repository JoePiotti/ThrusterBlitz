Shader "HD2/SoccerShield"
{
    // See-through soccer ball for the drop shield: faint panels with bright seams. The mesh
    // (Hd2DropShield.CreatePatternMesh) carries the pattern in its UVs: how near a point is
    // to the three cell centers around it. The seam runs where the nearest two are equal.
    // Unlit, drawn on both sides (players stand inside it). XR single-pass safe.
    Properties
    {
        _BaseColor ("Panels", Color) = (1, 0.8, 0.35, 0.14)
        _SeamColor ("Seams", Color) = (1, 0.85, 0.45, 0.85)
        _SeamWidth ("Seam half width (of the radius)", Range(0.002, 0.05)) = 0.006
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
                float3 cells : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 cells : TEXCOORD0;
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
                output.cells = input.cells;
                output.outward = TransformObjectToWorldDir(input.positionOS.xyz, false);
                output.toEye = GetWorldSpaceViewDir(world);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 cells = input.cells;
                float nearest = max(cells.x, max(cells.y, cells.z));
                float farthest = min(cells.x, min(cells.y, cells.z));
                float second = cells.x + cells.y + cells.z - nearest - farthest;
                // Distance to the nearest seam in units of the radius, softened over a pixel.
                float seam = nearest - second;
                float3 change = fwidth(cells);
                float soft = max(max(change.x, max(change.y, change.z)), 0.0005);
                half seamLine = 1.0 - smoothstep(_SeamWidth - soft, _SeamWidth + soft, seam);

                half facing = abs(dot(normalize(input.outward), normalize(input.toEye)));
                half rim = pow(1.0 - facing, 3.0) * _Rim;
                return lerp(_BaseColor, _SeamColor, max(rim, seamLine));
            }
            ENDHLSL
        }
    }
}
