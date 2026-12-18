Shader "Sky Arena/Blood Moon Contact Shadow"
{
    Properties
    {
        [HideInInspector] _LeftContact ("Left shoe", Vector) = (0,0,0,0)
        [HideInInspector] _RightContact ("Right shoe", Vector) = (0,0,0,0)
        [HideInInspector] _Fallback ("Fallback contact", Vector) = (0,0,0,0)
        [HideInInspector] _SoleAxes ("Directions along both soles", Vector) = (0,1,0,1)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Transparent" "Queue"="Transparent+3" }
        Pass
        {
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back

            HLSLPROGRAM
            #pragma vertex ShadowVertex
            #pragma fragment ShadowFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
            float4 _LeftContact;
            float4 _RightContact;
            float4 _Fallback;
            float4 _SoleAxes;
            float4 _CasterAxis[12];
            float4 _CasterShape[12];
            CBUFFER_END

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 worldXZ : TEXCOORD0;
            };

            Varyings ShadowVertex(float3 positionOS : POSITION)
            {
                Varyings output;
                float3 world = TransformObjectToWorld(positionOS);
                output.worldXZ = world.xz;
                output.positionCS = TransformWorldToHClip(world);
                return output;
            }

            half ShoeShadow(float2 coordinate, float4 shoe, float2 direction)
            {
                float2 delta = (coordinate-shoe.xy) / max(shoe.w,.001);
                float along = dot(delta,direction);
                float side = dot(delta,float2(-direction.y,direction.x));
                float2 sole = float2(side * 1.85,along);
                half core = 1 - smoothstep(.12,1,dot(sole,sole));
                return shoe.z * shoe.z * core * .59;
            }

            half4 ShadowFragment(Varyings input) : SV_Target
            {
                half a = ShoeShadow(input.worldXZ,_LeftContact,_SoleAxes.xy);
                half b = ShoeShadow(input.worldXZ,_RightContact,_SoleAxes.zw);
                float2 body = (input.worldXZ-_Fallback.xy) / max(_Fallback.w,.001);
                body.y *= 1.22;
                half fallback = _Fallback.z * .31 * (1 - smoothstep(.01,.98,dot(body,body)));
                // The strongest limb wins where projected capsules join. A product
                // blend would leave dark seams around shoulders, knees and elbows.
                float occlusion = 0;
                [unroll]
                for (int i=0; i<12; ++i)
                {
                    float4 axis = _CasterAxis[i];
                    float4 shape = _CasterShape[i];
                    float2 w = input.worldXZ - axis.xy;
                    float2 nearest = axis.zw * saturate(dot(w,axis.zw) * shape.x);
                    float edge = saturate((length(w-nearest)-shape.y)*shape.z);
                    occlusion = max(occlusion,shape.w*(1-edge*edge*(3-2*edge)));
                }
                half opacity = 1 - (1-a)*(1-b)*(1-fallback)*(1-occlusion);
                return half4(.010,.004,.023,opacity);
            }
            ENDHLSL
        }
    }
}
