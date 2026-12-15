// A strand of wind for LineRenderers (OrbObjectHighlighter): the thin, fibrous streams a topic's color drifts in from
// the orb to an object and back, like a draft carrying ink. Across its width it is a soft glow with a faint core;
// along its length fine streaks flow through it (in the direction _FlowDir says) and it fades out at both ends, so it
// never shows a hard head or tail. Its color is the LineRenderer's color.
Shader "CART/Wind"
{
    Properties
    {
        _Intensity ("Color Brightness", Float) = 1.25
        _Core ("Core", Range(0, 1)) = 0.2
        _Falloff ("Glow Falloff", Range(0.5, 4)) = 1.4
        _StreakScale ("Streaks Along", Float) = 9
        _StreakSpeed ("Streak Speed", Float) = 1.6
        _StreakAmount ("Streak Contrast", Range(0, 1)) = 0.7
        _EndFade ("End Fade (share of length)", Range(0.01, 0.5)) = 0.3
        _Seed ("Seed", Float) = 0
        _FlowDir ("Flow Direction (+1 out, -1 back)", Float) = 1
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent+10" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "Wind"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _Intensity;
                float _Core;
                float _Falloff;
                float _StreakScale;
                float _StreakSpeed;
                float _StreakAmount;
                float _EndFade;
                float _Seed;
                float _FlowDir;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float Hash(float2 p)
            {
                p = frac(p * float2(123.34, 456.21));
                p += dot(p, p + 45.32);
                return frac(p.x * p.y);
            }

            float Noise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                float2 u = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(Hash(i), Hash(i + float2(1, 0)), u.x),
                            lerp(Hash(i + float2(0, 1)), Hash(i + float2(1, 1)), u.x), u.y);
            }

            Varyings vert (Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.color = v.color;
                o.uv = v.uv;
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float along = i.uv.x;                              // 0..1 along the strand
                float across = i.uv.y * 2.0 - 1.0;                 // -1..1 across it

                // Fibres: noise stretched along the strand, flowing through it, a little different across its width.
                float t = _Time.y * _StreakSpeed * _FlowDir;
                float2 q = float2(along * _StreakScale - t, across * 2.2 + _Seed * 7.13);
                float fibres = Noise(q) * 0.65 + Noise(q * float2(2.3, 1.7) + 3.1) * 0.35;
                float streaks = lerp(1.0, 0.35 + 1.1 * fibres, _StreakAmount);

                // The edge of the strand wavers a little with the fibres, so it reads as air rather than a tube.
                float edge = abs(across) * (0.85 + 0.3 * fibres);
                float glow = pow(saturate(1.0 - edge), _Falloff);
                float core = pow(saturate(1.0 - edge), 6.0) * _Core;

                float ends = smoothstep(0.0, _EndFade, along) * smoothstep(1.0, 1.0 - _EndFade, along);
                float3 color = i.color.rgb * _Intensity + core * 0.6;
                return half4(color, saturate(i.color.a * (glow + core) * streaks * ends));
            }
            ENDHLSL
        }
    }
}
