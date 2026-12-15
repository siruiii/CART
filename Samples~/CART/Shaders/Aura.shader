// A soft, flowing colored aura around an object (OrbObjectHighlighter), in the agent orb's style: drawn on a slightly
// larger copy of the object's mesh, it glows toward the silhouette and along the box's edges (a soft outline), tints
// the faces faintly, and is always in motion: slow currents of color drift up and around through it, the outline
// thickens and thins as they pass, like ink moving in water. It spreads over the object from a point (where the wind
// arrived), with a wispy, uneven front, so the color seems to seep in.
Shader "CART/Aura"
{
    Properties
    {
        _Color ("Color (a = strength)", Color) = (1, 1, 1, 1)
        _RimPower ("Rim Falloff", Range(0.5, 6)) = 2.2
        _Fill ("Face Tint", Range(0, 1)) = 0.12
        _Pulse ("Pulse", Range(0, 1)) = 0.5
        _EdgeGlow ("Outline Strength", Range(0, 2)) = 0.9
        _EdgeWidth ("Outline Width (share of size)", Range(0.01, 0.5)) = 0.16
        _FlowScale ("Current Scale (per metre)", Float) = 9
        _FlowSpeed ("Current Speed", Float) = 0.35
        _FlowAmount ("Current Contrast", Range(0, 1)) = 0.75
        _BoundsCenter ("Mesh Bounds Center (object)", Vector) = (0, 0, 0, 0)
        _BoundsExtents ("Mesh Bounds Extents (object)", Vector) = (0.5, 0.5, 0.5, 0)
        _RevealCenter ("Spread From (world)", Vector) = (0, 0, 0, 0)
        _RevealRadius ("Spread Radius (m)", Float) = 100
        _RevealSoftness ("Spread Front Softness (m)", Float) = 0.12
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent+5" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "Aura"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Color;
                float _RimPower;
                float _Fill;
                float _Pulse;
                float _EdgeGlow;
                float _EdgeWidth;
                float _FlowScale;
                float _FlowSpeed;
                float _FlowAmount;
                float4 _BoundsCenter;
                float4 _BoundsExtents;
                float4 _RevealCenter;
                float _RevealRadius;
                float _RevealSoftness;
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
                float3 posOS : TEXCOORD2;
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

            // Slow currents: two octaves of noise, the domain warped by a third so the shapes curl instead of sliding.
            float Currents(float3 p, float t)
            {
                float3 warp = float3(Noise(p * 0.7 + float3(0, t * 0.6, 0)), Noise(p * 0.7 + float3(5.2, t * 0.5, 1.3)), 0);
                p += (warp - 0.5) * 1.6;
                p.y -= t;                                   // drifts upward, like rising warm air
                return Noise(p) * 0.65 + Noise(p * 2.1 + 9.7) * 0.35;
            }

            Varyings vert (Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.posWS = TransformObjectToWorld(v.positionOS.xyz);
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.posOS = v.positionOS.xyz;
                o.positionCS = TransformWorldToHClip(o.posWS);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 n = normalize(i.normalWS);
                float3 v = GetWorldSpaceNormalizeViewDir(i.posWS);
                float rim = pow(1.0 - saturate(abs(dot(n, v))), _RimPower);

                float t = _Time.y * _FlowSpeed;
                float flow = Currents(i.posWS * _FlowScale, t);

                // The outline: near the box's edges (where two coordinates are near their extents), its width breathing
                // with the currents so it seems to flow along the edges.
                float3 a = abs(i.posOS - _BoundsCenter.xyz) / max(_BoundsExtents.xyz, 1e-4);
                float second = max(min(a.x, a.y), min(max(a.x, a.y), a.z));   // second-largest coordinate
                float width = _EdgeWidth * (0.55 + 0.9 * flow);
                float edge = smoothstep(1.0 - width, 1.0, second) * _EdgeGlow;

                float glow = _Fill + (1.0 - _Fill) * rim + edge;
                glow *= lerp(1.0, 0.25 + 1.5 * flow, _FlowAmount);
                float3 color = lerp(_Color.rgb, _Color.rgb * 0.6 + 0.4, saturate(rim * 0.5 + edge * 0.35) * flow);

                // Spreads from where the wind arrived, with an uneven, wispy front.
                float front = distance(i.posWS, _RevealCenter.xyz) + (flow - 0.5) * _RevealSoftness * 1.6;
                float reveal = 1.0 - smoothstep(_RevealRadius - _RevealSoftness, _RevealRadius, front);

                float breathe = lerp(1.0, 0.8 + 0.2 * sin(_Time.y * 1.7), _Pulse);
                return half4(color, saturate(_Color.a * glow * reveal * breathe));
            }
            ENDHLSL
        }
    }
}
