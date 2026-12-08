Shader "Rollshade Plain/Combat Surface"
{
    Properties
    {
        _Tint ("Tint", Color) = (1,1,1,1)
        _Profile ("Profile", Float) = 0
        _Phase ("Age", Float) = 0
    }

    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "IgnoreProjector"="True" "RenderPipeline"="UniversalPipeline" }
        Blend SrcAlpha OneMinusSrcAlpha
        Cull Off ZWrite Off
        Pass
        {
            Tags { "LightMode" = "SRPDefaultUnlit" }
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            half4 _Tint;
            half _Profile;
            half _Phase;

            struct Input { float4 position : POSITION; float2 uv : TEXCOORD0; };
            struct Varying { float4 position : SV_POSITION; float2 uv : TEXCOORD0; };

            Varying vert(Input input)
            {
                Varying output;
                output.position = TransformObjectToHClip(input.position.xyz);
                output.uv = input.uv;
                return output;
            }

            half4 frag(Varying input) : SV_Target
            {
                float2 uv = input.uv;
                float2 centered = uv * 2.0 - 1.0;
                float a;
                if (_Profile < 0.5)
                {
                    float edge = smoothstep(0.0, 0.24, uv.y) * (1.0 - smoothstep(0.32, 1.0, uv.y));
                    a = edge * (0.68 + 0.32 * sin(uv.x * 51.0 + _Phase * 9.0));
                }
                else if (_Profile < 1.5)
                {
                    float angle = atan2(centered.y, centered.x);
                    float radius = length(centered);
                    float ray = pow(abs(sin(angle * 5.0 + 0.75)), 7.5);
                    float crisp = 1.0 - smoothstep(0.05 + 0.52 * ray, 0.14 + 0.75 * ray, radius);
                    a = max(crisp, exp(-radius * radius * 11.5) * 0.76);
                }
                else if (_Profile < 2.5)
                {
                    float tail = smoothstep(0.0, 0.67, uv.x) * (1.0 - smoothstep(0.84, 1.0, uv.x));
                    a = tail * (1.0 - smoothstep(0.10, 0.96, abs(centered.y)));
                }
                else if (_Profile < 3.5)
                {
                    float bands = pow(saturate(0.5 + sin(uv.x * 78.0 + uv.y * 8.0 - _Phase * 15.0) * 0.5), 3.0);
                    float ends = smoothstep(0.0, 0.22, uv.y) * (1.0 - smoothstep(0.46, 1.0, uv.y));
                    a = ends * (0.12 + bands * 0.55);
                }
                else
                {
                    float angle = atan2(centered.y, centered.x);
                    float radius = length(centered);
                    float shards = 1.0 - smoothstep(0.02, 0.12, abs(sin(angle * 5.0 + radius * 2.0)));
                    a = shards * smoothstep(0.1, 0.23, radius) * (1.0 - smoothstep(0.44, 0.98, radius));
                }
                return half4(_Tint.rgb, saturate(_Tint.a * a));
            }
            ENDHLSL
        }
    }
}
