Shader "Demons Within/Cel Combat Effects"
{
    Properties
    {
        [HideInInspector] _Opacity ("Opacity", Range(0, 1)) = 1
        [HideInInspector] _Wash ("Echo wash", Range(0, 1)) = 0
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
                half _Wash;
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
                float3 world : TEXCOORD1;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.world = TransformObjectToWorld(input.positionOS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.color = input.color.rgb;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half band = step(0.16h, dot(SafeNormalize(input.normalWS), half3(-0.45h, 0.84h, -0.30h)));
                half3 silhouette = lerp(_ShadowTone.rgb, _LightTone.rgb, band);
                if (_TwoTone > .5h)
                {
                    half rim = 1 - saturate(dot(SafeNormalize(input.normalWS), GetWorldSpaceNormalizeViewDir(input.world)));
                    // Thin contour and streaks stay legible against the red sky.
                    // A widening wash opens gaps in the old pose as it trails off.
                    float s = input.world.x + .51 * input.world.z;
                    float sweep = input.world.y * 8 + sin(s * 2.85) * .34 + .57 * _Wash;
                    half thread = abs(frac(sweep) - .5h);
                    half streak = 1 - smoothstep(.012h, .09h + min(.12h, fwidth(sweep)), thread);
                    half contour = smoothstep(.31h, .84h, rim);
                    half ink = .36h + .39h * contour + .25h * streak;
                    half strand = .54h + .23h * sin(sweep * 4.3 + s) + .23h * sin(sweep * 11.7 - 1.2 * s);
                    half water = smoothstep(-.12h, .14h, strand + .21h * contour - _Wash);
                    half alpha = _Opacity * ink * water;
                    clip(alpha - .012h);
                    return half4(silhouette + half3(.35h, 1.25h, 1.09h) *
                        (contour + .49h * streak + .25h * (1 - water)), alpha);
                }
                return half4(input.color, _Opacity);
            }
            ENDHLSL
        }
    }
}
