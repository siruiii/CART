// Pearl glass that morphs from a sphere into a pill (OrbControlsFeedback). Drawn on a cube that bounds a capsule lying
// along the object's X axis; each pixel intersects the view ray with the capsule analytically, so half length 0 is a
// sphere and a larger half length stretches it into the pill. Shading is PearlGlass's: nearly clear in the middle,
// opaque toward the rim, pastel pearl hues that shift with the view, no highlight (OrbShadow grounds it instead).
// _Radius and _HalfLength are in world metres (the script multiplies by the object's scale).
Shader "CART/PearlPill"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.97, 0.95, 0.96, 1)
        _CenterAlpha ("Center Alpha", Range(0, 1)) = 0.04
        _RimAlpha ("Rim Alpha", Range(0, 1)) = 0.6
        _RimPower ("Rim Falloff", Range(1, 6)) = 2.5
        _Pearl ("Pearl Strength", Range(0, 1)) = 0.75
        _PearlShift ("Pearl Hue Shift", Range(0, 3)) = 1.2
        _Radius ("Radius (m)", Float) = 0.06
        _HalfLength ("Half Length (m)", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "PearlPill"
            Tags { "LightMode"="UniversalForward" }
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
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float _CenterAlpha;
                float _RimAlpha;
                float _RimPower;
                float _Pearl;
                float _PearlShift;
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

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                // Ray in scaled (metric) object space.
                float3 scale = ObjectScale();
                float3 ro = TransformWorldToObject(GetCameraPositionWS()) * scale;
                float3 pe = TransformWorldToObject(i.posWS) * scale;
                float3 rd = normalize(pe - ro);

                float3 a = float3(-_HalfLength, 0, 0);
                float3 b = float3(_HalfLength, 0, 0);
                float t = _HalfLength < 0.0005 ? SphereIntersect(ro, rd, _Radius) : CapsuleIntersect(ro, rd, a, b, _Radius);
                clip(t);

                float3 p = ro + rd * t;
                float3 nMetric = _HalfLength < 0.0005 ? p / _Radius : CapsuleNormal(p, a, b, _Radius);

                // Back to world space for lighting (object axes are orthogonal, so dividing by scale keeps it a normal).
                float3 n = normalize(TransformObjectToWorldDir(nMetric / scale, false));
                float3 hitWS = TransformObjectToWorld(p / scale);
                float3 v = normalize(GetCameraPositionWS() - hitWS);
                float f = 1.0 - saturate(dot(n, v));

                Light light = GetMainLight();
                float3 l = light.direction;
                float wrap = saturate(dot(n, l) * 0.5 + 0.5);

                float3 col = _BaseColor.rgb * (0.7 + 0.3 * wrap) * lerp(float3(1, 1, 1), light.color, 0.3);

                // Pearl: pastel pink / aqua / lavender / gold that slides with angle, strongest toward the rim.
                float hue = f * _PearlShift + n.y * 0.15 + dot(n, l) * 0.1;
                float3 iri = 0.5 + 0.5 * cos(6.28318 * (hue + float3(0.0, 0.33, 0.67)));
                float3 pastel = lerp(float3(1, 1, 1), iri, 0.45);
                float pearlMask = _Pearl * lerp(0.3, 1.0, smoothstep(0.0, 0.85, f));
                col = lerp(col, col * pastel * 1.1, pearlMask);

                // No highlight: the orb reads by its pearl rim, and OrbShadow grounds it with a shadow below.
                float rim = pow(f, _RimPower);
                float alpha = lerp(_CenterAlpha, _RimAlpha, rim);
                alpha = saturate(alpha + pearlMask * rim * 0.2) * _BaseColor.a;
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
}
