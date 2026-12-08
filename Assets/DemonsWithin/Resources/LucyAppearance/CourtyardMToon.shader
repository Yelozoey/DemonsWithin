Shader "DemonsWithin/Courtyard MToon"
{
    Properties
    {

        _AlphaMode ("alphaMode", Int) = 0
        _TransparentWithZWrite ("mtoon.transparentWithZWrite", Int) = 0
        _Cutoff ("alphaCutoff", Range(0, 1)) = 0.5
        _RenderQueueOffset ("mtoon.renderQueueOffsetNumber", Int) = 0
        _DoubleSided ("doubleSided", Int) = 0

        _Color ("pbrMetallicRoughness.baseColorFactor", Color) = (1, 1, 1, 1)
        _MainTex ("pbrMetallicRoughness.baseColorTexture", 2D) = "white" {}
        _ShadeColor ("mtoon.shadeColorFactor", Color) = (1, 1, 1, 1)
        _ShadeTex ("mtoon.shadeMultiplyTexture", 2D) = "white" {}
        [Normal] _BumpMap ("normalTexture", 2D) = "bump" {}
        _BumpScale ("normalTexture.scale", Float) = 1.0
        _ShadingShiftFactor ("mtoon.shadingShiftFactor", Range(-1, 1)) = -0.05
        _ShadingShiftTex ("mtoon.shadingShiftTexture", 2D) = "black" {}
        _ShadingShiftTexScale ("mtoon.shadingShiftTexture.scale", Float) = 1
        _ShadingToonyFactor ("mtoon.shadingToonyFactor", Range(0, 1)) = 0.95

        _GiEqualization ("mtoon.giEqualizationFactor", Range(0, 1)) = 0.9

        [HDR] _EmissionColor ("emissiveFactor", Color) = (0, 0, 0, 1)
        _EmissionMap ("emissiveTexture", 2D) = "white" {}

        _MatcapColor ("mtoon.matcapFactor", Color) = (0, 0, 0, 1)
        _MatcapTex ("mtoon.matcapTexture", 2D) = "black" {}
        _RimColor ("mtoon.parametricRimColorFactor", Color) = (0, 0, 0, 1)
        _RimFresnelPower ("mtoon.parametricRimFresnelPowerFactor", Range(0, 100)) = 5.0
        _RimLift ("mtoon.parametricRimLiftFactor", Range(0, 1)) = 0
        _RimTex ("mtoon.rimMultiplyTexture", 2D) = "white" {}
        _RimLightingMix ("mtoon.rimLightingMixFactor", Range(0, 1)) = 1

        _OutlineWidthMode ("mtoon.outlineWidthMode", Int) = 0
        [PowerSlider(2.2)] _OutlineWidth ("mtoon.outlineWidthFactor", Range(0, 0.05)) = 0
        _OutlineWidthTex ("mtoon.outlineWidthMultiplyTexture", 2D) = "white" {}
        _OutlineColor ("mtoon.outlineColorFactor", Color) = (0, 0, 0, 1)
        _OutlineLightingMix ("mtoon.outlineLightingMixFactor", Range(0, 1)) = 1

        _UvAnimMaskTex ("mtoon.uvAnimationMaskTexture", 2D) = "white" {}
        _UvAnimScrollXSpeed ("mtoon.uvAnimationScrollXSpeedFactor", Float) = 0
        _UvAnimScrollYSpeed ("mtoon.uvAnimationScrollYSpeedFactor", Float) = 0
        _UvAnimRotationSpeed ("mtoon.uvAnimationRotationSpeedFactor", Float) = 0

        _M_CullMode ("_CullMode", Float) = 2.0
        _M_SrcBlend ("_SrcBlend", Float) = 1.0
        _M_DstBlend ("_DstBlend", Float) = 0.0
        _M_ZWrite ("_ZWrite", Float) = 1.0
        _M_AlphaToMask ("_AlphaToMask", Float) = 0.0

        _M_DebugMode ("_DebugMode", Float) = 0.0

        _M_EditMode ("_EditMode", Float) = 0.0
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "UniversalMaterialType"="Lit" }

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode"="UniversalForward" }

            Cull [_M_CullMode]
            Blend [_M_SrcBlend] [_M_DstBlend]
            ZWrite [_M_ZWrite]
            ZTest LEqual
            BlendOp Add, Max
            AlphaToMask [_M_AlphaToMask]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex MToonVertex
            #pragma fragment MToonFragment
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #pragma multi_compile __ _ALPHATEST_ON _ALPHABLEND_ON
            #pragma multi_compile __ _NORMALMAP
            #pragma multi_compile __ _MTOON_EMISSIVEMAP
            #pragma multi_compile __ _MTOON_RIMMAP
            #pragma multi_compile __ _MTOON_PARAMETERMAP

            #define MTOON_URP
            #include "CourtyardLighting.hlsl"

            // Keep MToon's material, skinning, and alpha logic and supply the courtyard light to it.
            #define MToon_SampleSH MToon_SceneSH
            #include "Packages/com.vrmc.vrm/MToon10/Shaders/vrmc_materials_mtoon_render_pipeline.hlsl"
            #undef MToon_SampleSH
            #undef MTOON_LIGHT_DESCRIPTION
            #define MTOON_LIGHT_DESCRIPTION(input, atten, lightDir, lightColor) \
                const half3 lightDir = CourtyardKeyDirection; \
                const half3 lightColor = CourtyardKeyColor; \
                const half atten = 1.0h;

            half3 MToon_SampleSH(half3 normalWS)
            {
                return CourtyardAmbient(normalWS);
            }

            #include "Packages/com.vrmc.vrm/MToon10/Shaders/vrmc_materials_mtoon_forward_vertex.hlsl"
            #include "Packages/com.vrmc.vrm/MToon10/Shaders/vrmc_materials_mtoon_forward_fragment.hlsl"
            ENDHLSL
        }

        UsePass "VRM10/Universal Render Pipeline/MToon10/MToonOutline"
        UsePass "VRM10/Universal Render Pipeline/MToon10/DepthOnly"
        UsePass "VRM10/Universal Render Pipeline/MToon10/DepthNormals"
        UsePass "VRM10/Universal Render Pipeline/MToon10/ShadowCaster"
        UsePass "VRM10/Universal Render Pipeline/MToon10/XRMotionVectors"
    }
}
