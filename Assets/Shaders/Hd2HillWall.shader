Shader "HD2/HillWall"
{
    // The glowing wall around the hill in King of the Hill (Hd2Hill). Hexagon cells like the
    // drop shield's, a bright line along the floor, bands drifting up, and a fade toward the
    // top. UV is in meters (along the wall, up from the floor). Unlit, drawn on both sides,
    // XR single-pass safe.
    Properties
    {
        _BaseColor ("Color", Color) = (1, 0.72, 0.2, 1)
        _Strength ("Strength", Range(0, 1)) = 1
        _WallHeight ("Wall height (m)", Float) = 3
        _CellSize ("Cell size (m)", Float) = 0.8
        _SeamWidth ("Seam width (m)", Float) = 0.028
        _PanelAlpha ("Panel alpha", Range(0, 1)) = 0.16
        _SeamAlpha ("Seam alpha", Range(0, 1)) = 0.75
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "HillWall"
            Tags { "LightMode" = "UniversalForward" }

            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            Cull Off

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
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor;
                half _Strength;
                float _WallHeight;
                float _CellSize;
                float _SeamWidth;
                half _PanelAlpha;
                half _SeamAlpha;
            CBUFFER_END

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                return output;
            }

            // Distance from the middle of the hexagon to this point, 0.5 at its edge.
            float HexReach(float2 p)
            {
                p = abs(p);
                return max(p.x, dot(p, float2(0.5, 0.8660254)));
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                // Two offset grids of cells; the nearer center is this point's hexagon.
                const float2 grid = float2(1.0, 1.7320508);
                float2 p = input.uv / _CellSize;
                float2 a = p - grid * round(p / grid);
                float2 q = p - grid * 0.5;
                float2 b = q - grid * round(q / grid);
                float2 cell = dot(a, a) < dot(b, b) ? a : b;
                float seam = (0.5 - HexReach(cell)) * _CellSize;
                float2 change = fwidth(input.uv);
                float soft = max(max(change.x, change.y), 0.001);
                // Far away the seams go thinner than a pixel: fade them instead of shimmering.
                half thin = saturate(_SeamWidth * 2.5 / soft);
                half seamLine = (1.0 - smoothstep(_SeamWidth - soft, _SeamWidth + soft, seam)) * thin;

                float up = saturate(input.uv.y / max(_WallHeight, 0.01));
                half fade = 1.0 - up * up;
                half band = 0.75 + 0.25 * sin(input.uv.y * 5.0 - _Time.y * 2.5);
                half foot = 1.0 - smoothstep(0.06, 0.06 + 0.12, input.uv.y);

                half alpha = (_PanelAlpha * band + seamLine * _SeamAlpha) * fade;
                alpha = saturate(max(alpha, foot * 0.95)) * _Strength;
                half3 color = lerp(_BaseColor.rgb, half3(1, 1, 1), saturate(seamLine * 0.08 + foot * 0.15));
                return half4(color, alpha);
            }
            ENDHLSL
        }
    }
}
