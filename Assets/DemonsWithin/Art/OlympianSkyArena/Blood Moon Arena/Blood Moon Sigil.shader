Shader "Sky Arena/Blood Moon Sigil"
{
    Properties
    {
        [HDR] _EmberColor ("Outer ember", Color) = (1.12,.055,.028,1)
        [HDR] _CoreColor ("Hot core", Color) = (2.91,.31,.080,1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+4" }
        Pass
        {
            Blend SrcAlpha One
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex SigilVertex
            #pragma fragment SigilFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            #include "Blood Moon Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
            half4 _EmberColor;
            half4 _CoreColor;
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 surfaceXZ : TEXCOORD0;
            };

            Varyings SigilVertex(float3 positionOS : POSITION)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(positionOS);
                output.surfaceXZ = positionOS.xz;
                return output;
            }

            float Stroke(float distanceToLine, float width, float feather)
            {
                return 1 - smoothstep(width, width + feather, abs(distanceToLine));
            }

            half4 SigilFragment(Varyings input) : SV_Target
            {
                float2 p = input.surfaceXZ;
                float radius = length(p);
                float antialias = clamp(fwidth(radius)*.65,.0025,.032);
                float angle = atan2(p.y,p.x);
                float arcPhase = abs(frac(angle*(8.0/TWO_PI) + .5) - .5);
                float arcs = 1 - smoothstep(.37,.43,arcPhase);
                float inner = Stroke(radius-BLOOD_MOON_INNER_RADIUS,.009,antialias);
                float outer = Stroke(radius-BLOOD_MOON_OUTER_RADIUS,.012,antialias);
                float edge = Stroke(radius-BLOOD_MOON_RIM_RADIUS,.012,antialias) * arcs;
                float tickAngle = abs(frac(angle*(48.0/TWO_PI) + .5) - .5);
                float insets = Stroke(radius-3.52,.027,antialias) * (1 - smoothstep(.10,.23,tickAngle));

                float eyeDistance = BloodMoonEyeDistance(p);
                float slitDistance = BloodMoonSlitDistance(p);
                float eye = Stroke(eyeDistance,.013,clamp(fwidth(eyeDistance)*.75,.003,.035));
                float slit = Stroke(slitDistance,.017,clamp(fwidth(slitDistance)*.75,.003,.035));
                float halo = exp2(-65 * BloodMoonSigilDistance(p));
                float core = max(max(outer*.62,edge*.90),max(eye*.87,slit));
                half3 color = _CoreColor.rgb * core + _EmberColor.rgb * (halo*.18 + insets*.73 + inner*.64);
                return half4(color * BloodMoonPulse(radius),1);
            }
            ENDHLSL
        }
    }
}
