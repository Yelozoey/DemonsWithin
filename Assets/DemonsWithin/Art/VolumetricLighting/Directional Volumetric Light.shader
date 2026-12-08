Shader "DemonsWithin/Directional Volumetric Light"
{
    Properties
    {
        [HDR] _ScatteringTint ("Scattering tint", Color) = (1,.78,.52,1)
        _Density ("Density per meter", Range(0,.5)) = .105
        _Strength ("Scattering strength", Range(0,2)) = .46
        _Anisotropy ("Forward scattering", Range(0,.85)) = .48
        _EdgeFade ("Box edge fade", Range(.02,.5)) = .13
        _Extinction ("Background attenuation", Range(0,1)) = .18
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent-10" "RenderType"="Transparent" }

        Pass
        {
            Name "Directional Scattering"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Front
            ZWrite Off
            ZTest Always
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex VolumeVertex
            #pragma fragment VolumeFragment
            #pragma multi_compile_fragment _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN

            // Use world-space shadow maps for off-surface air samples, including in a renderer
            // that uses screen-space shadows for its opaque geometry.
            #define _SURFACE_TYPE_TRANSPARENT 1
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Random.hlsl"

            CBUFFER_START(UnityPerMaterial)
            half4 _ScatteringTint;
            float _Density;
            half _Strength;
            half _Anisotropy;
            float _EdgeFade;
            half _Extinction;
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
            };

            Varyings VolumeVertex(float4 positionOS : POSITION)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                return output;
            }

            float2 BoxRange(float3 origin, float3 direction)
            {
                float3 signs = step(0.0, direction) * 2.0 - 1.0;
                float3 inverse = signs / max(abs(direction), 1e-6);
                float3 nearPlanes = (-0.5 - origin) * inverse;
                float3 farPlanes = (0.5 - origin) * inverse;
                float3 entries = min(nearPlanes, farPlanes);
                float3 exits = max(nearPlanes, farPlanes);
                return float2(max(0.0, max(entries.x, max(entries.y, entries.z))),
                    min(exits.x, min(exits.y, exits.z)));
            }

            half4 VolumeFragment(Varyings input) : SV_Target
            {
                float2 uv = GetNormalizedScreenSpaceUV(input.positionCS);
                #if UNITY_REVERSED_Z
                    const float nearDepth = 1.0;
                    float opaqueDepth = SampleSceneDepth(uv);
                    bool hasOpaque = opaqueDepth > 0.00001;
                #else
                    const float nearDepth = UNITY_NEAR_CLIP_VALUE;
                    float rawDepth = SampleSceneDepth(uv);
                    bool hasOpaque = rawDepth < 0.99999;
                    float opaqueDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, rawDepth);
                #endif

                // Starting at the near plane handles perspective, orthographic and camera-inside-volume views.
                float3 originWS = ComputeWorldSpacePosition(uv, nearDepth, UNITY_MATRIX_I_VP);
                float3 rayWS = normalize(input.positionWS - originWS);
                float3 originOS = TransformWorldToObject(originWS);
                float3 rayOS = TransformWorldToObjectDir(rayWS, false);
                float2 range = BoxRange(originOS, rayOS);
                if (hasOpaque)
                {
                    float3 opaqueWS = ComputeWorldSpacePosition(uv, opaqueDepth, UNITY_MATRIX_I_VP);
                    range.y = min(range.y, dot(opaqueWS - originWS, rayWS));
                }
                clip(range.y - range.x - 0.0001);

                Light sun = GetMainLight();
                half4 shadowParams = GetMainLightShadowParams();
                ShadowSamplingData shadowSampling = GetMainLightShadowSamplingData();
                float g = _Anisotropy;
                float phaseDenominator = 1.0 + g * g - 2.0 * g * dot(rayWS, sun.direction);
                half phase = min(4.0, (1.0 - g * g) / pow(max(phaseDenominator, 0.04), 1.5));

                const int steps = 48;
                // Stagger adjacent rays to avoid visible slices at roof and beam edges.
                float jitter = InterleavedGradientNoise(floor(input.positionCS.xy), 0);
                float stepLength = (range.y - range.x) / steps;
                float scattered = 0;
                float transmittance = 1;
                [loop]
                for (int i = 0; i < steps; ++i)
                {
                    float t = range.x + (i + jitter) * stepLength;
                    float3 sampleOS = originOS + rayOS * t;
                    float3 edge = 0.5 - abs(sampleOS);
                    float density = _Density * smoothstep(0.0, _EdgeFade, min(edge.x, min(edge.y, edge.z)));
                    float3 sampleWS = originWS + rayWS * t;
                    float4 shadowCoord = TransformWorldToShadowCoord(sampleWS);
                    half sunlight = MainLightRealtimeShadow(shadowCoord, shadowParams, shadowSampling);

                    float retained = exp(-density * stepLength);
                    scattered += transmittance * (1.0 - retained) * sunlight;
                    transmittance *= retained;
                }

                half3 radiance = _ScatteringTint.rgb * sun.color * (_Strength * phase * scattered);
                return half4(radiance, (1.0 - transmittance) * _Extinction);
            }
            ENDHLSL
        }
    }
}
