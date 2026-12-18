
Shader "Hidden/DemonsWithin/Blink Effects"
{
    Properties
    {
        _Opacity ("Opacity", Range(0, 1)) = 1
        _LightTone ("Light tone", Color) = (0.42, 0.95, 1, 1)
        _ShadowTone ("Shadow tone", Color) = (0.24, 0.16, 0.64, 1)
        _Dissolve ("Dissolve", Range(0, 1)) = 0
        _Cutout ("Use dissolve", Float) = 0
        _Cull ("Cull", Float) = 0
        _WriteDepth ("Write depth", Float) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            Cull [_Cull]
            ZWrite [_WriteDepth]
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _LightTone;
                half4 _ShadowTone;
                half _Opacity;
                half _Dissolve;
                half _Cutout;
            CBUFFER_END

            struct Attributes { float3 positionOS : POSITION; float3 normalOS : NORMAL; };
            struct Varyings { float4 positionCS : SV_POSITION; float3 world : TEXCOORD0; half3 normal : TEXCOORD1; };

            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.world = TransformObjectToWorld(v.positionOS);
                o.positionCS = TransformWorldToHClip(o.world);
                o.normal = TransformObjectToWorldNormal(v.normalOS);
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half3 color = lerp(_ShadowTone.rgb, _LightTone.rgb,
                    step(0.12h, dot(SafeNormalize(i.normal), half3(-0.45h, 0.84h, -0.30h))));
                if (_Cutout > 0.5)
                {
                    float3 cell = floor(i.world * float3(19, 32, 18));
                    float grain = frac(sin(dot(cell, float3(21.219, 47.313, 18.914))) * 1093.49);
                    float band = frac(cell.y * 0.618);
                    float edge = saturate(0.69 * grain + 0.31 * band) - _Dissolve;
                    clip(edge);
                    half fringe = 1.0h - smoothstep(0.0h, 0.12h, edge);
                    half facing = saturate(dot(SafeNormalize(i.normal), GetWorldSpaceNormalizeViewDir(i.world)));
                    half rim = (1 - facing) * (1 - facing);
                    float sweep = i.world.y * 1.15 + .23 * sin(i.world.z * 7.5) - _Dissolve * 2.7;
                    half strands = 1 - smoothstep(.012, .092, abs(frac(sweep * 4) - .5));
                    color += half3(.29, 1.07, 1.54) * (rim * .74h + fringe * .91h + strands * .33h);
                }
                return half4(color, _Opacity);
            }
            ENDHLSL
        }
    }
}

