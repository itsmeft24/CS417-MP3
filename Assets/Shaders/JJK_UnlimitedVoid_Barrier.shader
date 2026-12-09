Shader "JJK/UnlimitedVoidBarrier"
{
    Properties
    {
        _NebulaTex ("Space Nebula (Equirectangular)", 2D) = "black" {}
        _ExpandCircleTex ("Expanding White Circle Texture", 2D) = "white" {}
        _WhiteColor ("Engulf White Color", Color) = (1.6, 1.7, 2.0, 1.0)
        _NebulaTint ("Nebula Tint", Color) = (1, 1, 1, 1)
        _OriginDir ("Expansion Origin Direction (Object Space)", Vector) = (-1, 0, 0, 0)
        _ExpandProgress ("White Expansion Progress (0..1)", Range(0, 1)) = 0
        _ExpandEdgeSoftness ("Expansion Edge Softness", Range(0.005, 0.25)) = 0.045
        _NebulaFade ("White-to-Nebula Fade (0..1)", Range(0, 1)) = 0
        _ScrollOffset ("Nebula Horizontal Scroll Offset", Float) = 0
        _OverallAlpha ("Overall Alpha Multiplier", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent-10"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "UnlimitedVoidBarrierPass"
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Front

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 dirOS      : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            TEXTURE2D(_NebulaTex);
            SAMPLER(sampler_NebulaTex);
            TEXTURE2D(_ExpandCircleTex);
            SAMPLER(sampler_ExpandCircleTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _WhiteColor;
                float4 _NebulaTint;
                float4 _OriginDir;
                float _ExpandProgress;
                float _ExpandEdgeSoftness;
                float _NebulaFade;
                float _ScrollOffset;
                float _OverallAlpha;
            CBUFFER_END

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_TRANSFER_INSTANCE_ID(IN, OUT);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                OUT.positionCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.dirOS = IN.positionOS.xyz;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                if (_ExpandProgress <= 0.0001 || _OverallAlpha <= 0.0001)
                    return half4(0, 0, 0, 0);

                float3 dir = normalize(IN.dirOS);
                float3 originDir = normalize(_OriginDir.xyz);

                // Angular distance from origin pole behind CasterAnchor, normalized to [0, 1]
                float cosAngle = clamp(dot(dir, originDir), -1.0, 1.0);
                float angularDist = acos(cosAngle) / PI;

                // Expanding circular wave that engulfs the entire sphere as _ExpandProgress -> 1
                float radius = _ExpandProgress * (1.0 + _ExpandEdgeSoftness * 2.0);
                float circleMask = smoothstep(radius + _ExpandEdgeSoftness, radius - _ExpandEdgeSoftness, angularDist);

                // Sample subtle white circular texture near the expanding front so it reads as a crisp luminous circle
                float3 refUp = abs(originDir.y) > 0.9 ? float3(1, 0, 0) : float3(0, 1, 0);
                float3 tangentU = normalize(cross(refUp, originDir));
                float3 tangentV = cross(originDir, tangentU);
                float normR = (radius > 0.0001) ? (angularDist / max(radius, 0.001)) : 2.0;
                float2 planeProj = float2(dot(dir, tangentU), dot(dir, tangentV));
                float projLen = length(planeProj);
                float2 circleUV = (projLen > 0.0001)
                    ? (0.5 + (planeProj / projLen) * (normR * 0.5))
                    : float2(0.5, 0.5);
                half4 circleSample = SAMPLE_TEXTURE2D(_ExpandCircleTex, sampler_ExpandCircleTex, circleUV);
                // Keep interior solid glowing white while giving the expanding rim a subtle textured edge
                float rimBoost = saturate(circleSample.r * 0.35 + 0.65);
                half3 whiteCol = _WhiteColor.rgb * lerp(rimBoost, 1.0, smoothstep(0.65, 1.0, _ExpandProgress));

                // Equirectangular spherical UVs for SpaceNebula.jpg, scrolling left-to-right
                float u = atan2(dir.z, dir.x) / (2.0 * PI) + 0.5 + _ScrollOffset;
                float v = asin(clamp(dir.y, -1.0, 1.0)) / PI + 0.5;
                half3 nebulaCol = SAMPLE_TEXTURE2D(_NebulaTex, sampler_NebulaTex, float2(u, v)).rgb * _NebulaTint.rgb;

                half3 finalRGB = lerp(whiteCol, nebulaCol, saturate(_NebulaFade));
                half finalAlpha = saturate(circleMask) * saturate(_OverallAlpha);

                return half4(finalRGB, finalAlpha);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
