// An object fading out or in (ObjectTweener). It is lit exactly like URP's Lit (the same PBR lighting, with the
// object's own color, metallic and smoothness), so nothing changes when the object switches to it. As Fade goes from 0
// to 1 it thins away from the top down in soft, drifting wisps, like mist lifting; fading in, it gathers from the bottom
// up. A faint glow follows the front while it moves and is gone at both ends, so the start and end are seamless.
Shader "CART/ObjectFade"
{
    Properties
    {
        _BaseColor ("Color", Color) = (0.5, 0.5, 0.5, 1)
        _Metallic ("Metallic", Range(0, 1)) = 0
        _Smoothness ("Smoothness", Range(0, 1)) = 0.5
        _Fade ("Fade (0 = solid, 1 = gone)", Range(0, 1)) = 0
        _EdgeColor ("Edge Glow Color", Color) = (0.7, 0.7, 0.72, 1)
        _EdgeGlow ("Edge Glow", Range(0, 3)) = 0.6
        _NoiseScale ("Wisp Scale (per metre)", Float) = 30
        _Softness ("Front Softness", Range(0.05, 1)) = 0.35
        _Directional ("Top-down Share", Range(0, 1)) = 0.45
        _HeightRange ("Height Range (world min y, max y)", Vector) = (0, 1, 0, 0)
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "ObjectFade"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite On
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/SurfaceData.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float _Metallic;
                float _Smoothness;
                float _Fade;
                float4 _EdgeColor;
                float _EdgeGlow;
                float _NoiseScale;
                float _Softness;
                float _Directional;
                float4 _HeightRange;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float Hash(float3 p)
            {
                p = frac(p * 0.3183099 + 0.1);
                p *= 17.0;
                return frac(p.x * p.y * p.z * (p.x + p.y + p.z));
            }

            float Noise(float3 p)
            {
                float3 i = floor(p);
                float3 f = frac(p);
                float3 u = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(lerp(Hash(i), Hash(i + float3(1, 0, 0)), u.x),
                                 lerp(Hash(i + float3(0, 1, 0)), Hash(i + float3(1, 1, 0)), u.x), u.y),
                            lerp(lerp(Hash(i + float3(0, 0, 1)), Hash(i + float3(1, 0, 1)), u.x),
                                 lerp(Hash(i + float3(0, 1, 1)), Hash(i + float3(1, 1, 1)), u.x), u.y), u.z);
            }

            Varyings vert (Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.posWS = TransformObjectToWorld(v.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.positionCS = TransformWorldToHClip(o.posWS);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                // Where the object is still there: soft wisps drifting upward, mixed with the height, so it thins from
                // the top down (and, fading in, gathers from the bottom up).
                float t = _Time.y * 0.35;
                float3 p = i.posWS * _NoiseScale;
                float wisp = Noise(p + float3(0, -t * 2.5, 0)) * 0.6 + Noise(p * 2.2 + float3(7.1, -t * 4.0, 3.3)) * 0.4;
                float height = saturate((i.posWS.y - _HeightRange.x) / max(_HeightRange.y - _HeightRange.x, 1e-4));
                float value = lerp(wisp, 1.0 - height, _Directional);

                // The front sweeps from below every value (0: all solid) to above every value (1: all gone).
                float threshold = _Fade * (1.0 + _Softness) - _Softness;
                float alpha = smoothstep(threshold, threshold + _Softness, value);
                alpha *= 1.0 - 0.3 * _Fade;   // and the whole object a little lighter as it goes

                // A faint glow along the front, only while it moves (none at the start or the end).
                float band = 1.0 - saturate(abs(value - (threshold + _Softness * 0.35)) / (_Softness * 0.35));
                float edge = band * band * sin(PI * saturate(_Fade)) * _EdgeGlow;

                // Lit like URP's Lit.
                float3 n = normalize(i.normalWS);
                InputData inputData = (InputData)0;
                inputData.positionWS = i.posWS;
                inputData.positionCS = i.positionCS;
                inputData.normalWS = n;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.posWS);
                inputData.shadowCoord = TransformWorldToShadowCoord(i.posWS);
                inputData.bakedGI = SampleSH(n);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
                inputData.shadowMask = half4(1, 1, 1, 1);

                SurfaceData surface = (SurfaceData)0;
                surface.albedo = _BaseColor.rgb;
                surface.metallic = _Metallic;
                surface.smoothness = _Smoothness;
                surface.occlusion = 1.0;
                surface.alpha = 1.0;
                surface.emission = _EdgeColor.rgb * edge;

                half4 lit = UniversalFragmentPBR(inputData, surface);
                return half4(lit.rgb, saturate(alpha * _BaseColor.a + edge * 0.3 * alpha));
            }
            ENDHLSL
        }
    }
}
