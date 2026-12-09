Shader "HD2/ComfortVignette"
{
    // Darkens the edge of the view while thrusting (Hd2ComfortVignette). The mesh is a cone
    // of directions around the view axis, placed straight in view space: it follows the head
    // exactly and sits at infinity, so both eyes see the same clear circle. XR single-pass safe.
    Properties
    {
        _Strength ("Strength", Range(0, 1)) = 0
        _ClearAngle ("Clear half angle (degrees)", Float) = 24
        _DarkAngle ("Full dark half angle (degrees)", Float) = 42
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent+500"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            ZTest Always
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
                float3 direction : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                float _Strength;
                float _ClearAngle;
                float _DarkAngle;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                // View space looks down -z.
                float3 positionVS = float3(input.positionOS.xy, -input.positionOS.z);
                output.positionCS = mul(UNITY_MATRIX_P, float4(positionVS, 1.0));
                output.direction = input.positionOS.xyz;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float slope = length(input.direction.xy) / max(input.direction.z, 0.0001);
                float dark = smoothstep(tan(radians(_ClearAngle)), tan(radians(_DarkAngle)), slope);
                return half4(0.0, 0.0, 0.0, dark * _Strength);
            }
            ENDHLSL
        }
    }
}
