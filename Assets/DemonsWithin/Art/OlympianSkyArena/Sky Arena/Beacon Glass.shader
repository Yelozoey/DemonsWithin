Shader "Sky Arena/Beacon Glass"
{
    Properties
    {
        [HDR] _GlassGlow ("Glass glow", Color) = (2.9,1.05,.26,1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            HLSLPROGRAM
            #pragma vertex GlowVertex
            #pragma fragment GlowFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
            half4 _GlassGlow;
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
            };

            Varyings GlowVertex(float4 positionOS : POSITION, float3 normalOS : NORMAL)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(normalOS);
                return output;
            }

            half4 GlowFragment(Varyings input) : SV_Target
            {
                half3 normal = normalize(input.normalWS);
                half facing = saturate(dot(normal, GetWorldSpaceNormalizeViewDir(input.positionWS)));
                half glow = .56 + .27 * facing + .22 * saturate(normal.y+.25);
                return half4(_GlassGlow.rgb * glow, 1);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
    }
}
