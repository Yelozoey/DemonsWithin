Shader "Sky Arena/Dusk Cel Stone"
{
    Properties
    {
        [MainColor] _BaseColor ("Sunlit band", Color) = (.98,.89,.69,1)
        _MidColor ("Middle band", Color) = (.76,.78,.74,1)
        _ShadeColor ("Shadow band", Color) = (.36,.44,.63,1)
        _RimColor ("Sun rim", Color) = (1,.85,.56,1)
        _RimStrength ("Rim strength", Range(0,1)) = .32
        _Stipple ("Shadow stipple", Range(0,.24)) = .07
        _Pigment ("Pigment variation", Range(0,.24)) = .08
        [Toggle(_STONE_POLISH)] _FloorPolish ("Polished stone", Float) = 0
        _PolishAmount ("Sun reflection strength", Range(0,2)) = 0
        _PolishRoughness ("Polish roughness", Range(.12,.82)) = .42
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "Cel bands"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex StoneVertex
            #pragma fragment StoneFragment
            #pragma shader_feature_local_fragment _ _STONE_POLISH
            #pragma multi_compile_fragment _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            half4 _MidColor;
            half4 _ShadeColor;
            half4 _RimColor;
            half _RimStrength;
            half _Stipple;
            half _Pigment;
            half _PolishAmount;
            half _PolishRoughness;
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
            };

            Varyings StoneVertex(float4 positionOS : POSITION, float3 normalOS : NORMAL)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(normalOS);
                return output;
            }

            float PigmentHash(float2 cell)
            {
                float3 p = frac(float3(cell.xyx) * .1031);
                p += dot(p, p.yzx + 33.33);
                return frac((p.x + p.y) * p.z);
            }

            float PigmentNoise(float2 coord)
            {
                float2 cell = floor(coord);
                float2 w = frac(coord);
                w = w*w*(3-2*w);
                return lerp(lerp(PigmentHash(cell), PigmentHash(cell + float2(1,0)), w.x),
                            lerp(PigmentHash(cell + float2(0,1)), PigmentHash(cell + 1), w.x), w.y);
            }

            #if defined(_STONE_POLISH)
            float3 SunReflection(float3 positionWS, float3 normal, float3 view, Light sun)
            {
                float surface = smoothstep(.89,.99,normal.y);
                float sunlit = smoothstep(.32,.81,sun.shadowAttenuation) *
                    smoothstep(.02,.11,dot(normal,sun.direction));

                float2 floorPosition = positionWS.xz;
                float largeGrain = PigmentNoise(floorPosition*float2(3.4,4.8));
                float2 mineralCoordinates = floorPosition*float2(12.7,17.3);
                float footprint = max(length(ddx(mineralCoordinates)),length(ddy(mineralCoordinates)));
                float detail = 1 - smoothstep(.56,2.05,footprint);
                float2 relief = float2(
                    PigmentNoise(mineralCoordinates+float2(.38,0)) -
                    PigmentNoise(mineralCoordinates-float2(.38,0)),
                    PigmentNoise(mineralCoordinates+float2(0,.38)) -
                    PigmentNoise(mineralCoordinates-float2(0,.38)));
                if (surface * sunlit < .0001)
                    return 0;
                float3 polishedNormal = normalize(normal + float3(relief.x,0,relief.y)*(.024*detail));

                float3 reflected = reflect(-view,polishedNormal);
                float3 horizontal = normalize(cross(float3(0,1,0),sun.direction) + float3(.00001,0,0));
                float3 vertical = cross(sun.direction,horizontal);
                float3 miss = reflected-sun.direction;
                float roughness = saturate(_PolishRoughness + (largeGrain-.5)*.24);
                float sideways = dot(miss,horizontal)/lerp(.057,.145,roughness);
                float lengthwise = dot(miss,vertical)/lerp(.145,.283,roughness);
                float radius = sideways*sideways + lengthwise*lengthwise;
                float alignment = smoothstep(.55,.91,dot(reflected,sun.direction));

                // A broad shoulder sits under the sharper glints of the polished mineral grains.
                float wear = lerp(.58,1.02,smoothstep(.21,.77,largeGrain));
                float grains = lerp(.45,smoothstep(.40,.93,PigmentNoise(mineralCoordinates*1.11+6.3)),detail);
                float sheen = (exp2(-3.05*radius)*.69 + exp2(-.85*radius)*.26)*wear;
                sheen += exp2(-7.1*radius)*(.37 + grains*.86);
                float fresnel = lerp(.49,1,pow(1-saturate(dot(normal,view)),3.0));
                float3 sunset = lerp(sun.color,sun.color.rrr,.59)*float3(1,.932,.837);
                return sunset * (surface*sunlit*alignment*fresnel*sheen*_PolishAmount);
            }
            #endif

            half4 StoneFragment(Varyings input) : SV_Target
            {
                half3 normal = normalize(input.normalWS);
                Light key = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
                half incidence = dot(normal, key.direction);
                half middle = smoothstep(-.18,-.105,incidence);
                half bright = smoothstep(.105,.137,incidence);
                half visibility = smoothstep(.34,.67,key.shadowAttenuation);
                // A small, planar fill band gives the backlit columns a readable rounded form.
                half vertical = 1 - smoothstep(.39,.68,abs(normal.y));
                half skyFill = smoothstep(.19,.27,dot(normal,half3(-.66,.16,-.73))) * vertical;
                half3 shadowTone = lerp(_ShadeColor.rgb,_MidColor.rgb,skyFill*.33);
                half3 bands = lerp(shadowTone, _MidColor.rgb, middle);
                bands = lerp(bands, _BaseColor.rgb, bright);
                half3 color = lerp(shadowTone,bands,visibility);

                float2 paletteUV = abs(normal.y) > .65 ? input.positionWS.xz
                    : float2(input.positionWS.x + input.positionWS.z*.77, input.positionWS.y);
                float pigments = PigmentNoise(paletteUV * float2(1.17,1.63))*.73
                    + PigmentNoise(paletteUV*5.5)*.27;
                color *= 1 + _Pigment*(smoothstep(.21,.83,pigments)-.43);

                float2 ink = mul(float2x2(.866,-.5,.5,.866), paletteUV) * 4.1;
                float2 dotUV = frac(ink)-.5;
                float pixelSize = max(length(fwidth(ink)),.002);
                float dots = 1 - smoothstep(.13 - pixelSize*.5,.13 + pixelSize*.5,length(dotUV));
                half inkCoverage = (1 - middle*visibility) * (1 - smoothstep(.22,.58,pixelSize));
                color *= 1 - dots * inkCoverage * _Stipple;

                half3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half glancing = 1-saturate(dot(normal,view));
                half rim = smoothstep(.76,.845,glancing) * smoothstep(-.027,.17,incidence) * visibility;
                color = lerp(color, _RimColor.rgb, rim * _RimStrength);
                #if defined(_STONE_POLISH)
                    color += SunReflection(input.positionWS,normal,view,key);
                #endif
                return half4(color,1);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
    }
}

