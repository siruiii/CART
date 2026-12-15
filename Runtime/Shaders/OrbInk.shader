// Colored ink inside the agent orb (OrbTopicsFeedback): topic colors, splash droplets, ripples and flashes, the
// bead's core. Each is drawn as a volume: an ellipsoid (the object's unit sphere), and only the part of it inside the
// orb's glass shows. Per pixel, the view ray is intersected with the ellipsoid and with the glass (a capsule along
// _ClipAxis, half length 0 = the closed sphere, in world metres); the ink's opacity comes from the length of the ray
// inside both. So nothing ever shows outside the glass, and a color cut by the glass stays solid, not hollow.
// _Softness: low = a dense, crisp bead; high = a soft cloud that thins toward its edges. A huge _ClipRadius turns the
// glass off (for the bead's core, outside the orb).
Shader "CART/OrbInk"
{
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _Softness ("Softness", Float) = 1.5
        _Wobble ("Wobble (unused)", Float) = 0
        _Phase ("Phase (unused)", Float) = 0
        _ClipCenter ("Glass Center (world)", Vector) = (0, 0, 0, 0)
        _ClipAxis ("Glass Axis (world)", Vector) = (1, 0, 0, 0)
        _ClipRadius ("Glass Inner Radius (m)", Float) = 1000
        _ClipHalfLength ("Glass Half Length (m)", Float) = 0
        _Shade ("Shading", Range(0, 1)) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "Ink"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Front   // the back faces: still drawn when the near side is cut by the camera

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _Color;
                float _Softness;
                float _Wobble;
                float _Phase;
                float4 _ClipCenter;
                float4 _ClipAxis;
                float _ClipRadius;
                float _ClipHalfLength;
                float _Shade;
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
                // A little larger than the ellipsoid, so the mesh's facets never trim it.
                o.posWS = TransformObjectToWorld(v.positionOS.xyz * 1.08);
                o.positionCS = TransformWorldToHClip(o.posWS);
                return o;
            }

            // Ray (unit direction) against a capsule: entry distance, or -1. Inigo Quilez.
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
                if (h >= 0.0 && a > 1e-10)
                {
                    float t = (-b - sqrt(h)) / a;
                    float y = baoa + t * bard;
                    if (y > 0.0 && y < baba)
                        return t;
                }
                // The caps (also the whole shape when the capsule is a sphere).
                float best = -1.0;
                float3 ends[2] = { pa, pb };
                [unroll] for (int k = 0; k < 2; k++)
                {
                    float3 oc = ro - ends[k];
                    float bb = dot(rd, oc);
                    float cc = dot(oc, oc) - ra * ra;
                    float hh = bb * bb - cc;
                    if (hh > 0.0)
                    {
                        float t = -bb - sqrt(hh);
                        float3 p = ro + rd * t;
                        float y = dot(p - pa, ba);
                        bool onCap = baba < 1e-10 || (k == 0 ? y <= 0.0 : y >= baba);
                        if (onCap && (best < 0.0 || t < best))
                            best = t;
                    }
                }
                return best;
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                // One ray, parametrised the same in every space: t = 0 at the eye, t = 1 at this pixel's surface point.
                float3 eyeWS = GetCameraPositionWS();
                float3 rayWS = i.posWS - eyeWS;
                float lenWS = length(rayWS);
                float3 dirWS = rayWS / lenWS;

                // The ink's ellipsoid is the object's sphere of radius 0.5.
                float3 ro = TransformWorldToObject(eyeWS);
                float3 rd = TransformWorldToObject(i.posWS) - ro;
                float a = dot(rd, rd);
                float b = dot(ro, rd);
                float c = dot(ro, ro) - 0.25;
                float h = b * b - a * c;
                if (h <= 0.0)
                    discard;
                float sq = sqrt(h);
                float t0 = (-b - sq) / a;
                float t1 = (-b + sq) / a;
                float3 entryOS = ro + rd * t0;   // where the ray meets the ellipsoid, for its shading

                // The glass: where the ray enters and leaves it (metres along the ray, then in t).
                if (_ClipRadius < 100.0)
                {
                    float3 axis = normalize(_ClipAxis.xyz);
                    float3 pa = _ClipCenter.xyz - axis * _ClipHalfLength;
                    float3 pb = _ClipCenter.xyz + axis * _ClipHalfLength;
                    float g0 = CapsuleIntersect(eyeWS, dirWS, pa, pb, _ClipRadius);
                    if (g0 < 0.0)
                        discard;
                    float far = length(_ClipCenter.xyz - eyeWS) + 2.0 * (_ClipHalfLength + _ClipRadius) + 0.01;
                    float g1 = far - CapsuleIntersect(eyeWS + dirWS * far, -dirWS, pa, pb, _ClipRadius);
                    t0 = max(t0, g0 / lenWS);
                    t1 = min(t1, g1 / lenWS);
                }
                t0 = max(t0, 0.0);
                if (t1 <= t0)
                    discard;

                // Opacity from how much ink the ray passes through, relative to the ink's own size.
                float4x4 m = GetObjectToWorldMatrix();
                float size = max(length(m._m00_m10_m20), max(length(m._m01_m11_m21), length(m._m02_m12_m22)));   // largest diameter
                float inside = (t1 - t0) * lenWS / max(size, 1e-5);
                float density = 3.0 / max(_Softness, 0.05);
                float alpha = (1.0 - exp(-density * inside)) * _Color.a;
                if (alpha < 0.002)
                    discard;

                // Volume: lit and shaded sides, a darker rim, a small wet gloss (all off at _Shade 0).
                float3 n = normalize(TransformObjectToWorldNormal(normalize(entryOS)));
                float3 v = -dirWS;
                Light light = GetMainLight();
                float wrap = saturate(dot(n, light.direction) * 0.5 + 0.5);
                float ndv = saturate(dot(n, v));
                float3 lit = _Color.rgb * (0.5 + 0.6 * wrap) * lerp(0.72, 1.0, pow(ndv, 0.6));
                lit += _Color.rgb * 0.12 * pow(1.0 - ndv, 2.0);
                lit += pow(saturate(dot(n, normalize(light.direction + v))), 40.0) * 0.35;
                return half4(lerp(_Color.rgb, lit, _Shade), alpha);
            }
            ENDHLSL
        }
    }
}
