Shader "DemonsWithin/Moon Cinders"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent+6" "RenderType"="Transparent" }
        Pass
        {
            Blend One One
            ColorMask RGB
            ZWrite Off
            ZTest LEqual
            Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Varyings
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 data : TEXCOORD1;
            };

            Varyings Vert(float3 center:POSITION,float4 corner:TEXCOORD0,float2 phase:TEXCOORD1)
            {
                Varyings o;
                float3 p = TransformObjectToWorld(center);
                float seed = phase.y;
                float t = _Time.y;
                float clock = t*(.57 + .53*seed) + seed*53.64;
                float alpha = 1;
                float2 size=corner.xy*corner.zw;
                if (phase.x > 1.5)
                {
                    float a = frac(clock*.82);
                    float2 drift = float2(sin(19.4*seed + a*4.1),cos(35.9*seed + a*3.6));
                    p.xz += drift*(.103+a*.19);
                    p.y += .124 + a*(1.1 + seed*.54);
                    alpha = .83*(1-a)*smoothstep(.0,.22,a);
                    size.x += size.y*.23*sin(clock*2.1);
                }
                else if (phase.x < .5)
                {
                    float a = frac(clock*.084);
                    p.y += a*3.61-1.3;
                    p.xz += float2(sin(clock*.92),cos(clock*.82))*.45;
                    float depth = distance(GetCameraPositionWS(),p);
                    alpha = smoothstep(.0,.25,a)*(1-smoothstep(.71,1,a)) * smoothstep(2.5,5.6,depth);
                    alpha *= (.162+.085*sin(clock*3.69))*(.45+seed);
                    size.x += size.y*.49*sin(clock*2.1);
                }
                else
                {
                    p.y += .38;
                }
                float3 eye = TransformWorldToView(p);
                eye.xy += size;
                o.pos = mul(UNITY_MATRIX_P,float4(eye,1));
                o.uv = corner.xy;
                o.data = float3(phase,alpha);
                return o;
            }

            float Tongue(float2 uv,float phase,float h,float w)
            {
                float t=saturate(uv.y/h);
                float bend=.053*sin(t*5.43-phase) + .021*sin(t*14.2-phase*1.36);
                float thickness=(w+.019*sin(phase+t*6)) * (1-t*t);
                float x=abs(uv.x-bend*(.29+t*1.48));
                float distance=max(x-thickness,abs(uv.y-.5*h)-.5*h);
                float aa=clamp(fwidth(distance),.008,.046);
                return (1-smoothstep(-aa,aa,distance))*smoothstep(0,.041,uv.y);
            }

            half4 Frag(Varyings i):SV_Target
            {
                float2 p=i.uv;
                float seed=i.data.y;
                float r2=dot(p,p);
                if(abs(i.data.x-1)>.45)
                {
                    float core=1-smoothstep(.03,.47,r2);
                    float aura=1-smoothstep(.04,1,r2);
                    half3 coal=lerp(half3(.57,.22,.29),half3(1,.38,.045),seed);
                    return half4((core*2.8+aura*.46)*i.data.z*coal,0);
                }
                float tick = _Time.y*6.33 + seed*93.7;
                p.y=p.y*1.16+.38;
                float h=.75+.093*sin(tick*1.27)+.064*cos(tick*.64);
                float3 fire=float3(2.25,.219,.024)*Tongue(p,tick,h,.161);
                fire += float3(2.21,.67,.086)*Tongue(p+float2(.085,.01),tick+1,h*.62,.088);
                fire += float3(2.13,.6,.043)*Tongue(p+float2(-.082,.01),tick+4,h*.76,.089);
                fire += float3(4.53,2.27,.53)*Tongue(p,tick+.5,h*.57,.098);
                p.y-=.157;
                float2 flame=p*float2(1, .83);
                float r=length(flame);
                float base=exp2(-6.6*r)*(1-smoothstep(.55,.85,r));
                float glint=exp2(-37*abs(p.y) - 4.8*abs(p.x));
                float pulse=.91+.042*sin(tick*2.2)+.046*cos(tick*1.47);
                fire += float3(1.6,.27,.061)*(1.11*base+glint*.33)*pulse;
                return half4(fire,0);
            }
            ENDHLSL
        }
    }
}

