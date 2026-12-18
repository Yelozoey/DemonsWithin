Shader "Sky Arena/Blood Moon Cel Stone"
{
    Properties
    {
        [MainColor] _BaseColor ("Sunlit band", Color) = (.98,.89,.69,1)
        _MidColor ("Middle band", Color) = (.76,.78,.74,1)
        _ShadeColor ("Shadow band", Color) = (.36,.44,.63,1)
        _RimColor ("Sun rim", Color) = (1,.85,.56,1)
        _RimStrength ("Rim strength", Range(0,1)) = .32
        [Toggle(_FLUTED_STONE)] _FlutedStone ("Readability fill for fluted shafts", Float) = 0
        _Stipple ("Shadow stipple", Range(0,.24)) = .07
        _Pigment ("Pigment variation", Range(0,.24)) = .08
        [Toggle(_STONE_POLISH)] _FloorPolish ("Polished stone", Float) = 0
        _PolishAmount ("Sun reflection strength", Range(0,2)) = 0
        [Toggle(_BLOOD_MOON_SPILL)] _BloodMoonSpill ("Blood Moon sigil light", Float) = 0
        _PolishRoughness ("Polish roughness", Range(.12,.82)) = .42
        _SigilReflectionMix ("Directional sigil reflection", Range(0,1)) = 0
        _SigilReflectivity ("Sigil reflectivity", Range(0,1)) = .5
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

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
        half _SigilReflectionMix;
        half _SigilReflectivity;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "Cel bands"
            Tags { "LightMode"="UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex StoneVertex
            #pragma fragment StoneFragment
            #pragma shader_feature_local_fragment _ _STONE_POLISH
            #pragma shader_feature_local_fragment _ _BLOOD_MOON_SPILL
            #pragma shader_feature_local _ _FLUTED_STONE
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile_fragment _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            #include "Assets/DemonsWithin/Art/OlympianSkyArena/Blood Moon Arena/Blood Moon Lighting.hlsl"
            #if defined(_BLOOD_MOON_SPILL)
            float4 _BloodMoonReflectionPlane;
            TEXTURE2D(_BloodMoonReflectionTexture);
            SAMPLER(sampler_BloodMoonReflectionTexture);
            #endif


            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                #if defined(LIGHTMAP_ON)
                float2 lightmapUV : TEXCOORD3;
                #endif
                #if defined(_FLUTED_STONE)
                float fluteU : TEXCOORD2;
                #endif
            };

            Varyings StoneVertex(float4 positionOS : POSITION, float3 normalOS : NORMAL, float2 uv : TEXCOORD0, float2 lightmapUV : TEXCOORD1)
            {
                Varyings output;
                output.positionWS = TransformObjectToWorld(positionOS.xyz);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(normalOS);
                #if defined(LIGHTMAP_ON)
                    OUTPUT_LIGHTMAP_UV(lightmapUV, unity_LightmapST, output.lightmapUV);
                #endif
                #if defined(_FLUTED_STONE)
                output.fluteU = uv.x;
                #endif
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

            #if defined(_BLOOD_MOON_SPILL)
            half3 SigilLight(float3 world, half3 normal, half3 view)
            {
                float2 p = world.xz;
                float distanceToInk = BloodMoonSigilDistance(p);
                half horizontal = smoothstep(.82,.98,normal.y) * (1 - smoothstep(.14,.35,abs(world.y)));
                float grain = PigmentNoise(p*float2(11.3,13.6));
                float mineral = smoothstep(.14,.87,PigmentNoise(p*float2(5.9,8.7)));
                float glancing = pow(1 - saturate(dot(normal,view)),2);
                float warmth = exp2(-4.8 * distanceToInk);
                float sheen = exp2(-8.2 * distanceToInk) * glancing * grain * lerp(.48,1.7,mineral);
                half3 diffuseHalo = half3(.17,.034,.011)*warmth;
                half3 previous = diffuseHalo + half3(.53,.137,.040)*sheen;
                if (_SigilReflectionMix <= 0)
                    return previous * horizontal * BloodMoonPulse(length(p));

                // Follow the surface-view ray to an apparent light just below the stone.
                float roughness = lerp(.76,.26,_SigilReflectivity);
                float2 reflected = p - view.xz * (.043 / max(view.y,.145));
                reflected += float2(grain-.5,mineral-.5) * (.026 + roughness*.055);
                float reflectionDistance = BloodMoonSigilDistance(reflected);
                float highlight = exp2(-lerp(12.0,30.0,_SigilReflectivity) * reflectionDistance);
                float shoulder = exp2(-11.0 * BloodMoonSigilDistance(lerp(p,reflected,.67)));
                float stoneGrain = lerp(.62,1.3,smoothstep(.15,.86,grain*.58 + mineral*.42));
                float polish = (highlight*.53 + shoulder*.16) * stoneGrain *
                    lerp(.17,1.20,glancing) * _SigilReflectivity;
                half3 detailed = diffuseHalo * lerp(.24,.70,_SigilReflectivity) + half3(.72,.092,.031)*polish;
                return lerp(previous,detailed,_SigilReflectionMix) * horizontal * BloodMoonPulse(length(p));
            }

            half3 AddFighterReflection(half3 stone, Varyings input, half3 normal, half3 view)
            {
                float floor = (1 - smoothstep(.025,.085,abs(input.positionWS.y-_BloodMoonReflectionPlane.x))) *
                    smoothstep(.96,.997,normal.y);
                float reflectivity = _BloodMoonReflectionPlane.y * floor * _SigilReflectivity;
                if (reflectivity < .012)
                    return stone;

                float2 uv = GetNormalizedScreenSpaceUV(input.positionCS);
                float2 pixel = _BloodMoonReflectionPlane.zw;
                float2 grainUV = input.positionWS.xz * 9.1;
                float grain = PigmentNoise(grainUV);
                float grainOff = PigmentNoise(grainUV + float2(8.7,4.1));
                uv += (float2(grain,grainOff)-.5) * pixel * lerp(1.7,.68,_SigilReflectivity);
                float2 blur = pixel * lerp(3.3,.8,_SigilReflectivity);
                half4 reflected = .34 * SAMPLE_TEXTURE2D(_BloodMoonReflectionTexture,sampler_BloodMoonReflectionTexture,uv);
                reflected += .165 * (
                    SAMPLE_TEXTURE2D(_BloodMoonReflectionTexture,sampler_BloodMoonReflectionTexture,uv + float2(blur.x,0)) +
                    SAMPLE_TEXTURE2D(_BloodMoonReflectionTexture,sampler_BloodMoonReflectionTexture,uv - float2(blur.x,0)) +
                    SAMPLE_TEXTURE2D(_BloodMoonReflectionTexture,sampler_BloodMoonReflectionTexture,uv + float2(0,blur.y)) +
                    SAMPLE_TEXTURE2D(_BloodMoonReflectionTexture,sampler_BloodMoonReflectionTexture,uv - float2(0,blur.y)));

                half glancing = 1 - saturate(dot(normal,view));
                half amount = reflectivity * lerp(.68,1.08,glancing) * lerp(.74,1.06,grain);
                half3 tint = half3(.50,.33,.39);
                return stone * (1 - reflected.a * amount * .77) + reflected.rgb * tint * amount * .64;
            }
            #endif

            float4 _DuelBraziers[4];

            half3 AmberGlow(float3 position, half3 normal, half3 eye)
            {
                float glow = 0;
                [unroll] for(int i=0; i<4; ++i)
                {
                    float3 path = _DuelBraziers[i].xyz-position;
                    float distanceSq = dot(path,path);
                    float3 dir = path * rsqrt(distanceSq+.05);
                    float light = .21+.79*saturate(dot(normal,dir));
                    float shimmer = .94 + .06*sin(11.6*_Time.y+i*4.35);
                    float gleam = saturate(dot(reflect(-eye,normal),dir));
                    glow += (light+pow(gleam,18)*2.2) * shimmer *
                        saturate(1-distanceSq/40) * _DuelBraziers[i].w/(1+1.16*distanceSq);
                }
                return glow*half3(.92,.191,.039);
            }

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

                #if defined(_FLUTED_STONE)
                    // The shaft mesh has twenty grooves along its cylindrical U coordinate.
                    float cycle = input.fluteU * 20;
                    float footprint = fwidth(cycle);
                    float phase = abs(frac(cycle + .5) - .5) * 2;
                    float lip = smoothstep(.27 - .33*footprint,.71 + .33*footprint,phase);
                    // Fade the relief before a groove and its lip compete for one pixel.
                    float relief = 1 - smoothstep(.31,.76,footprint);
                    half3 crest = lerp(color,max(color,_MidColor.rgb),.43 + .14*skyFill);
                    color = lerp(color,lerp(color*.70,crest,lip),relief);
                #endif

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
                #if defined(LIGHTMAP_ON)
                    // Mix indirect irradiance into the stone while keeping the direct cel bands.
                    half3 indirect = SAMPLE_GI(input.lightmapUV, 0, normal);
                    color += _BaseColor.rgb * indirect * .70h;
                #endif
                // Indigo stone in the shadows, rose where the moon catches the polish.
                float2 p = input.positionWS.xz;
                float2 vein = float2(p.x*.87+p.y*.32,p.x*.41-p.y*.75);
                float3 reflectedSky = reflect(-view,normal);
                float moon = saturate(dot(reflectedSky,half3(-.296,.15,.943)));
                half floorPlane = smoothstep(.79,.99,normal.y);
                half patina = PigmentNoise(vein*.89+pigments*.64);
                float mineral = PigmentNoise(vein*2.2+patina*1.37);
                float stratum = abs(patina+.196*mineral-.61);
                float width = max(.003,fwidth(stratum));
                half gold = (1-smoothstep(.001,.003+width,stratum)) * saturate(.012/width) *
                    smoothstep(.25,.76,mineral);
                half shade = smoothstep(.11,.86,patina*.72+mineral*.28);
                color = color*lerp(half3(.53,.65,1.12),half3(.78,.66,.96),shade);
                color += floorPlane * (gold*half3(.050,.021,.012) +
                    half3(.026,.035,.069)*glancing*glancing*(.34+shade*.83));
                color += half3(.45,.061,.031) * pow(moon,16) * (.41+.84*mineral)*floorPlane;
                color += half3(.17,.056,.037)*pow(moon,4)*smoothstep(.15,.85,glancing)*vertical;
                color += half3(.012,.008,.028) * smoothstep(6,22,length(input.positionWS-GetCameraPositionWS()));
                color += AmberGlow(input.positionWS,normal,view);
                color += DuelBounce(input.positionWS,normal)*.39;
                #if defined(_STONE_POLISH)
                    color += SunReflection(input.positionWS,normal,view,key);
                #endif
                #if defined(_BLOOD_MOON_SPILL)
                    color = AddFighterReflection(color,input,normal,view);
                    color += SigilLight(input.positionWS,normal,view);
                #endif
                return half4(color,1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "Meta"
            Tags { "LightMode"="Meta" }
            Cull Off

            HLSLPROGRAM
            #pragma vertex StoneMetaVertex
            #pragma fragment StoneMetaFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/MetaInput.hlsl"

            float4 StoneMetaVertex(float4 positionOS : POSITION, float2 uv1 : TEXCOORD1, float2 uv2 : TEXCOORD2) : SV_POSITION
            {
                return UnityMetaVertexPosition(positionOS.xyz, uv1, uv2);
            }

            half4 StoneMetaFragment() : SV_Target
            {
                MetaInput surface = (MetaInput)0;
                surface.Albedo = _BaseColor.rgb;
                return MetaFragment(surface);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
    }
}

