Shader "DemonsWithin/Blood Moon Fighter"
{
    Properties
    {
        [MainTexture] _MainTex ("Base texture", 2D) = "white" {}
        [MainColor] _Color ("Base color", Color) = (1,1,1,1)
        _Cutoff ("Alpha cutoff", Range(0,1)) = .5
        [Normal] _BumpMap ("Surface normal", 2D) = "bump" {}
        _BumpScale ("Normal strength", Range(0,1)) = 0
        [Enum(Face,0,Skin,1,Hair,2,HairLining,3,Cloth,4,Boots,5)] _SurfaceKind ("Surface", Float) = 4
        _KeyDirection ("Character light direction", Vector) = (-.28,.76,-.59,0)
        _LitTint ("Light band linear tint", Vector) = (1,1,1,0)
        _ShadeTint ("Shadow band linear tint", Vector) = (1,1,1,0)
        _RimDirection ("Character rim direction", Vector) = (-.41,.29,.86,0)
        _CharacterRimTint ("Rim linear tint", Vector) = (1,1,1,0)
        _SkinLift ("Skin midtone lift", Range(0,1)) = 0
        [HideInInspector] _FaceArt ("Head-space shadow", Range(0,1)) = 0
        [HideInInspector] _FaceOrigin ("Eyes midpoint and scale", Vector) = (0,0,0,0)
        [HideInInspector] _FaceRight ("Face horizontal axis", Vector) = (1,0,0,0)
        [HideInInspector] _FaceUp ("Face vertical axis", Vector) = (0,1,0,0)
        [HideInInspector] _TorsoOrigin ("Hips and inverse torso length", Vector) = (0,0,0,0)
        [HideInInspector] _TorsoAxis ("Torso axis", Vector) = (0,1,0,0)
        [Enum(TextureOnly,0,Toon,1)] _ToonLighting ("Shading", Float) = 1
        _NormalSimplification ("Shading normal simplification", Range(0,1)) = .92
        _ClothShadowThreshold ("Cloth light threshold", Range(-.5,.5)) = .24
        _InkWidth ("Outline width at 1080p", Range(0,3)) = 1.23
        _InkColor ("Outline ink", Color) = (.087,.057,.082,1)
        [HideInInspector] _M_CullMode ("Cull", Float) = 2
        [HideInInspector] _ReflectionCull ("Reflection cull", Float) = 1
        [HideInInspector] _EdgeGroup ("Interior line ID", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="TransparentCutout" "Queue"="AlphaTest" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Blood Moon Lighting.hlsl"

        float4 _BloodMoonReflectionPlane;

        TEXTURE2D(_MainTex);
        SAMPLER(sampler_MainTex);
        TEXTURE2D(_BumpMap);
        SAMPLER(sampler_BumpMap);

        CBUFFER_START(UnityPerMaterial)
        float4 _MainTex_ST;
        half4 _Color;
        float4 _KeyDirection;
        half4 _LitTint;
        half4 _ShadeTint;
        half4 _RimDirection;
        half4 _CharacterRimTint;
        half _Cutoff;
        half _BumpScale;
        half _SurfaceKind;
        half _SkinLift;
        half _FaceArt;
        float4 _FaceOrigin;
        float4 _FaceRight;
        float4 _FaceUp;
        float4 _TorsoOrigin;
        float4 _TorsoAxis;
        half _ToonLighting;
        half _NormalSimplification;
        half _ClothShadowThreshold;
        half _InkWidth;
        half4 _InkColor;
        half _M_CullMode;
        half _ReflectionCull;
        half _EdgeGroup;
        CBUFFER_END

        struct Attributes
        {
            float3 positionOS : POSITION;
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
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings Vertex(Attributes input)
        {
            UNITY_SETUP_INSTANCE_ID(input);
            Varyings output;
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            VertexNormalInputs basis = GetVertexNormalInputs(input.normalOS,input.tangentOS);
            output.positionWS = TransformObjectToWorld(input.positionOS);
            output.positionCS = TransformWorldToHClip(output.positionWS);
            output.normalWS = basis.normalWS;
            output.tangentWS = half4(basis.tangentWS,input.tangentOS.w * GetOddNegativeScale());
            output.uv = TRANSFORM_TEX(input.uv,_MainTex);
            return output;
        }

        half4 SampleBase(Varyings input)
        {
            half4 color = SAMPLE_TEXTURE2D(_MainTex,sampler_MainTex,input.uv) * _Color;
            clip(color.a - _Cutoff);
            return color;
        }

        half3 Bands(half ndl, half3 shade, half3 mid, half3 lit, half2 shadowEdge, half2 litEdge)
        {
            half3 bands = lerp(shade,mid,smoothstep(shadowEdge.x,shadowEdge.y,ndl));
            return lerp(bands,lit,smoothstep(litEdge.x,litEdge.y,ndl));
        }

        half3 TorsoShadingNormal(float3 position, half3 meshNormal)
        {
            if (_TorsoOrigin.w <= 0)
                return meshNormal;

            float3 axis = _TorsoAxis.xyz;
            float3 local = (position - _TorsoOrigin.xyz) * _TorsoOrigin.w;
            float height = dot(local,axis);
            float3 radial = local - axis * height;
            float radius = length(radial);
            half3 broad = SafeNormalize(radial + axis * dot(meshNormal,axis) * radius * .30);
            // Blend back to the mesh on sleeves, hems and surfaces facing into the body.
            half weight = smoothstep(.09,.29,radius) * (1 - smoothstep(.72,1.20,radius));
            weight *= 1 - smoothstep(.65,1.14,height);
            weight *= smoothstep(.14,.64,dot(meshNormal,broad));
            return SafeNormalize(lerp(meshNormal,broad,weight * _NormalSimplification));
        }

        half FaceShade(float3 position, half3 key, half3 meshNormal)
        {
            float3 right = _FaceRight.xyz;
            float3 up = _FaceUp.xyz;
            float3 forward = cross(right,up);
            float3 local = (position - _FaceOrigin.xyz) * _FaceOrigin.w;
            float x = dot(local,right);
            float y = dot(local,up);
            float front = dot(local,forward);
            half cheekSurface = smoothstep(-.56,.06,front);
            // Approximate a smooth face across the nose and mouth for diffuse shading.
            half faceBlend = cheekSurface * _NormalSimplification;
            float3 broad = SafeNormalize(forward + right * clamp(x * .57,-.78,.78) + up * .08);
            half3 shadeNormal = SafeNormalize(lerp(meshNormal,broad,faceBlend));

            // Move the cheek boundary with the light's azimuth in head space.
            float3 horizontalKey = SafeNormalize(key - up * dot(key,up));
            float frontKey = dot(horizontalKey,forward);
            float sideKey = dot(key,right);
            float sideAmount = 1 - smoothstep(-.25,.85,frontKey);
            float shadowSide = sideKey < 0 ? x : -x;
            float cheek = lerp(.86,.16,sideAmount) + .085*y + .13*(y+.20)*(y+.20);
            float distanceToCheek = shadowSide - cheek;
            float feather = max(.045,.65*fwidth(distanceToCheek));
            half side = smoothstep(-feather,feather,distanceToCheek) * smoothstep(.05,.24,abs(sideKey));

            half fringe = smoothstep(.25,.58,y) * (1 - smoothstep(.48,.79,abs(x))) * cheekSurface;
            half shaped = max(side*.74,fringe*.54) * _NormalSimplification;
            half incidence = dot(shadeNormal,key);
            half form = (1 - smoothstep(-.19,.24,incidence)) * lerp(.77,.28,faceBlend);
            return max(shaped,form);
        }

        half3 HairLighting(Varyings input, half3 pigment, half3 meshNormal, half3 tangent, half3 key, half3 view)
        {
            half ndl = dot(meshNormal,key);
            half3 lit = pigment * half3(1.01,.93,1.01) * _LitTint.rgb;
            half3 shade = pigment * half3(.48,.37,.53) * _ShadeTint.rgb;
            half coverage = smoothstep(-.13,-.07,ndl);
            half3 color = lerp(shade,lit,coverage);
            if (_SurfaceKind > 2.5h)
                return color * .74h;

            // The broad band follows card tangents, with a weak view term for stable posing.
            half3 strand = SafeNormalize(cross(meshNormal,tangent)) * input.tangentWS.w;
            half3 shine = SafeNormalize(key + view*.19h);
            half angle = abs(dot(SafeNormalize(strand + meshNormal*.34h),shine));
            half feather = clamp(fwidth(angle)*.68h,.024h,.09h);
            half band = (1 - smoothstep(.14h-feather,.14h+feather,angle)) * smoothstep(-.07,.27,ndl);
            half3 lighter = min(lit + half3(.092,.051,.110),half3(1.06,.96,1.06));
            return lerp(color,max(color,lighter),band * .63h);
        }

        half3 SimplifyClothPigment(half3 pigment)
        {
            // Preserve the hue from the source. Group similar values to reduce its baked gradients.
            half value = max(pigment.r,max(pigment.g,pigment.b));
            half level = sqrt(value) * 7;
            half feather = clamp(fwidth(level)*.74h,.085h,.23h);
            half rounded = floor(level) + smoothstep(.5h-feather,.5h+feather,frac(level));
            half target = rounded / 7;
            half gain = clamp(target * target / max(value,.015h),.86h,1.13h);
            return pigment * lerp(1,gain,.66h);
        }

        half4 ShadeFighter(Varyings input, half faceSign, half3 view)
        {
            UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
            half4 surface = SampleBase(input);
            half3 pigment = surface.rgb;
            if (_ToonLighting < .5h)
                return half4(pigment,1);

            half3 meshNormal = NormalizeNormalPerPixel(input.normalWS) * faceSign;
            half3 tangent = SafeNormalize(input.tangentWS.xyz);
            half3 key = SafeNormalize(_KeyDirection.xyz);
            half3 normal = meshNormal;
            if (_BumpScale > 0)
            {
                half3 bump = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap,sampler_BumpMap,input.uv),_BumpScale);
                half3 bitangent = cross(meshNormal,tangent) * input.tangentWS.w;
                normal = NormalizeNormalPerPixel(bump.x * tangent + bump.y * bitangent + bump.z * meshNormal);
            }
            if (_SurfaceKind > 3.5h && _SurfaceKind < 4.5h)
                normal = TorsoShadingNormal(input.positionWS,normal);
            half ndl = dot(normal,key);
            half3 color;

            if (_SurfaceKind < .5h && _FaceArt > 0)
            {
                half shade = FaceShade(input.positionWS,key,meshNormal);
                half3 lit = half3(1.03,.965,.925) * _LitTint.rgb;
                half3 dark = (half3(.71,.52,.58) + _SkinLift) * _ShadeTint.rgb;
                color = pigment * lerp(lit,dark,shade);
            }
            else if (_SurfaceKind < 1.5h)
            {
                half3 dark = (half3(.62,.42,.47) + _SkinLift) * _ShadeTint.rgb;
                half3 middle = half3(.92,.78,.79) * lerp(_ShadeTint.rgb,_LitTint.rgb,.60h);
                color = pigment * Bands(ndl,dark,middle,half3(1.05,.94,.89)*_LitTint.rgb,
                    half2(-.14,-.059),half2(.42,.52));
            }
            else if (_SurfaceKind < 3.5h)
            {
                color = HairLighting(input,pigment,meshNormal,tangent,key,view);
            }
            else
            {
                half edge = clamp(fwidth(ndl)*.62h,.017h,.065h);
                bool cloth = _SurfaceKind < 4.5h;
                half threshold = cloth ? _ClothShadowThreshold : -.11h;
                half areaLit = smoothstep(threshold-edge,threshold+edge,ndl);
                half3 baseColor = cloth ? SimplifyClothPigment(pigment) : pigment;
                half3 lit = baseColor * half3(1.04,.90,.92) * _LitTint.rgb;
                half3 shade = baseColor * half3(.60,.43,.54) * _ShadeTint.rgb;
                color = lerp(shade,lit,areaLit);
                if (_SurfaceKind > 4.5h)
                {
                    half glint = smoothstep(.89,.948,dot(normal,SafeNormalize(view + key)));
                    color += (pigment*.10h + half3(.028,.014,.025)) * glint;
                }
            }

            half rimSide = smoothstep(-.18,.70,dot(meshNormal,_RimDirection.xyz));
            half glancing = 1-saturate(dot(meshNormal,view));
            half rim = smoothstep(.54,.89,glancing)*rimSide;
            half cool = smoothstep(.65,.96,glancing) *
                smoothstep(.13,.68,dot(meshNormal,half3(.44,.36,-.81)));
            half rimWeight = _SurfaceKind < 1.5h ? .53h : _SurfaceKind < 3.5h ? 1.06h : .88h;
            half3 rimColor = min(pigment*.29h + half3(.247,.099,.081),half3(.57,.34,.28));
            color += (rimColor * _CharacterRimTint.rgb * rim + cool*half3(.074,.124,.224)) * rimWeight;
            color += DuelBounce(input.positionWS,meshNormal) * (pigment*.49h+.26h);

            float2 ground = input.positionWS.xz;
            half ember = exp2(-4.4 * BloodMoonSigilDistance(ground)) *
                exp2(-2.55 * max(0,input.positionWS.y - .13)) *
                smoothstep(-.13,.80,dot(normal,half3(0,-1,0)));
            color += (pigment*.12h + half3(.09,.028,.009)) * ember * BloodMoonPulse(length(ground));
            // Hair-card alpha is already painted into the source texture.
            if (_SurfaceKind > 1.5h && _SurfaceKind < 3.5h && _InkWidth > 0)
            {
                half coverage = 1 - smoothstep(_Cutoff,_Cutoff + clamp(fwidth(surface.a)*.61,.024,.27),surface.a);
                color = lerp(color,_InkColor.rgb,coverage * .59h);
            }
            return half4(color,1);
        }

        half4 Fragment(Varyings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
        {
            return ShadeFighter(input, IS_FRONT_VFACE(facing,1,-1), GetWorldSpaceNormalizeViewDir(input.positionWS));
        }

        Varyings ReflectionVertex(Attributes input)
        {
            Varyings output = Vertex(input);
            float3 mirrored = output.positionWS;
            mirrored.y = _BloodMoonReflectionPlane.x * 2 - mirrored.y;
            output.positionCS = TransformWorldToHClip(mirrored);
            return output;
        }

        half4 ReflectionFragment(Varyings input, FRONT_FACE_TYPE facing : FRONT_FACE_SEMANTIC) : SV_Target
        {
            float height = input.positionWS.y - _BloodMoonReflectionPlane.x;
            clip(height + .008);
            float3 eye = GetCameraPositionWS();
            eye.y = _BloodMoonReflectionPlane.x * 2 - eye.y;
            half4 color = ShadeFighter(input, IS_FRONT_VFACE(facing,-1,1), SafeNormalize(eye - input.positionWS));
            color.a = exp2(-.56 * max(0,height));
            // Store premultiplied color so the stone can blur the edges without black fringes.
            color.rgb *= color.a;
            return color;
        }

        Varyings OutlineVertex(Attributes input)
        {
            Varyings output = Vertex(input);
            float3 normalVS = TransformWorldToViewDir(output.normalWS);
            float2 offset = normalVS.xy / max(.22,length(normalVS.xy));
            // The actor's distance affects coverage; the line thickness scales with render height.
            bool hair = _SurfaceKind > 1.5h && _SurfaceKind < 3.5h;
            float scale = _SurfaceKind < 1.5h ? .73 : (hair ? .54 : 1.0);
            float width = _InkWidth * scale * _ScaledScreenParams.y / 1080;
            output.positionCS.xy += offset * (2 * width / _ScaledScreenParams.xy) * output.positionCS.w;
            // Keep strokes behind the hair cards and away from overlapping folds and fingers.
            float bias = hair ? .012 : .004;
            float4 away = TransformWorldToHClip(output.positionWS - GetWorldSpaceNormalizeViewDir(output.positionWS) * bias);
            output.positionCS.z = away.z / away.w * output.positionCS.w;
            return output;
        }

        half4 OutlineFragment(Varyings input) : SV_Target
        {
            clip(_InkWidth - .001);
            half3 pigment = SampleBase(input).rgb;
            bool hair = _SurfaceKind > 1.5h && _SurfaceKind < 3.5h;
            return half4(lerp(_InkColor.rgb,pigment * .105h,hair ? .34h : .18h),1);
        }

        float2 EdgeData(Varyings input) : SV_Target
        {
            SampleBase(input);
            clip(_EdgeGroup - .5);
            return float2(_EdgeGroup,-TransformWorldToView(input.positionWS).z);
        }

        half4 Depth(Varyings input) : SV_Target
        {
            SampleBase(input);
            return 0;
        }
        ENDHLSL

        Pass
        {
            Name "Fighter bands"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull [_M_CullMode]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "Fighter outline"
            Tags { "LightMode"="BloodMoonOutline" }
            Cull Front
            ZWrite Off
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex OutlineVertex
            #pragma fragment OutlineFragment
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "Fighter reflection"
            Tags { "LightMode"="BloodMoonReflection" }
            Cull [_ReflectionCull]

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ReflectionVertex
            #pragma fragment ReflectionFragment
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "Fighter edge data"
            Tags { "LightMode"="BloodMoonEdgeData" }
            Cull [_M_CullMode]
            ZWrite Off
            ZTest LEqual

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma fragment EdgeData
            #pragma multi_compile_instancing
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode"="DepthOnly" }
            Cull [_M_CullMode]
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma fragment Depth
            #pragma multi_compile_instancing
            ENDHLSL
        }
    }
}
