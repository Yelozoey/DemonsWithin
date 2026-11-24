Shader "Sky Arena/Dusk Cloudscape"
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

            float3 SkyColor(float3 ray, float3 sun, float alignment)
            {
                float2 horizonDirection = normalize(ray.xz + 1e-5);
                float2 sunAzimuth = normalize(sun.xz);
                float west = pow(saturate(dot(horizonDirection,sunAzimuth)),2.4);
                float3 horizon = lerp(_SkyHorizon.rgb,_SunHorizon.rgb,west);
                float elevation = pow(saturate(ray.y*1.85),.72);
                float3 sky = lerp(horizon,_SkyTop.rgb,elevation);
                sky += float3(.26,.102,.032)*pow(alignment,19);
                sky += float3(1.20,.43,.095)*pow(alignment,160);
                float solarDisk = smoothstep(.99976,.99989,alignment);
                return sky + solarDisk*float3(5.5,2.8,1.1);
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
                return lerp(sky,ink,streak*.67);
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
                    color += float3(.095,.037,.014)*goldenRim*(.65 + glow*.35);
                    color += float3(.19,.052,.013)*glow*smoothstep(.26,.91,field.y);
                    float distanceFade = smoothstep(76,345,depth)*.48;
                    color = lerp(color,sky,distanceFade);
                    float scatter = 1-exp(-saturate((field.x-.022)*1.1) * _CloudWeight * ds);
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
