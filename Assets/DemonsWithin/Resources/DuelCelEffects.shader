Shader "Demons Within/Cel Combat Effects"
{
    Properties
    {
        [HideInInspector] _Opacity ("Opacity", Range(0, 1)) = 1
        [HideInInspector] _TwoTone ("Two-tone silhouette", Float) = 0
        [HideInInspector] _LightTone ("Light tone", Color) = (1, 1, 1, 1)
        [HideInInspector] _ShadowTone ("Shadow tone", Color) = (0, 0, 0, 1)
        [HideInInspector] _Cull ("Cull", Float) = 0
        [HideInInspector] _WriteDepth ("Write depth", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }
        Pass
        {
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite [_WriteDepth]
            Cull [_Cull]

            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _LightTone;
                half4 _ShadowTone;
                half _Opacity;
                half _TwoTone;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3 normalWS : TEXCOORD0;
                half3 color : COLOR;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.color = input.color.rgb;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half band = step(0.16h, dot(SafeNormalize(input.normalWS), half3(-0.45h, 0.84h, -0.30h)));
                half3 silhouette = lerp(_ShadowTone.rgb, _LightTone.rgb, band);
                return half4(lerp(input.color, silhouette, _TwoTone), _Opacity);
            }
            ENDHLSL
        }
    }
}
