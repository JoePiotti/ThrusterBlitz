Shader "HD2/TorchGlow"
{
    // Additive torch effects for Night Mode, all drawn on plain quads with no textures.
    // _Shape 0: a soft round glow (the halo, and the pools of light on walls and floors).
    // _Shape 1: a flickering flame.
    // _Billboard 1 turns the quad to face the viewer (upright for flames).
    // _Flicker is driven by Hd2NightMode so the light and its glow pulse together.
    Properties
    {
        _Color ("Color", Color) = (1, 0.55, 0.18, 1)
        _Core ("Core", Color) = (1, 0.92, 0.6, 1)
        _Intensity ("Intensity", Float) = 1
        _Shape ("Shape (0 glow, 1 flame)", Float) = 0
        _Billboard ("Billboard", Float) = 0
        _Flicker ("Flicker", Float) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" "IgnoreProjector" = "True" }

        Pass
        {
            Name "TorchGlow"
            Tags { "LightMode" = "UniversalForward" }
            Cull Off
            ZWrite Off
            ZTest LEqual
            Offset -1, -1
            Blend One One

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float seed : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            UNITY_INSTANCING_BUFFER_START(Props)
                UNITY_DEFINE_INSTANCED_PROP(float, _Flicker)
            UNITY_INSTANCING_BUFFER_END(Props)

            CBUFFER_START(UnityPerMaterial)
                half4 _Color;
                half4 _Core;
                float _Intensity;
                float _Shape;
                float _Billboard;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                float3 centre = TransformObjectToWorld(float3(0, 0, 0));
                float3 positionWS;
                if (_Billboard > 0.5)
                {
                    float sx = length(float3(UNITY_MATRIX_M[0].x, UNITY_MATRIX_M[1].x, UNITY_MATRIX_M[2].x));
                    float sy = length(float3(UNITY_MATRIX_M[0].y, UNITY_MATRIX_M[1].y, UNITY_MATRIX_M[2].y));
                    float3 toCam = _WorldSpaceCameraPos - centre;
                    float3 up = float3(0, 1, 0);
                    float3 right = normalize(cross(up, toCam) + float3(1e-5, 0, 0));
                    if (_Shape < 0.5)
                        up = normalize(cross(toCam, right));
                    positionWS = centre + right * input.positionOS.x * sx + up * input.positionOS.y * sy;
                }
                else
                {
                    positionWS = TransformObjectToWorld(input.positionOS.xyz);
                }

                output.positionCS = TransformWorldToHClip(positionWS);
                output.uv = input.uv;
                output.seed = frac(dot(centre, float3(0.137, 0.271, 0.419)));
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float flicker = UNITY_ACCESS_INSTANCED_PROP(Props, _Flicker);
                float2 uv = input.uv * 2.0 - 1.0;
                half3 rgb;

                if (_Shape < 0.5)
                {
                    float d = saturate(1.0 - length(uv));
                    float glow = d * d * (0.6 + 0.4 * d);
                    rgb = lerp(_Color.rgb, _Core.rgb, d * d) * glow;
                }
                else
                {
                    // A teardrop flame that sways and licks upward.
                    float t = _Time.y * 2.0 + input.seed * 50.0;
                    float h = saturate(uv.y * 0.5 + 0.5);
                    float sway = sin(t * 3.1 + h * 5.0) * 0.12 * h + sin(t * 5.3) * 0.05 * h;
                    float x = (uv.x - sway) / max(0.05, (1.0 - h) * (0.55 + 0.45 * sqrt(h)) + 0.08);
                    float lick = 0.85 + 0.15 * sin(t * 7.0 + uv.x * 6.0);
                    float body = saturate(1.0 - x * x) * saturate((1.0 - h * 1.08) * 3.0 * lick) * saturate((uv.y + 1.0) * 4.0);
                    float core = saturate(1.0 - x * x * 3.0) * saturate((0.55 - h) * 3.0);
                    rgb = lerp(_Color.rgb, _Core.rgb, core) * (body + core * 0.6);
                }

                return half4(rgb * _Intensity * flicker, 1);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
