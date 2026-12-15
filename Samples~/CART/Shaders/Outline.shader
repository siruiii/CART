// Wavy glowing border for highlighting a box-shaped object (used by CubeHighlighter).
// An enlarged inverted hull gives pixels around the silhouette. For each one, the view ray is
// sphere-traced against the box to find how close it passes to the surface; that distance is
// compared against a band whose width ripples around the box and over time, plus a soft halo.
Shader "CART/Outline"
{
    Properties
    {
        [HDR] _Color ("Color", Color) = (0.4, 1.6, 2.4, 1)
        [HDR] _Color2 ("Wave Color", Color) = (2.0, 0.6, 2.4, 1)
        _Width ("Border Width (m)", Float) = 0.035
        _WaveAmount ("Wave Amount", Range(0, 1)) = 0.75
        _WaveFrequency ("Wave Frequency", Float) = 18
        _WaveSpeed ("Wave Speed", Float) = 3
        _Halo ("Halo", Range(0, 1)) = 0.8
        _Intensity ("Intensity", Range(0, 4)) = 2.5
        _Pulse ("Pulse Amount", Range(0, 1)) = 0.25
        _PulseSpeed ("Pulse Speed", Float) = 4
        _BoxExtents ("Box Half Extents (object space)", Vector) = (0.5, 0.5, 0.5, 0)
        _Alpha ("Alpha", Range(0, 1)) = 1
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent+10" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "Outline"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Front
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha One

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Color;
                float4 _Color2;
                float _Width;
                float _WaveAmount;
                float _WaveFrequency;
                float _WaveSpeed;
                float _Halo;
                float _Intensity;
                float _Pulse;
                float _PulseSpeed;
                float4 _BoxExtents;
                float _Alpha;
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
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            float3 ObjectScale()
            {
                float4x4 m = GetObjectToWorldMatrix();
                return float3(length(m._m00_m10_m20), length(m._m01_m11_m21), length(m._m02_m12_m22));
            }

            // Widest the band can get, including the halo.
            float MaxReach() { return _Width * (1.0 + _WaveAmount) * (1.0 + 2.0 * _Halo); }

            Varyings vert (Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                // Push out from the centre; for a box's corner vertices the faces move ~1/sqrt(3) of that,
                // so the hull is enlarged enough to contain the whole band.
                float3 posWS = TransformObjectToWorld(v.positionOS.xyz);
                float3 centerWS = TransformObjectToWorld(float3(0, 0, 0));
                float3 dir = posWS - centerWS;
                dir = dot(dir, dir) > 1e-10 ? normalize(dir) : TransformObjectToWorldNormal(v.normalOS);
                posWS += dir * MaxReach() * 1.8;

                o.posWS = posWS;
                o.positionCS = TransformWorldToHClip(posWS);
                return o;
            }

            // Box SDF in "scaled object space", so distances are in metres.
            float BoxSdf(float3 q, float3 b)
            {
                float3 d = abs(q) - b;
                return length(max(d, 0.0)) + min(max(d.x, max(d.y, d.z)), 0.0);
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float3 scale = ObjectScale();
                float3 extents = _BoxExtents.xyz * scale;

                // View ray in scaled object space.
                float3 camWS = GetCameraPositionWS();
                float3 ro = TransformWorldToObject(camWS) * scale;
                float3 rEnd = TransformWorldToObject(i.posWS) * scale;
                float3 rd = rEnd - ro;
                float rayLength = length(rd);
                rd /= rayLength;

                // Closest approach of the ray to the box.
                float t = 0.0;
                float minDist = 1e5;
                float3 closest = rEnd;
                [loop]
                for (int k = 0; k < 40; k++)
                {
                    float3 p = ro + rd * t;
                    float d = BoxSdf(p, extents);
                    if (d < minDist) { minDist = d; closest = p; }
                    if (d < 0.0005 || t > rayLength) break;
                    t += max(d, 0.0015);
                }
                minDist = max(minDist, 0.0);

                // Ripple the band width along the box surface and over time (two sines so it doesn't look regular).
                float time = _Time.y * _WaveSpeed;
                float phase = (closest.x * 1.0 + closest.y * 1.3 + closest.z * 0.7) * _WaveFrequency;
                float wave = 0.6 * sin(phase - time) + 0.4 * sin(phase * 2.3 + time * 1.7 + 1.3);
                float width = _Width * (1.0 + _WaveAmount * wave);

                float core = saturate(1.0 - minDist / max(width, 1e-4));
                core = core * core * (3.0 - 2.0 * core);
                float halo = _Halo * exp(-3.0 * minDist / max(width, 1e-4)) * 0.6;
                float glow = max(core, halo);

                float3 color = lerp(_Color.rgb, _Color2.rgb, 0.5 + 0.5 * wave);
                float pulse = 1.0 - _Pulse * (0.5 + 0.5 * sin(_Time.y * _PulseSpeed));
                float alpha = saturate(glow * _Alpha * pulse);
                return half4(color * _Intensity, alpha);
            }
            ENDHLSL
        }
    }
}
