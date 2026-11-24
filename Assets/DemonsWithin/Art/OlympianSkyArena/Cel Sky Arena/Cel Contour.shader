Shader "Sky Arena/Cel Contour"
{
    Properties
    {
        _Ink ("Contour ink", Color) = (.15,.21,.33,1)
        _LineWidth ("Width in pixels", Range(.5,3)) = 1.2
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry+12" }
        Pass
        {
            Name "Selective inverted hull"
            Cull Front
            ZWrite Off
            ZTest LEqual
            HLSLPROGRAM
            #pragma vertex ContourVertex
            #pragma fragment ContourFragment
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
            half4 _Ink;
            float _LineWidth;
            CBUFFER_END

            float4 ContourVertex(float4 positionOS : POSITION, float3 normalOS : NORMAL) : SV_POSITION
            {
                float3 positionWS = TransformObjectToWorld(positionOS.xyz);
                float3 normalVS = TransformWorldToViewDir(TransformObjectToWorldNormal(normalOS));
                float2 offset = normalVS.xy / max(.20,length(normalVS.xy));
                float4 positionCS = TransformWorldToHClip(positionWS);
                positionCS.xy += offset * (2 * _LineWidth / _ScaledScreenParams.xy) * positionCS.w;
                return positionCS;
            }

            half4 ContourFragment() : SV_Target
            {
                return half4(_Ink.rgb,1);
            }
            ENDHLSL
        }
    }
}
