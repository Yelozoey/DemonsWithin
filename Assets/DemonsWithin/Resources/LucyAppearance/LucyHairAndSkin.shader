Shader "DemonsWithin/Lucy Hair and Skin"
{
    Properties
    {
        [MainTexture] _MainTex ("Base texture", 2D) = "white" {}
        [MainColor] _Color ("Base tint", Color) = (1,1,1,1)
        _Cutoff ("Alpha cutoff", Range(0,1)) = .5
        [Enum(Skin,0,Hair,1,HairLining,2)] _Surface ("Surface", Float) = 0
        _SurfaceExposure ("Surface exposure", Range(1,2)) = 1
        [HideInInspector] _UseCourtyardLighting ("Courtyard lighting", Float) = 0
        [HideInInspector] _M_CullMode ("Cull", Float) = 2
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="TransparentCutout" "Queue"="AlphaTest" }

        HLSLINCLUDE
        #pragma target 3.5
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
        #include "CourtyardLighting.hlsl"

        TEXTURE2D(_MainTex);
        SAMPLER(sampler_MainTex);

        CBUFFER_START(UnityPerMaterial)
        float4 _MainTex_ST;
        half4 _Color;
        half _Cutoff;
        half _Surface;
        half _SurfaceExposure;
        half _UseCourtyardLighting;
        half _M_CullMode;
        CBUFFER_END

        float3 _LightDirection;
        float3 _LightPosition;

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            float4 tangentOS : TANGENT;
            float2 uv : TEXCOORD0;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            half3 normalWS : TEXCOORD1;
            half4 tangentWS : TEXCOORD2;
            float2 uv : TEXCOORD3;
            half fog : TEXCOORD4;
            float4 shadowCoord : TEXCOORD5;
            UNITY_VERTEX_INPUT_INSTANCE_ID
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings SurfaceVertex(Attributes input)
        {
            Varyings output = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_TRANSFER_INSTANCE_ID(input, output);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            VertexPositionInputs position = GetVertexPositionInputs(input.positionOS.xyz);
            VertexNormalInputs basis = GetVertexNormalInputs(input.normalOS, input.tangentOS);
            output.positionCS = position.positionCS;
            output.positionWS = position.positionWS;
            output.normalWS = basis.normalWS;
            output.tangentWS = half4(basis.tangentWS, input.tangentOS.w * GetOddNegativeScale());
            output.uv = TRANSFORM_TEX(input.uv, _MainTex);
            output.fog = ComputeFogFactor(position.positionCS.z);
            output.shadowCoord = GetShadowCoord(position);
            return output;
        }

        half4 SampleBase(Varyings input)
        {
            half4 pigment = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) * _Color;
            clip(pigment.a - _Cutoff);
            return pigment;
        }

        half3 SkinColor(half3 baseColor, half towardLight, half shadow)
        {
            half cheek = smoothstep(-0.48h, 0.83h, towardLight);
            cheek *= lerp(0.87h, 1.0h, shadow);
            half3 shade = half3(0.73h, 0.59h, 0.58h);
            half3 lit = half3(0.98h, 0.92h, 0.89h);
            return baseColor * lerp(shade, lit, cheek);
        }

        half3 HairColor(Varyings input, half3 baseColor, half3 normal, half3 lightDirection, half shadow)
        {
            half towardLight = dot(normal, lightDirection);
            half wrap = smoothstep(-0.55h, 0.87h, towardLight);
            wrap *= lerp(0.76h, 1.0h, shadow);
            half3 pigment = baseColor * lerp(half3(0.50h, 0.43h, 0.49h), half3(0.94h, 0.87h, 0.86h), wrap);

            // The lining uses a cap atlas. The other slots use a strip atlas with V along each lock.
            if (_Surface > 1.5h)
                return pigment * half3(0.75h, 0.70h, 0.73h);

            float2 uv = input.uv;
            float strandPhase = uv.x * 46.0 + sin(uv.y * 7.0 + uv.x * 23.0) * 0.22;
            half fine = sin(strandPhase * TWO_PI) * 0.64h + sin((uv.x * 81.0 + uv.y * 0.47) * TWO_PI) * 0.36h;
            half visibility = 1.0h - smoothstep(0.12h, 0.43h, fwidth(strandPhase));
            pigment *= 1.0h + fine * visibility * (0.049h + 0.03h * wrap);

            half3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
            half3 strand = SafeNormalize(cross(normal, input.tangentWS.xyz)) * input.tangentWS.w;
            half3 halfway = SafeNormalize(view + lightDirection);
            half skew = sin(uv.x * 28.0 + uv.y * 7.0) * 0.055h + fine * visibility * 0.042h;
            half strandAngle = dot(SafeNormalize(strand + normal * (0.30h + skew)), halfway);
            half core = 1.0h - smoothstep(0.034h, 0.23h, abs(strandAngle));
            half shoulder = 1.0h - smoothstep(0.12h, 0.56h, abs(strandAngle + 0.08h));
            half glint = (0.68h * core + 0.21h * shoulder) * smoothstep(-0.32h, 0.68h, towardLight)
                       * smoothstep(0.0h, 0.62h, dot(normal, view)) * lerp(0.50h, 1.0h, shadow);

            // Mix toward a colored highlight ceiling so pale textures cannot accumulate white light.
            half3 highlight = min(baseColor * half3(1.26h, 1.13h, 1.10h), half3(0.97h, 0.91h, 0.87h));
            return lerp(pigment, max(pigment, highlight), glint);
        }

        half4 SurfaceFragment(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
        {
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            half4 pigment = SampleBase(input);
            half3 normal = normalize(input.normalWS) * IS_FRONT_VFACE(face, 1.0h, -1.0h);
            #if defined(REQUIRES_VERTEX_SHADOW_COORD_INTERPOLATOR)
                Light light = GetMainLight(input.shadowCoord);
            #else
                Light light = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
            #endif

            if (_UseCourtyardLighting > 0.5h)
            {
                light.direction = CourtyardKeyDirection;
                light.color = CourtyardKeyColor;
                light.shadowAttenuation = 1.0h;
            }

            // Material response stays within a bounded range even under the arena's bright key.
            half shadow = light.shadowAttenuation;
            half direct = saturate(max(max(light.color.r, light.color.g), light.color.b));
            half3 lightTint = max(light.color, 0.001h);
            lightTint /= max(max(lightTint.r, lightTint.g), lightTint.b);
            half3 tone = lerp(half3(0.72h, 0.74h, 0.81h), lerp(half3(1, 1, 1), lightTint, 0.22h), direct);
            half3 result = _Surface < 0.5h
                ? SkinColor(pigment.rgb, dot(normal, light.direction), shadow)
                : HairColor(input, pigment.rgb, normal, light.direction, shadow);
            result *= tone;
            // Use the material exposure for dark pigments while rolling off toward the same white point.
            half sourcePeak = max(result.r, max(result.g, result.b));
            result *= _SurfaceExposure / (1.0h + (_SurfaceExposure - 1.0h) * saturate(sourcePeak));
            // Gently lift midtones while preserving color and the existing white point.
            half peak = max(result.r, max(result.g, result.b));
            result *= 1.0h + 0.26h * (1.0h - saturate(peak));
            return half4(MixFog(result, input.fog), pigment.a);
        }

        Varyings ShadowVertex(Attributes input)
        {
            Varyings output = SurfaceVertex(input);
            #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
                float3 towardLight = normalize(_LightPosition - output.positionWS);
            #else
                float3 towardLight = _LightDirection;
            #endif
            output.positionCS = ApplyShadowClamping(TransformWorldToHClip(
                ApplyShadowBias(output.positionWS, output.normalWS, towardLight)));
            return output;
        }

        half4 DepthFragment(Varyings input) : SV_Target
        {
            SampleBase(input);
            return 0;
        }

        half4 NormalsFragment(Varyings input, FRONT_FACE_TYPE face : FRONT_FACE_SEMANTIC) : SV_Target
        {
            SampleBase(input);
            half3 normal = normalize(input.normalWS) * IS_FRONT_VFACE(face, 1.0h, -1.0h);
            #if defined(_GBUFFER_NORMALS_OCT)
                return half4(PackFloat2To888(saturate(PackNormalOctQuadEncode(normal) * 0.5 + 0.5)), 0);
            #else
                return half4(normal, 0);
            #endif
        }
        ENDHLSL

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull [_M_CullMode]
            ZWrite On

            HLSLPROGRAM
            #pragma vertex SurfaceVertex
            #pragma fragment SurfaceFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fog
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull [_M_CullMode]
            ZWrite On
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex SurfaceVertex
            #pragma fragment DepthFragment
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode"="DepthNormalsOnly" }
            Cull [_M_CullMode]
            ZWrite On

            HLSLPROGRAM
            #pragma vertex SurfaceVertex
            #pragma fragment NormalsFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            Cull [_M_CullMode]
            ZWrite On
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex ShadowVertex
            #pragma fragment DepthFragment
            #pragma multi_compile_instancing
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            ENDHLSL
        }
    }
    FallBack Off
}
