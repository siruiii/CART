// Frosted glass shell of the agent orb (AgentOrb.cs). Drawn on a cube that bounds a capsule lying along the
// object's X axis; each pixel intersects the view ray with the capsule analytically, so the same shader is a
// sphere (half length 0) and smoothly stretches into the pill-shaped context strip.
// _Radius and _HalfLength are in world metres (the script multiplies by the object's scale).
Shader "CART/OrbShell"
{
    Properties
    {
        _Body ("Body", Color) = (0.94, 0.94, 0.96, 1)
        _Rim ("Rim", Color) = (1, 1, 1, 1)
        _CenterAlpha ("Center Alpha", Range(0, 1)) = 0.02
        _RimAlpha ("Rim Alpha", Range(0, 1)) = 0.55
        _RimPower ("Rim Falloff", Range(1, 6)) = 3
        _Gloss ("Gloss", Range(0, 2)) = 0.9
        _Pearl ("Pearl Strength", Range(0, 1)) = 0.7
        _PearlShift ("Pearl Hue Shift", Range(0, 3)) = 1.2
        _Sheen ("Milky Sheen", Range(0, 1)) = 0.15
        _Radius ("Radius (m)", Float) = 0.07
        _HalfLength ("Half Length (m)", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent+20" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "Shell"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Body;
                float4 _Rim;
                float _CenterAlpha;
                float _RimAlpha;
                float _RimPower;
                float _Gloss;
                float _Pearl;
                float _PearlShift;
                float _Sheen;
                float _Radius;
                float _HalfLength;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert (Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.posWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.posWS);
                return o;
            }

            float3 ObjectScale()
            {
                float4x4 m = GetObjectToWorldMatrix();
                return float3(length(m._m00_m10_m20), length(m._m01_m11_m21), length(m._m02_m12_m22));
            }

            float SphereIntersect(float3 ro, float3 rd, float r)
            {
                float b = dot(ro, rd);
                float c = dot(ro, ro) - r * r;
                float h = b * b - c;
                return h < 0.0 ? -1.0 : -b - sqrt(h);
            }

            // Inigo Quilez, ray-capsule intersection.
            float CapsuleIntersect(float3 ro, float3 rd, float3 pa, float3 pb, float ra)
            {
                float3 ba = pb - pa;
                float3 oa = ro - pa;
                float baba = dot(ba, ba);
                float bard = dot(ba, rd);
                float baoa = dot(ba, oa);
                float rdoa = dot(rd, oa);
                float oaoa = dot(oa, oa);
                float a = baba - bard * bard;
                float b = baba * rdoa - baoa * bard;
                float c = baba * oaoa - baoa * baoa - ra * ra * baba;
                float h = b * b - a * c;
                if (h >= 0.0)
                {
                    float t = (-b - sqrt(h)) / a;
                    float y = baoa + t * bard;
                    if (y > 0.0 && y < baba)
                        return t;
                    float3 oc = (y <= 0.0) ? oa : ro - pb;
                    b = dot(rd, oc);
                    c = dot(oc, oc) - ra * ra;
                    h = b * b - c;
                    if (h > 0.0)
                        return -b - sqrt(h);
                }
                return -1.0;
            }

            float3 CapsuleNormal(float3 p, float3 a, float3 b, float r)
            {
                float3 ba = b - a, pa = p - a;
                float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-8));
                return (pa - h * ba) / r;
            }

            // A world direction expressed in the scaled (metric) object space.
            float3 ToMetric(float3 dirWS, float3 scale)
            {
                return normalize(TransformWorldToObjectDir(dirWS, false) * scale);
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float3 scale = ObjectScale();
                float3 ro = TransformWorldToObject(GetCameraPositionWS()) * scale;
                float3 pe = TransformWorldToObject(i.posWS) * scale;
                float3 rd = normalize(pe - ro);

                float3 a = float3(-_HalfLength, 0, 0);
                float3 b = float3(_HalfLength, 0, 0);
                float t = _HalfLength < 0.001 ? SphereIntersect(ro, rd, _Radius) : CapsuleIntersect(ro, rd, a, b, _Radius);
                clip(t);

                float3 p = ro + rd * t;
                float3 n = _HalfLength < 0.001 ? p / _Radius : CapsuleNormal(p, a, b, _Radius);
                float f = 1.0 - saturate(dot(n, -rd));

                // Light from the viewer's upper left, like the CSS gloss.
                float3 lightDir = ToMetric(mul((float3x3)UNITY_MATRIX_I_V, normalize(float3(-0.45, 0.6, 0.65))), scale);
                float3 down = ToMetric(mul((float3x3)UNITY_MATRIX_I_V, float3(0, -1, 0)), scale);
                float3 h = normalize(lightDir - rd);
                float spec = pow(saturate(dot(n, h)), 48.0) * _Gloss;
                float glossArea = pow(saturate(dot(n, lightDir)), 6.0) * 0.12 * _Gloss;

                float3 col = lerp(_Body.rgb, _Rim.rgb, f * f);
                col *= 1.0 - 0.12 * saturate(dot(n, down));            // soft inset shade at the bottom

                // Pearl: pastel hues (pink, aqua, lavender, gold) that slide with the viewing angle and the surface
                // direction, strongest toward the rim like nacre.
                float3 up = ToMetric(mul((float3x3)UNITY_MATRIX_I_V, float3(0, 1, 0)), scale);
                float hue = f * _PearlShift + dot(n, up) * 0.18 + dot(n, lightDir) * 0.12;
                float3 iri = 0.5 + 0.5 * cos(6.28318 * (hue + float3(0.0, 0.33, 0.67)));
                float3 pastel = lerp(float3(1, 1, 1), iri, 0.45);
                float pearlMask = _Pearl * lerp(0.3, 1.0, smoothstep(0.0, 0.85, f));
                col = lerp(col, col * pastel * 1.08, pearlMask);

                // Milky sheen: a broad, soft highlight that makes the glass look like polished pearl.
                float sheen = pow(saturate(dot(n, h)), 6.0) * _Sheen;
                col += sheen * float3(1.0, 0.97, 0.98);
                col += spec + glossArea;

                // Clear glass: almost no fill in the middle, opacity only where the surface turns away (the rim).
                float rim = pow(f, _RimPower);
                float alpha = lerp(_CenterAlpha, _RimAlpha, rim);
                alpha = saturate(alpha + spec + glossArea * 0.2 + sheen * 0.1 + pearlMask * rim * 0.2);
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
}
