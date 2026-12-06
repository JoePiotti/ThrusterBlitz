Shader "HD2/NightSky"
{
    // Storybook night sky for Night Mode: a deep blue gradient, twinkling stars, a faint
    // star band and a glowing moon. Everything is worked out from the view direction, so
    // it needs no textures.
    Properties
    {
        _Zenith ("Zenith", Color) = (0.015, 0.025, 0.08, 1)
        _Horizon ("Horizon", Color) = (0.07, 0.10, 0.24, 1)
        _Ground ("Below horizon", Color) = (0.02, 0.025, 0.05, 1)
        _StarColor ("Stars", Color) = (1, 0.97, 0.9, 1)
        _StarDensity ("Star grid", Float) = 70
        _StarAmount ("Star amount", Range(0, 1)) = 0.32
        _Band ("Star band", Color) = (0.22, 0.24, 0.42, 1)
        _MoonColor ("Moon", Color) = (1, 0.96, 0.86, 1)
        _MoonDir ("Moon direction", Vector) = (0.35, 0.55, 0.76, 0)
        _MoonSize ("Moon size", Range(0.005, 0.1)) = 0.035
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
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
                float3 dir : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _Zenith;
                half4 _Horizon;
                half4 _Ground;
                half4 _StarColor;
                float _StarDensity;
                float _StarAmount;
                half4 _Band;
                half4 _MoonColor;
                float4 _MoonDir;
                float _MoonSize;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.dir = input.positionOS.xyz;
                return output;
            }

            float3 Hash3(float3 p)
            {
                p = frac(p * float3(0.1031, 0.1030, 0.0973));
                p += dot(p, p.yxz + 33.33);
                return frac((p.xxy + p.yxx) * p.zyx);
            }

            float Noise(float3 p)
            {
                float3 i = floor(p);
                float3 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                float a = Hash3(i).x;
                float b = Hash3(i + float3(1, 0, 0)).x;
                float c = Hash3(i + float3(0, 1, 0)).x;
                float d = Hash3(i + float3(1, 1, 0)).x;
                float e = Hash3(i + float3(0, 0, 1)).x;
                float g = Hash3(i + float3(1, 0, 1)).x;
                float h = Hash3(i + float3(0, 1, 1)).x;
                float k = Hash3(i + float3(1, 1, 1)).x;
                return lerp(lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y), lerp(lerp(e, g, f.x), lerp(h, k, f.x), f.y), f.z);
            }

            // One layer of stars: at most one star per grid cell, most cells empty.
            float Stars(float3 dir, float density, float amount, float seed)
            {
                float3 p = dir * density + seed;
                float3 cell = floor(p);
                float3 r = Hash3(cell);
                if (r.x > amount)
                    return 0;
                float3 star = cell + 0.25 + 0.5 * Hash3(cell + 17.0);
                float dist = length(p - star);
                float size = lerp(0.05, 0.16, r.y * r.y);
                float twinkle = 0.65 + 0.35 * sin(_Time.y * (1.5 + 3.0 * r.z) + r.y * 40.0);
                return saturate(1.0 - dist / size) * twinkle * lerp(0.5, 1.6, r.z);
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 dir = normalize(input.dir);
                float up = dir.y;

                half3 sky = lerp(_Horizon.rgb, _Zenith.rgb, pow(saturate(up), 0.55));
                sky = up < 0 ? lerp(_Horizon.rgb, _Ground.rgb, saturate(-up * 6.0)) : sky;

                float above = saturate(up * 8.0 + 0.15);

                // A soft band of faint light across the sky with extra stars in it.
                float3 bandNormal = normalize(float3(0.45, 0.35, -0.82));
                float bandDist = dot(dir, bandNormal);
                float band = exp(-bandDist * bandDist * 18.0) * (0.45 + 0.75 * Noise(dir * 6.0));
                sky += _Band.rgb * band * above;

                float stars = Stars(dir, _StarDensity, _StarAmount, 0.0)
                            + Stars(dir, _StarDensity * 2.1, _StarAmount * (0.5 + band), 31.7) * 0.6;
                sky += _StarColor.rgb * stars * above;

                // The moon: a bright disc with a little shading and a wide halo.
                float3 moonDir = normalize(_MoonDir.xyz);
                float moonDot = dot(dir, moonDir);
                float angle = acos(saturate(moonDot));
                float disc = smoothstep(_MoonSize, _MoonSize * 0.85, angle);
                float craters = 0.82 + 0.18 * Noise(dir * 140.0);
                sky = lerp(sky, _MoonColor.rgb * craters, disc);
                sky += _MoonColor.rgb * (exp(-angle * 9.0) * 0.18 + exp(-angle * 40.0) * 0.25) * (1 - disc);

                return half4(sky, 1);
            }
            ENDHLSL
        }
    }
    Fallback Off
}
