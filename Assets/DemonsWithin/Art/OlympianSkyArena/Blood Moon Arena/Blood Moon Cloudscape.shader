Shader "Sky Arena/Blood Moon Cloudscape"
{
    Properties
    {
        _CloudData ("Density and sunlight", 3D) = "" {}
        _CloudMin ("Cloud volume minimum", Vector) = (-284,-77,-301,0)
        _CloudMax ("Cloud volume maximum", Vector) = (284,29,307,0)
        _SunDirection ("Sun direction", Vector) = (-.378,.142,.915,0)
        _SkyTop ("Twilight sky", Color) = (.26,.33,.59,1)
        _SkyHorizon ("Violet horizon", Color) = (.57,.49,.69,1)
        _SunHorizon ("Warm horizon", Color) = (.98,.65,.48,1)
        _CloudShadow ("Cloud shadow", Color) = (.33,.31,.52,1)
        _CloudMiddle ("Cloud middle tone", Color) = (.64,.49,.65,1)
        _CloudLight ("Cloud sunlight", Color) = (1,.76,.64,1)
        _CloudWeight ("Cloud density", Range(.04,.25)) = .171
        _ShowClouds ("Show clouds", Range(0,1)) = 1
        [Toggle(_BLOOD_MOON)] _BloodMoon ("Blood moon", Float) = 0
        _MoonRadius ("Moon angular radius", Range(.015,.11)) = .073
        [HDR] _MoonLight ("Moon light", Color) = (2.4,.24,.09,1)
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex SkyVertex
            #pragma fragment SkyFragment
            #pragma shader_feature_local_fragment _ _BLOOD_MOON
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
            float4 _CloudMin;
            float4 _CloudMax;
            float4 _SunDirection;
            half4 _SkyTop;
            half4 _SkyHorizon;
            half4 _SunHorizon;
            half4 _CloudShadow;
            half4 _CloudMiddle;
            half4 _CloudLight;
            float _CloudWeight;
            float _ShowClouds;
            float _MoonRadius;
            half4 _MoonLight;
            CBUFFER_END
            TEXTURE3D(_CloudData);
            SAMPLER(sampler_CloudData);

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 direction : TEXCOORD0;
            };

            Varyings SkyVertex(float4 position : POSITION)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(position.xyz);
                output.direction = position.xyz;
                return output;
            }

            float Hash(float2 uv)
            {
                float3 p = frac(float3(uv.xyx)*.1031);
                p += dot(p,p.yzx+33.33);
                return frac((p.x+p.y)*p.z);
            }

            float Noise(float2 p)
            {
                float2 c = floor(p);
                float2 u = frac(p);
                u = u*u*(3-2*u);
                return lerp(lerp(Hash(c),Hash(c+float2(1,0)),u.x),
                    lerp(Hash(c+float2(0,1)),Hash(c+1),u.x),u.y);
            }

            float2 BoxRange(float3 origin, float3 dir)
            {
                float3 inverse = (step(0,dir)*2-1)/max(abs(dir),.00001);
                float3 a = (_CloudMin.xyz-origin)*inverse;
                float3 b = (_CloudMax.xyz-origin)*inverse;
                float3 front = min(a,b);
                float3 back = max(a,b);
                return float2(max(0,max(front.x,max(front.y,front.z))),
                    min(370,min(back.x,min(back.y,back.z))));
            }


            #if defined(_BLOOD_MOON)
            float3 BloodMoon(float3 ray, float3 moonDirection, float alignment)
            {
                float3 right = normalize(cross(float3(0,1,0),moonDirection));
                float3 up = cross(moonDirection,right);
                float2 uv = float2(dot(ray,right),dot(ray,up))/_MoonRadius;
                float radial = length(uv);
                float feather = max(fwidth(radial),.001);
                float disk = (1-smoothstep(1-feather,1+feather,radial))*step(.99,alignment);
                // Broad dark lunar maria, with smaller craters on the illuminated surface.
                float2 basins = uv*float2(2.8,3.5)+float2(6.2,22.7);
                float field = Noise(basins + Noise(basins*1.7)*.75)*.62
                    + Noise(basins*2.7)*.25 + Noise(basins*7.8)*.13;
                float maria = smoothstep(.35,.70,field);
                float3 normal = float3(uv,sqrt(saturate(1-dot(uv,uv))));
                float lighting = saturate(dot(normal,normalize(float3(-.57,.27,.80))));
                float craters = smoothstep(.27,.72,Noise(basins*12.75+.3));
                float edge = smoothstep(.90,1,radial)*(lighting*.33+.07);
                float surface = (.17 + maria*.76) * (.49 + lighting*.58) + craters*.078 + edge;
                float2 n = uv/max(.0005, radial);
                // The inner umbra travels a little above the red moon. A broken
                // line of hot filaments connects the two ends of the crescent.
                float ember = Noise(n * 19.3 + _Time.y * .038);
                float corona = abs(radial-1) * (17 + 34*ember);
                float crescent = smoothstep(.61,1.05,length(uv-float2(.085,.21)));
                float3 body = _MoonLight.rgb * (.038 + .91*crescent) * surface;
                body += float3(.052,.003,.019) * smoothstep(.31,.98,radial);
                float3 halo = _MoonLight.rgb * (pow(alignment,15)*.048 + pow(alignment,148)*.106);
                float3 flare = lerp(float3(1.93,.116,.046),float3(5.5,1.86,.55),crescent);
                float bloom = exp2(-corona) * (.62+.42*ember) + exp2(-corona*.21)*.154;
                float arcDistance = min(abs(radial-1.29),abs(radial-1.316));
                float arcs = (1-smoothstep(.0009,.0009+feather,arcDistance)) *
                    smoothstep(.15,.78,abs(n.x+n.y*.31))*saturate(.009/feather);
                return halo*(1-disk) + body*disk + flare * (bloom+.19*arcs)*step(.94,alignment);
            }

            // A continuous sky in cylindrical coordinates. Integer winding keeps
            // stars and the long cloud ribbons fixed when the camera crosses south.
            float3 Twilight(float3 ray, float3 sky, float sunward)
            {
                float angle = atan2(ray.x,ray.z);
                float2 wind = ray.xz * rsqrt(max(.002,dot(ray.xz,ray.xz)));
                float3 zenith = float3(.013,.008,.051);
                float3 afterglow = lerp(float3(.084,.035,.113),float3(.6,.052,.047),sunward);
                float y = ray.y;
                float dusk = exp2(-abs(y-.016)*8.7);
                float3 backdrop = lerp(zenith,afterglow,dusk);
                float2 p = wind*3.7 + _Time.y*float2(.003,-.0036);
                float bend = .048*sin(angle*3+.7) + .016*sin(angle*7+.2);
                float2 strip = p + float2(2.3,13.4)*(y+bend) + float2(13.2,27.7);
                float falloff = 1-smoothstep(.28,.7,abs(y));
                float wisps = Noise(strip)*.53 + Noise(strip*2.42)*.27 + Noise(strip*5.93)*.14
                    + Noise(strip*11.43)*.06;
                float openings = smoothstep(.31,.75,wisps);
                float3 night = lerp(float3(.011,.006,.029),float3(.05,.004,.025),sunward);
                backdrop = lerp(backdrop,night,openings*.86*falloff);
                float silver = smoothstep(.264,.46,wisps)*(1-smoothstep(.45,.55,wisps));
                backdrop += lerp(float3(.08,.043,.171),float3(.91,.16,.046),sunward) *
                    (silver*.50 + .14) * dusk;
                float2 coord = float2((angle/6.2831853+.5)*211,y*35.5);
                float2 tile = floor(coord);
                float key = Hash(tile);
                float2 delta = frac(coord)-.18-float2(Hash(tile+6.83),Hash(tile-3.29))*.64;
                float radius = max(.034,min(.18,length(fwidth(coord))*.58));
                float star = 1-smoothstep(0,radius,length(delta));
                float trail = exp2(-57*min(abs(delta.x),abs(delta.y)) - 9*max(abs(delta.x),abs(delta.y)));
                float sparkle = (.77+.23*sin(_Time.y*.97 + key*4781)) * (1-.64*openings);
                float luminance = (star+trail*.55) * smoothstep(.822,.998,key) * min(1,.1/radius);
                float3 starlight = lerp(float3(.68,.74,1.28),float3(1.62,.56,.23),key*sunward);
                return lerp(backdrop,sky,.14) + starlight*sparkle*luminance*smoothstep(-.06,.14,y);
            }
            #endif

            float3 SkyColor(float3 ray, float3 sun, float alignment)
            {
                float2 horizonDirection = normalize(ray.xz + 1e-5);
                float2 sunAzimuth = normalize(sun.xz);
                float west = pow(saturate(dot(horizonDirection,sunAzimuth)),2.4);
                float3 horizon = lerp(_SkyHorizon.rgb,_SunHorizon.rgb,west);
                float elevation = pow(saturate(ray.y*1.85),.72);
                float3 sky = lerp(horizon,_SkyTop.rgb,elevation);
                #if defined(_BLOOD_MOON)
                    float3 evening = Twilight(ray,sky,sqrt(west));
                    float radius = length(cross(ray,sun))/_MoonRadius;
                    float cover = smoothstep(.987,1.005,radius) + (1-step(.98,alignment));
                    return evening*saturate(cover) + BloodMoon(ray,sun,alignment);
                #else
                    sky += float3(.26,.102,.032)*pow(alignment,19);
                    sky += float3(1.20,.43,.095)*pow(alignment,160);
                    float solarDisk = smoothstep(.99976,.99989,alignment);
                    return sky + solarDisk*float3(5.5,2.8,1.1);
                #endif
            }

            float3 Cirrus(float3 ray, float3 sky, float illumination)
            {
                float azimuth = atan2(ray.x,ray.z);
                float2 p = float2(azimuth*3.4,ray.y*22.7)+float2(8.1,16.5);
                p.y += .55*sin(p.x*.62);
                float veil = Noise(p)*.71 + Noise(p*float2(2.12,1.8)+13.5)*.29;
                float streak = smoothstep(.49,.73,veil) * smoothstep(.045,.18,ray.y) *
                    (1-smoothstep(.46,.69,ray.y));
                float3 ink = lerp(_CloudMiddle.rgb*.83,_CloudLight.rgb,illumination*.8+.12);
                #if defined(_BLOOD_MOON)
                    return lerp(sky,ink,streak*.32);
                #else
                    return lerp(sky,ink,streak*.67);
                #endif
            }

            half4 SkyFragment(Varyings input) : SV_Target
            {
                float3 ray = normalize(input.direction);
                float3 sun = normalize(_SunDirection.xyz);
                float alignment = saturate(dot(ray,sun));
                float glow = pow(alignment,7);
                float3 sky = SkyColor(ray,sun,alignment);
                if (_ShowClouds < .5)
                    return half4(sky,1);
                sky = Cirrus(ray,sky,glow);
                float3 origin = _WorldSpaceCameraPos;
                float2 span = BoxRange(origin,ray);
                if (span.y <= span.x)
                    return half4(sky,1);
                float ds = (span.y-span.x)/72.0;
                float jitter = .436 + Hash(floor(input.positionCS.xy))*.128;
                float3 sum = 0;
                float transmittance = 1;
                float3 uvScale = rcp(_CloudMax.xyz-_CloudMin.xyz);
                float3 uv = (origin + ray*(span.x+ds*jitter)-_CloudMin.xyz)*uvScale;
                float3 uvStep = ray*ds*uvScale;
                [loop]
                for (int i=0; i<72; i++)
                {
                    float3 field = SAMPLE_TEXTURE3D_LOD(_CloudData,sampler_CloudData,uv,0).rgb;
                    uv += uvStep;
                    if (field.x < .022)
                        continue;
                    float depth = span.x + ds*(i+jitter);
                    float middle = smoothstep(.105,.37,field.y);
                    float lit = smoothstep(.44,.77,field.y);
                    float3 color = lerp(_CloudShadow.rgb,_CloudMiddle.rgb,middle);
                    color = lerp(color,_CloudLight.rgb,lit);
                    color *= lerp(.83,1.115,field.z);
                    float goldenRim = smoothstep(.77,.95,field.y)*smoothstep(.055,.29,field.x);
                    #if defined(_BLOOD_MOON)
                        color *= lerp(float3(.49,.91,1.14),float3(1.14,.82,.91),glow);
                        color += _MoonLight.rgb * (goldenRim*.071 + glow*smoothstep(.26,.91,field.y)*.037);
                        color += float3(.018,.008,.037)*middle*(1-glow);
                    #else
                        color += float3(.095,.037,.014)*goldenRim*(.65 + glow*.35);
                        color += float3(.19,.052,.013)*glow*smoothstep(.26,.91,field.y);
                    #endif
                    float distanceFade = smoothstep(76,345,depth)*.48;
                    color = lerp(color,sky,distanceFade);
                    float scatter = 1-exp(-saturate((field.x-.022)*1.1) * _CloudWeight * ds);
                    #if defined(_BLOOD_MOON)
                        scatter *= 1-.84*smoothstep(.98,.997,alignment);
                    #endif
                    sum += color * scatter * transmittance;
                    transmittance *= 1-scatter;
                    if (transmittance < .008)
                        break;
                }
                return half4(sum + sky*transmittance,1);
            }
            ENDHLSL
        }
    }
}
