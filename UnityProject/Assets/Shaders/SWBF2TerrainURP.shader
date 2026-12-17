Shader "SWBF2VR/TerrainURP"
{
    Properties
    {
        _LayerTextures ("Layer Textures (Array)", 2DArray) = "" {}
        _Splat0 ("Splat Map 0 (Layers 0-3)", 2D) = "red" {}
        _Splat1 ("Splat Map 1 (Layers 4-7)", 2D) = "black" {}
        _Splat2 ("Splat Map 2 (Layers 8-11)", 2D) = "black" {}
        _Splat3 ("Splat Map 3 (Layers 12-15)", 2D) = "black" {}
        _LayerCount ("Active Layer Count", Float) = 1
        _TileScale ("Detail Tile Scale", Float) = 0.08
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "Queue" = "Geometry-100"
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _SHADOWS_SOFT
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE2D_ARRAY(_LayerTextures);
            SAMPLER(sampler_LayerTextures);

            TEXTURE2D(_Splat0); SAMPLER(sampler_Splat0);
            TEXTURE2D(_Splat1); SAMPLER(sampler_Splat1);
            TEXTURE2D(_Splat2); SAMPLER(sampler_Splat2);
            TEXTURE2D(_Splat3); SAMPLER(sampler_Splat3);

            CBUFFER_START(UnityPerMaterial)
                float _LayerCount;
                float _TileScale;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                float2 uvSplat    : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS  : SV_POSITION;
                float3 positionWS  : TEXCOORD0;
                float3 normalWS    : TEXCOORD1;
                float2 uvSplat     : TEXCOORD2;
                float  fogFactor   : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                VertexPositionInputs posInputs = GetVertexPositionInputs(IN.positionOS.xyz);
                VertexNormalInputs normInputs = GetVertexNormalInputs(IN.normalOS);

                OUT.positionCS = posInputs.positionCS;
                OUT.positionWS = posInputs.positionWS;
                OUT.normalWS = normInputs.normalWS;
                OUT.uvSplat = IN.uvSplat;
                OUT.fogFactor = ComputeFogFactor(posInputs.positionCS.z);
                return OUT;
            }

            void AccumulateSplatGroup(float2 detailUV, float4 weights, int baseIdx, int maxLayers, inout half3 albedo, inout half weightSum)
            {
                half w[4] = { weights.r, weights.g, weights.b, weights.a };
                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    int idx = baseIdx + i;
                    if (idx < maxLayers && w[i] > 0.001h)
                    {
                        half3 sampleCol = SAMPLE_TEXTURE2D_ARRAY(_LayerTextures, sampler_LayerTextures, detailUV, idx).rgb;
                        albedo += sampleCol * w[i];
                        weightSum += w[i];
                    }
                }
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                float2 detailUV = IN.positionWS.xz * _TileScale;
                int maxLayers = (int)round(_LayerCount);

                half3 albedo = half3(0, 0, 0);
                half weightSum = 0;

                float4 s0 = SAMPLE_TEXTURE2D(_Splat0, sampler_Splat0, IN.uvSplat);
                AccumulateSplatGroup(detailUV, s0, 0, maxLayers, albedo, weightSum);

                if (maxLayers > 4)
                {
                    float4 s1 = SAMPLE_TEXTURE2D(_Splat1, sampler_Splat1, IN.uvSplat);
                    AccumulateSplatGroup(detailUV, s1, 4, maxLayers, albedo, weightSum);
                }
                if (maxLayers > 8)
                {
                    float4 s2 = SAMPLE_TEXTURE2D(_Splat2, sampler_Splat2, IN.uvSplat);
                    AccumulateSplatGroup(detailUV, s2, 8, maxLayers, albedo, weightSum);
                }
                if (maxLayers > 12)
                {
                    float4 s3 = SAMPLE_TEXTURE2D(_Splat3, sampler_Splat3, IN.uvSplat);
                    AccumulateSplatGroup(detailUV, s3, 12, maxLayers, albedo, weightSum);
                }

                if (weightSum > 0.001h)
                {
                    albedo /= weightSum;
                }
                else if (maxLayers > 0)
                {
                    albedo = SAMPLE_TEXTURE2D_ARRAY(_LayerTextures, sampler_LayerTextures, detailUV, 0).rgb;
                }
                else
                {
                    albedo = half3(0.55h, 0.50h, 0.42h);
                }

                half3 normalWS = normalize(IN.normalWS);
                float4 shadowCoord = TransformWorldToShadowCoord(IN.positionWS);
                Light mainLight = GetMainLight(shadowCoord);

                half ndotl = saturate(dot(normalWS, mainLight.direction));
                half3 diffuse = mainLight.color * (ndotl * mainLight.shadowAttenuation);
                half3 ambient = SampleSH(normalWS);

                half3 color = albedo * (diffuse + ambient);
                color = MixFog(color, IN.fogFactor);
                return half4(color, 1.0h);
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ShadowVert
            #pragma fragment ShadowFrag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS   : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings ShadowVert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                float3 posWS = TransformObjectToWorld(IN.positionOS.xyz);
                float3 normWS = TransformObjectToWorldNormal(IN.normalOS);
                OUT.positionCS = TransformWorldToHClip(ApplyShadowBias(posWS, normWS, _MainLightPosition.xyz));
                return OUT;
            }

            half4 ShadowFrag(Varyings IN) : SV_Target
            {
                return 0;
            }
            ENDHLSL
        }
    }
    Fallback "Universal Render Pipeline/Simple Lit"
}
