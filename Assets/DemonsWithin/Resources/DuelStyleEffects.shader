Shader "Demons Within/Duel Style Effects"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend One OneMinusSrcAlpha
            Cull Off
            ZWrite Off
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 brush : TEXCOORD0;
                half4 color : COLOR;
            };

            Varyings Vert(float3 positionOS : POSITION, half4 color : COLOR, float4 brush : TEXCOORD0)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(positionOS);
                output.brush = brush;
                output.color = color;
                return output;
            }

            // A striated wash, cut into long uneven filaments along the direction of travel.
            float BrushHash(float2 p)
            {
                float3 q = frac(float3(p.xyx) * float3(.1031, .1030, .0973));
                q += dot(q, q.yzx + 33.33);
                return frac((q.x + q.y) * q.z);
            }

            // Smoothly advect the striations. Interpolating across as well as along a stroke
            // keeps the fine spray from crawling when the camera is moving.
            float Flow(float2 p)
            {
                float2 id = floor(p);
                float2 f = frac(p);
                f = f * f * (3 - 2 * f);
                float a = lerp(BrushHash(id), BrushHash(id + float2(1,0)), f.x);
                float b = lerp(BrushHash(id + float2(0,1)), BrushHash(id + 1), f.x);
                return lerp(a, b, f.y);
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float4 uv = input.brush;
                half4 col = input.color;
                if (uv.z < -4)
                {
                    // Catch light on nearby opaque surfaces only. Reconstruct the normal
                    // from depth so the light wraps the boot, sleeves and face contours.
                    float2 screen = GetNormalizedScreenSpaceUV(input.positionCS);
                    float depth = SampleSceneDepth(screen);
                    #if !UNITY_REVERSED_Z
                        depth = lerp(UNITY_NEAR_CLIP_VALUE, 1, depth);
                    #endif
                    float3 pos = ComputeWorldSpacePosition(screen, depth, UNITY_MATRIX_I_VP);
                    float3 toLight = (uv.xyw - pos) / (-4 - uv.z);
                    float3 view = GetWorldSpaceNormalizeViewDir(pos);
                    float3 normal = SafeNormalize(cross(ddx(pos), ddy(pos)));
                    normal *= dot(normal, view) < 0 ? -1 : 1;
                    float d = dot(toLight, toLight);
                    float falloff = saturate(1 - d);
                    float wrap = saturate(.39 + dot(normal, toLight) * rsqrt(.012 + d));
                    float edge = 1 - saturate(dot(normal, view));
                    float power = falloff * falloff * (.13 + .68 * wrap + edge * edge * .86);
                    return half4(col.rgb * (col.a * power), 0);
                }
                else if (uv.z < -2.5)
                {
                    // Etched glass. A double reflection sweeps up the separate prism faces.
                    float facet = uv.x - .43 * uv.y;
                    float shine = abs(facet - uv.w * 2.6 + .12);
                    float veins = Flow(float2(facet * 4, uv.y * 6));
                    float fracture = saturate(1 - abs(veins - .56) * 24);
                    float mask = saturate(1 - shine * 11) + .37 * saturate(1 - abs(shine - .11) * 38);
                    col.rgb += half3(.49, 1.32, 1.53) * (mask + .52 * fracture);
                    col.a = saturate(col.a * (.78 + veins * .33 + mask));
                }
                else if (uv.z < -1.5)
                {
                    // Soft light surrounding the hard silhouette. No bloom volume or extra pass.
                    half d = saturate(1 - abs(uv.y * 2 - 1));
                    return half4(col.rgb * (col.a * d * d * (1 + d * d)), 0);
                }
                else if (uv.z < 0)
                {
                    float2 delta = uv.xy * 2 - 1;
                    half glow = saturate(1 - dot(delta, delta));
                    half inner = glow * glow * glow;
                    return half4(col.rgb * (col.a * inner * (.54 + .94 * inner * inner)), 0);
                }
                else if (uv.z > 3.5)
                {
                    float2 p = uv.xy * 2 - 1;
                    float2 w = p * float2(1.85, 2.8) - uv.w * float2(3, .7);
                    float cloud = Flow(w);
                    w.y += cloud * .98 + .38 * sin(w.x * 2.3 + cloud);
                    float grain = Flow(w * float2(2.38, 6.9) + cloud * 1.3);
                    float curl = abs(.49 - grain);
                    float edge = 1 - smoothstep(.012, .095, curl);
                    float density = saturate(1 - dot(p,p)) * smoothstep(.08, .9, cloud + grain * .44);
                    col.a *= density * (.19 + .46 * grain + .37 * edge);
                    col.rgb *= .35 + .67 * grain + .38 * edge;
                    col.rgb += half3(.14,.16,.13) * edge;
                }
                else if (uv.z > 1.5)
                {
                    // The jade crest curls back on itself, the violet ribbon stretches into silk.
                    bool water = uv.z < 2.5;
                    float x = uv.x * 7 - uv.w * (water ? 3.8 : 6);
                    float y = uv.y;
                    float eddy = Flow(float2(x * .89, y * 2 - uv.w));
                    float v = y + (.5 - eddy) * (water ? .36 : .16) + .045 * sin(x * 2.4 + y * 5);
                    float grain = Flow(float2(x * 1.65, v * 21));
                    float foam = smoothstep(.60, .83, grain + .26 * sin(v * 30 + x) + .13 * y);
                    float glint = smoothstep(.91, 1, sin(v * 45 - eddy * 8)) * smoothstep(.35, .8, grain);
                    float lip = smoothstep(.75, .98, v + grain * .12);
                    half3 specular = water ? half3(.47,1.1,.79) : half3(.91,.46,1.20);
                    col.rgb = col.rgb * (.32 + .67 * grain + .55 * lip)
                        + specular * (glint + foam * (.24 + lip) + .46 * lip);
                    if (water)
                    {
                        float bubbles = Flow(float2(x * 7.9, v * 15.1 - uv.w * 2));
                        float spray = smoothstep(.58, .84, bubbles) * smoothstep(.31, .87, eddy + .42 * y);
                        col.rgb += half3(.94, 1.49, 1.31) * spray * (lip + .39);
                    }
                    col.a *= smoothstep(.04, .39, grain + y * .58 - uv.w * .26);
                }
                else if (uv.z > 0)
                {
                    float x = uv.x * 10 - uv.w * 5;
                    float y = uv.y + (1 - uv.y) * (.07 * sin(x * 1.8) + .035 * sin(x * 3.3 + uv.y * 5));
                    float grain = Flow(float2(x, y * 19));
                    float rim = smoothstep(.86, .95, uv.y);
                    float cut = smoothstep(.25, .48, grain + uv.y * .54 - uv.w * .29);
                    col.a *= lerp(1, cut, uv.z * (1 - rim));
                    col.rgb *= lerp(1, .40 + grain * .66 + rim * .6, uv.z);
                    col.rgb += smoothstep(.86, .96, grain) * .34 * uv.z;
                }
                return half4(col.rgb * col.a, col.a);
            }
            ENDHLSL
        }
    }
}
