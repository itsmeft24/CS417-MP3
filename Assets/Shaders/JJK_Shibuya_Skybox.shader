Shader "Skybox/JJK_Shibuya_Night"
{
    Properties
    {
        [Header(Sky Gradient)]
        _TopColor ("Top Color", Color) = (0.000711, 0.001665, 0.003, 1)
        _SkyColor ("Sky Color", Color) = (0.00375, 0.004013, 0.005, 1)
        _MiddleColor ("Middle Color", Color) = (0.086456, 0.1, 0.092099, 1)
        _HorizonColor ("Horizon Color", Color) = (0.041667, 0.041124, 0.039497, 1)
        _OverallColor ("Overall Color", Color) = (1, 1, 1, 1)
        _TopVolume ("Top Volume", Range(0.01, 2.0)) = 0.3
        _MiddleVolume ("Middle Volume", Range(0.01, 2.0)) = 0.4
        _HorizonFalloff ("Horizon Falloff", Range(0.5, 40.0)) = 20.0
        _HorizonPower ("Horizon Power", Range(0.0, 4.0)) = 0.5

        [Header(Clouds)]
        _CloudTex ("Cloud Texture (T_VB_010_Sky)", 2D) = "black" {}
        _CloudColor01 ("Cloud Color 01", Color) = (0.0, 0.0, 0.0, 1)
        _CloudColor02 ("Cloud Color 02", Color) = (0.02832, 0.031074, 0.046875, 1)
        _CloudColor03 ("Cloud Color 03", Color) = (0.030436, 0.03125, 0.027181, 1)
        _CloudColor04 ("Cloud Color 04", Color) = (0.004136, 0.002658, 0.005208, 1)
        _CloudOpacity ("Cloud Opacity", Range(0.0, 2.0)) = 1.0
        _CloudSpeed01 ("Cloud Speed 01", Float) = 7.0
        _CloudSpeed02 ("Cloud Speed 02", Float) = 3.0
        _NoisePower01 ("Noise Power 01", Range(0.0, 2.0)) = 0.4
        _NoisePower02 ("Noise Power 02", Range(0.0, 2.0)) = 0.16

        [Header(Moon)]
        _MoonTex ("Moon Texture (T_Moon_Light)", 2D) = "black" {}
        _MoonDirection ("Moon Direction", Vector) = (-0.032, 0.495, -0.868, 0)
        _MoonColor ("Moon Color", Color) = (0.015228, 0.019766, 0.036458, 1)
        _MoonCloudColor ("Moon Cloud Color", Color) = (0.015124, 0.016181, 0.020833, 1)
        _MoonBrightness ("Moon Brightness", Range(0.0, 30.0)) = 10.0
        _MoonLightPower ("Moon Light Power", Range(0.001, 2.0)) = 0.032
        _MoonLightScale ("Moon Light Scale", Range(0.1, 10.0)) = 1.04
        _MoonCloudPower ("Moon Cloud Power", Range(0.1, 20.0)) = 7.8239
        _MoonCloudScale ("Moon Cloud Scale", Range(0.1, 30.0)) = 16.5292

        [Header(Global Controls)]
        _Rotation ("Sky Rotation (Degrees)", Range(0, 360)) = 0.0
        _Exposure ("Exposure", Range(0.1, 8.0)) = 1.5
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Background"
            "RenderType" = "Background"
            "PreviewType" = "Skybox"
            "RenderPipeline" = "UniversalPipeline"
        }

        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _TopColor;
                half4 _SkyColor;
                half4 _MiddleColor;
                half4 _HorizonColor;
                half4 _OverallColor;
                half _TopVolume;
                half _MiddleVolume;
                half _HorizonFalloff;
                half _HorizonPower;

                float4 _CloudTex_ST;
                half4 _CloudColor01;
                half4 _CloudColor02;
                half4 _CloudColor03;
                half4 _CloudColor04;
                half _CloudOpacity;
                half _CloudSpeed01;
                half _CloudSpeed02;
                half _NoisePower01;
                half _NoisePower02;

                float4 _MoonTex_ST;
                float4 _MoonDirection;
                half4 _MoonColor;
                half4 _MoonCloudColor;
                half _MoonBrightness;
                half _MoonLightPower;
                half _MoonLightScale;
                half _MoonCloudPower;
                half _MoonCloudScale;

                half _Rotation;
                half _Exposure;
            CBUFFER_END

            TEXTURE2D(_CloudTex);
            SAMPLER(sampler_CloudTex);

            TEXTURE2D(_MoonTex);
            SAMPLER(sampler_MoonTex);

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 dir : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float3 RotateAroundY(float3 v, float degrees)
            {
                float rad = radians(degrees);
                float s, c;
                sincos(rad, s, c);
                return float3(v.x * c - v.z * s, v.y, v.x * s + v.z * c);
            }

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.dir = input.positionOS.xyz;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 dir = normalize(RotateAroundY(input.dir, _Rotation));
                float up = dir.y;
                float upClamped = saturate(up);

                // 1. Base Sky Vertical Gradient (Horizon -> Middle -> Sky -> Top)
                half horizonBand = pow(1.0h - upClamped, max(0.5h, _HorizonFalloff)) * _HorizonPower;
                half midFactor = saturate(upClamped / max(0.01h, _MiddleVolume));
                half topFactor = saturate((upClamped - _MiddleVolume) / max(0.01h, 1.0h - _MiddleVolume));
                topFactor = pow(topFactor, max(0.05h, 1.0h - _TopVolume));

                half3 skyCol = lerp(_MiddleColor.rgb, _SkyColor.rgb, midFactor);
                skyCol = lerp(skyCol, _TopColor.rgb, topFactor);
                skyCol = lerp(skyCol, _HorizonColor.rgb, saturate(horizonBand));

                // Below horizon: darken smoothly toward ground haze
                if (up < 0.0)
                {
                    half belowFactor = saturate(-up * 4.0h);
                    skyCol = lerp(_HorizonColor.rgb * 0.65h, _TopColor.rgb * 0.5h, belowFactor);
                }

                // 2. Dome Cloud Projection (dual-layer scrolling T_VB_010_Sky)
                float2 domeUV = dir.xz / (max(upClamped, 0.05) + 0.35);
                float t = _Time.y * 0.0005;

                float2 uv1 = domeUV * 0.45 + float2(t * _CloudSpeed01, t * _CloudSpeed01 * 0.35);
                float2 uv2 = domeUV * 0.85 - float2(t * _CloudSpeed02 * 0.6, t * _CloudSpeed02);

                half4 cloud1 = SAMPLE_TEXTURE2D(_CloudTex, sampler_CloudTex, uv1);
                half4 cloud2 = SAMPLE_TEXTURE2D(_CloudTex, sampler_CloudTex, uv2);

                half cloudMask1 = saturate(cloud1.r * _NoisePower01 + cloud1.g * _NoisePower02);
                half cloudMask2 = saturate(cloud2.r * _NoisePower01 + cloud2.b * _NoisePower02);
                half cloudDensity = saturate((cloudMask1 + cloudMask2) * _CloudOpacity);

                // Fade clouds softly toward the horizon
                half horizonFade = smoothstep(0.0, 0.18, up);
                cloudDensity *= horizonFade;

                half3 cloudTint = lerp(_CloudColor04.rgb, _CloudColor02.rgb, cloudMask1);
                cloudTint = lerp(cloudTint, _CloudColor03.rgb, cloudMask2);
                cloudTint = lerp(_CloudColor01.rgb, cloudTint, saturate(cloudMask1 + cloudMask2));

                // 3. Moon & Moon-Lit Cloud Glow
                float3 moonDir = normalize(_MoonDirection.xyz);
                float moonDot = saturate(dot(dir, moonDir));

                // Soft atmospheric halo around moon
                half moonHalo = pow(moonDot, max(1.0h, _MoonCloudPower * 2.0h)) * _MoonCloudScale * 0.08h;
                half3 moonCloudGlow = _MoonCloudColor.rgb * moonHalo * (0.35h + cloudDensity * 1.5h);

                // Moon disc / billboard projection using T_Moon_Light
                float3 moonRight = normalize(cross(float3(0, 1, 0), moonDir));
                float3 moonUp = cross(moonDir, moonRight);
                float2 moonLocal = float2(dot(dir - moonDir, moonRight), dot(dir - moonDir, moonUp));
                float moonRadius = max(0.02, 0.065 * _MoonLightScale);
                float2 moonUV = moonLocal / (moonRadius * 2.0) + 0.5;

                half3 moonCol = half3(0, 0, 0);
                if (moonDot > 0.85 && moonUV.x >= 0.0 && moonUV.x <= 1.0 && moonUV.y >= 0.0 && moonUV.y <= 1.0)
                {
                    half4 moonTex = SAMPLE_TEXTURE2D(_MoonTex, sampler_MoonTex, moonUV);
                    moonCol = moonTex.rgb * _MoonColor.rgb * _MoonBrightness * (1.0h + _MoonLightPower * 10.0h);
                }

                // Combine sky, clouds, moon glow, and moon
                half3 finalCol = lerp(skyCol, cloudTint, cloudDensity * 0.85h);
                finalCol += moonCloudGlow + moonCol;
                finalCol *= _OverallColor.rgb * _Exposure;

                return half4(finalCol, 1.0h);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
