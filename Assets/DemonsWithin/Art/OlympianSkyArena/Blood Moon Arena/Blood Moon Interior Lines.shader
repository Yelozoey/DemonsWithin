Shader "Hidden/DemonsWithin/Blood Moon Interior Lines"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Cull Off
            ZTest Always
            ZWrite Off
            Blend DstColor Zero
            ColorMask RGB

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            half Boundary(float2 center, float2 neighbor, float2 opposite)
            {
                if (neighbor.x < .5 ||
                    floor((center.x-1) * .125) != floor((neighbor.x-1) * .125))
                    return 0;

                // The first ID within each fighter is the face. Close gaps are inked on the
                // hair or sleeve side of a boundary, keeping the line off the eyes and cheeks.
                half kind = (half)fmod(center.x-1,8);
                half otherKind = (half)fmod(neighbor.x-1,8);
                if (kind == 0)
                    return 0;

                float gap = neighbor.y - center.y;
                float bias = .018 + .004 * center.y;
                float slope = opposite.y > 0 ? min(abs(opposite.y-center.y)*.95,.045) : 0;
                half occlusion = smoothstep(bias,bias+.037,gap-slope);

                // Hair cards and fabric folds can overlap within the same material group.
                bool hair = kind == 2 || kind == 3;
                if (kind == otherKind || (hair && (otherKind == 2 || otherKind == 3)))
                    return occlusion * ((hair || kind == 4) ? .64h : .18h);

                // Draw seams once. With almost equal depth, the higher group (hair or cloth
                // over skin) owns the stroke instead of producing two dark neighboring pixels.
                half seam = kind > otherKind ? smoothstep(-.020,.025,gap) : smoothstep(.011,.047,gap);
                return max(seam*.74h,occlusion);
            }

            float2 ReadEdge(float2 uv)
            {
                float2 data = SAMPLE_TEXTURE2D_X(_BlitTexture,sampler_PointClamp,uv).rg;
                data.x = round(data.x);
                return data;
            }

            half4 Fragment(Varyings input) : SV_Target
            {
                float2 uv = input.texcoord;
                float2 center = ReadEdge(uv);
                if (center.x < .5 || center.y <= 0)
                    return 1;

                float2 stepUV = rcp(_ScaledScreenParams.xy) * max(1,_ScaledScreenParams.y / 1080);
                float2 right = ReadEdge(uv + float2(stepUV.x,0));
                float2 left = ReadEdge(uv - float2(stepUV.x,0));
                float2 top = ReadEdge(uv + float2(0,stepUV.y));
                float2 bottom = ReadEdge(uv - float2(0,stepUV.y));
                half lineAmount = max(max(Boundary(center,right,left),Boundary(center,left,right)),
                    max(Boundary(center,top,bottom),Boundary(center,bottom,top)));
                half distanceFade = 1 - smoothstep(5,12,center.y);
                // Multiply the existing color so black hair and accessories cannot pick up bright rims.
                return half4(1 - lineAmount * distanceFade * half3(.67,.74,.68),1);
            }
            ENDHLSL
        }
    }
}
