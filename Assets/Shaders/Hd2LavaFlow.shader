Shader "HD2/LavaFlow"
{
    // Slowly flowing lava for the Payload Race moat (Assets/Materials/Lava.mat).
    // Two copies of the lava texture drift along _Flow, each warped by the lava's own height
    // map, and cross-fade in turn (the usual two-phase flow trick) so the motion never jumps.
    // The glowing cracks breathe a little. Mostly emissive, so lighting is kept simple.
    Properties
    {
        _BaseMap ("Colour", 2D) = "white" {}
        _EmissionMap ("Glow", 2D) = "black" {}
        _NoiseMap ("Height (warp noise)", 2D) = "gray" {}
        _EmissionStrength ("Glow strength", Float) = 1.5
        _Flow ("Flow direction (xy, UV per second)", Vector) = (0.012, 0.006, 0, 0)
        _Cycle ("Seconds per flow cycle", Float) = 9
        _Warp ("Warp amount", Float) = 0.08
        _Pulse ("Glow pulse", Range(0, 1)) = 0.18
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
        }

        Pass
        {
            Name "LavaFlow"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_BaseMap);     SAMPLER(sampler_BaseMap);
            TEXTURE2D(_EmissionMap); SAMPLER(sampler_EmissionMap);
            TEXTURE2D(_NoiseMap);    SAMPLER(sampler_NoiseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float4 _EmissionMap_ST;
                float4 _NoiseMap_ST;
                float _EmissionStrength;
                float4 _Flow;
                float _Cycle;
                float _Warp;
                float _Pulse;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                return output;
            }

            void Layer(float2 uv, out half3 colour, out half3 glow)
            {
                colour = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv).rgb;
                glow = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, uv).rgb;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float t = _Time.y;
                float2 uv = input.uv;

                // slow, large-scale warp from the lava's own height map, itself drifting
                float2 nuv = uv * 0.37 + float2(t * 0.004, -t * 0.003);
                half n1 = SAMPLE_TEXTURE2D(_NoiseMap, sampler_NoiseMap, nuv).r;
                half n2 = SAMPLE_TEXTURE2D(_NoiseMap, sampler_NoiseMap, nuv.yx * 1.31 + 0.5).r;
                float2 warp = (float2(n1, n2) - 0.5) * _Warp;

                // two phases half a cycle apart, each fading out as it resets
                float cycle = max(_Cycle, 0.1);
                float p0 = frac(t / cycle);
                float p1 = frac(t / cycle + 0.5);
                float w0 = 1.0 - abs(1.0 - 2.0 * p0);
                float2 drift = _Flow.xy * cycle;
                float2 uv0 = uv + drift * p0 + warp * p0;
                float2 uv1 = uv + drift * p1 + warp * p1 + 0.37;

                half3 c0, g0, c1, g1;
                Layer(uv0, c0, g0);
                Layer(uv1, c1, g1);
                half3 colour = lerp(c1, c0, w0);
                half3 glow = lerp(g1, g0, w0);

                // the cracks breathe, out of step across the surface
                half pulse = 1.0 + _Pulse * sin(t * 0.9 + n1 * 9.0);

                Light light = GetMainLight();
                half3 normalWS = normalize(input.normalWS);
                half3 lit = colour * (SampleSH(normalWS) + light.color * saturate(dot(normalWS, light.direction)) * 0.6);
                half3 result = lit + glow * _EmissionStrength * pulse;
                return half4(result, 1);
            }
            ENDHLSL
        }
    }

    FallBack "Universal Render Pipeline/Unlit"
}
