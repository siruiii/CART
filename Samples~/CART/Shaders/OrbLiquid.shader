// The colored liquid inside the agent orb (OrbTopicsFeedback): each topic is a pool of its color, made of a few
// shapes (a body and lobes; a splash's droplets are tapered streaks, round cones fat at the head and thin at the
// tail). Shapes of the same color melt into one water-like body (over _Blend); different colors never melt
// together, so each stays its own. A gentle unevenness on the surfaces makes them read as liquid. Raymarched per pixel, only inside the orb's glass (a capsule along _ClipAxis, half length 0 = the closed
// sphere): where the liquid would pass the glass it meets it flat, like liquid in a container, so nothing ever shows
// outside. Lit by the main light for volume: soft diffuse, a darker rim and a small wet gloss. Drawn on a box that
// bounds the glass. Shapes are set in world space by OrbTopicsFeedback each frame.
Shader "CART/OrbLiquid"
{
    Properties
    {
        _Blend ("Blend Distance within a color (m)", Float) = 0.012
        _Shade ("Shading", Range(0, 1)) = 1
        _Gloss ("Wet Gloss", Range(0, 1)) = 0.35
        _ClipCenter ("Glass Center (world)", Vector) = (0, 0, 0, 0)
        _ClipAxis ("Glass Axis (world)", Vector) = (1, 0, 0, 0)
        _ClipRadius ("Glass Inner Radius (m)", Float) = 0.045
        _ClipHalfLength ("Glass Half Length (m)", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "Liquid"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Front   // the box's far side: still drawn when the camera is close

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            #define MAX_BALLS 32

            CBUFFER_START(UnityPerMaterial)
                float _Blend;
                float _Shade;
                float _Gloss;
                float4 _ClipCenter;
                float4 _ClipAxis;
                float _ClipRadius;
                float _ClipHalfLength;
            CBUFFER_END

            // Set per renderer (MaterialPropertyBlock), outside the material. Each shape is a tapered streak from its
            // head to its tail (a round cone); a ball has its tail at its head.
            float4 _Balls[MAX_BALLS];        // xyz head (world), w head radius (m)
            float4 _BallTails[MAX_BALLS];    // xyz tail (world), w tail radius (m)
            float4 _BallColors[MAX_BALLS];   // rgb color, a opacity
            float4 _BallInfo[MAX_BALLS];     // x: group (one per color); shapes of a group come one after another
            float _BallCount;
            float _Ripple;                   // surface unevenness (m), for an organic edge
            float _Time01;

            struct Attributes
            {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 posWS : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert (Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.posWS = TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS = TransformWorldToHClip(o.posWS);
                return o;
            }

            float SmoothMin(float a, float b, float k)
            {
                float h = max(k - abs(a - b), 0.0) / max(k, 1e-6);
                return min(a, b) - h * h * k * 0.25;
            }

            // Distance to the glass's inside (negative inside).
            float GlassDistance(float3 p)
            {
                float3 axis = normalize(_ClipAxis.xyz);
                float3 rel = p - _ClipCenter.xyz;
                float along = clamp(dot(rel, axis), -_ClipHalfLength, _ClipHalfLength);
                return length(rel - axis * along) - _ClipRadius;
            }

            // Distance to a round cone from a (radius r1) to b (radius r2). Inigo Quilez.
            float RoundCone(float3 p, float3 a, float3 b, float r1, float r2)
            {
                float3 ba = b - a;
                float l2 = dot(ba, ba);
                float rr = r1 - r2;
                float a2 = l2 - rr * rr;
                if (a2 < 1e-10)
                    return length(p - (r1 > r2 ? a : b)) - max(r1, r2);   // one end swallows the other: a ball
                float il2 = 1.0 / l2;
                float3 pa = p - a;
                float y = dot(pa, ba);
                float z = y - l2;
                float3 xv = pa * l2 - ba * y;
                float x2 = dot(xv, xv);
                float y2 = y * y * l2;
                float z2 = z * z * l2;
                float k = sign(rr) * rr * rr * x2;
                if (sign(z) * a2 * z2 > k)
                    return sqrt(x2 + z2) * il2 - r2;
                if (sign(y) * a2 * y2 < k)
                    return sqrt(x2 + y2) * il2 - r1;
                return (sqrt(x2 * a2 * il2) + y * rr) * il2 - r1;
            }

            // The liquid's distance, and a shape of the nearest group (for its color). Shapes of the same group (one
            // color) melt into one another over _Blend; different groups never do.
            float LiquidDistance(float3 p, out int nearest)
            {
                float d = 1e3;
                float best = 1e3;
                nearest = 0;
                float groupD = 1e3;
                float group = -1.0;
                int groupStart = 0;
                int count = (int)_BallCount;
                for (int i = 0; i < MAX_BALLS; i++)
                {
                    if (i >= count)
                        break;
                    if (_BallInfo[i].x != group)
                    {
                        // A new group begins: the one before it is complete.
                        if (groupD < best)
                        {
                            best = groupD;
                            nearest = groupStart;
                        }
                        d = min(d, groupD);
                        groupD = 1e3;
                        group = _BallInfo[i].x;
                        groupStart = i;
                    }
                    float di = RoundCone(p, _Balls[i].xyz, _BallTails[i].xyz, _Balls[i].w, _BallTails[i].w);
                    groupD = _Blend > 0.0 ? SmoothMin(groupD, di, _Blend) : min(groupD, di);
                }
                if (groupD < best)
                    nearest = groupStart;
                d = min(d, groupD);
                // A gentle unevenness, so edges read as liquid rather than perfect spheres.
                float3 q = p * 900.0;
                d += _Ripple * sin(q.x + _Time01 * 3.0) * sin(q.y * 1.3 - _Time01 * 2.0) * sin(q.z * 0.8 + _Time01);
                return d;
            }

            // The liquid, kept inside the glass.
            float SceneDistance(float3 p)
            {
                int nearest;
                return max(LiquidDistance(p, nearest), GlassDistance(p));
            }

            float3 SceneNormal(float3 p)
            {
                const float2 e = float2(0.0005, -0.0005);
                return normalize(e.xyy * SceneDistance(p + e.xyy) + e.yyx * SceneDistance(p + e.yyx) +
                                 e.yxy * SceneDistance(p + e.yxy) + e.xxx * SceneDistance(p + e.xxx));
            }

            // The color and opacity at a point: the nearest shape's, so each color stays its own.
            float4 SceneColor(float3 p)
            {
                int nearest;
                LiquidDistance(p, nearest);
                return _BallColors[nearest];
            }

            // Where a ray (unit direction) enters a sphere, along with where it leaves.
            float2 SphereSpan(float3 ro, float3 rd, float3 c, float r)
            {
                float3 oc = ro - c;
                float b = dot(oc, rd);
                float h = b * b - (dot(oc, oc) - r * r);
                if (h < 0.0)
                    return float2(1, -1);
                h = sqrt(h);
                return float2(-b - h, -b + h);
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                int count = (int)_BallCount;
                if (count <= 0)
                    discard;

                float3 eye = GetCameraPositionWS();
                float3 rd = normalize(i.posWS - eye);

                // March only through the glass's bounds: the sphere around it.
                float bound = _ClipRadius + _ClipHalfLength;
                float2 span = SphereSpan(eye, rd, _ClipCenter.xyz, bound + 0.002);
                if (span.y < span.x)
                    discard;
                float t = max(span.x, 0.0);
                float tEnd = span.y;

                bool hit = false;
                float3 p = 0;
                [loop] for (int step = 0; step < 64; step++)
                {
                    p = eye + rd * t;
                    float d = SceneDistance(p);
                    if (d < 0.0002)
                    {
                        hit = true;
                        break;
                    }
                    t += max(d, 0.0004);
                    if (t > tEnd)
                        break;
                }
                if (!hit)
                    discard;

                float4 liquid = SceneColor(p);
                float3 n = SceneNormal(p);
                float3 v = -rd;
                Light light = GetMainLight();
                float3 l = light.direction;
                float ndl = dot(n, l);
                float ndv = saturate(dot(n, v));

                // Volume: lit side, shaded side, a darker rim where the surface turns away, a little light passing
                // through, and a small wet gloss.
                float wrap = saturate(ndl * 0.5 + 0.5);
                float3 lit = liquid.rgb * (0.5 + 0.6 * wrap) * lerp(float3(1, 1, 1), light.color, 0.25);
                lit *= lerp(0.72, 1.0, pow(ndv, 0.6));
                lit += liquid.rgb * 0.12 * pow(1.0 - ndv, 2.0);
                float gloss = pow(saturate(dot(n, normalize(l + v))), 40.0) * _Gloss;
                lit += gloss;
                float3 col = lerp(liquid.rgb, lit, _Shade);

                return half4(col, saturate(liquid.a + gloss * 0.5));
            }
            ENDHLSL
        }
    }
}
