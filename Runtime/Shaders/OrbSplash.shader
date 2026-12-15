// The colors inside the agent orb and the drop that splashes into it (OrbTopicsFeedback), drawn flat on a disc at
// the orb's center, in the plane facing the user, so it looks the same from any angle. Every soft shape is computed
// here as a smooth falloff; there is no post-process blur. Layers, back to front:
//   0. Glow: a soft halo hugging the glass while the backend works (not clipped).
//   1. Blobs (up to 6): the resting colors, filled ellipses with a Gaussian edge.
//   2. Splash sprites (up to 5): the ink wash (a radial gradient) and the wisps (soft ellipses whose outline wobbles).
//   3. The drop: a teardrop, rounder at the top.
// Blobs and sprites are clipped to the glass (a circle, or the pill: a capsule along the disc's x); the drop is not.
// Positions and sizes come in units of the orb's diameter D, relative to its center, +y up.
Shader "CART/OrbSplash"
{
    Properties
    {
        _Diameter ("Orb Diameter D (m)", Float) = 0.1
        _QuadSize ("Disc Size (m)", Vector) = (0.2, 0.2, 0, 0)
        _QuadOffset ("Disc Center (m)", Vector) = (0, 0.03, 0, 0)
        _ClipRadius ("Glass Radius (m)", Float) = 0.05
        _ClipHalfLength ("Glass Half Length (m)", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "OrbSplash"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Off

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            #define MAX_BLOBS 6
            #define MAX_SPRITES 5

            CBUFFER_START(UnityPerMaterial)
                float _Diameter;
                float4 _QuadSize;
                float4 _QuadOffset;
                float _ClipRadius;
                float _ClipHalfLength;
            CBUFFER_END

            // Set per renderer (MaterialPropertyBlock).
            float4 _BlobA[MAX_BLOBS];      // center x, y; radius x, y (D)
            float4 _BlobB[MAX_BLOBS];      // rotation (rad), softness sigma (D), opacity, -
            float4 _BlobC[MAX_BLOBS];      // color
            float _BlobCount;
            float4 _SpriteA[MAX_SPRITES];  // center x, y; radius x, y (D)
            float4 _SpriteB[MAX_SPRITES];  // rotation (rad), softness sigma (D), opacity, kind (0 ink, 1 wisp)
            float4 _SpriteC[MAX_SPRITES];  // color
            float4 _SpriteD[MAX_SPRITES];  // gradient: center alpha, mid alpha, mid stop, end stop
            float4 _SpriteE[MAX_SPRITES];  // wisp outline: wobble amount, seed, animation time, -
            float _SpriteCount;
            float4 _Glow;                  // rgb color, a strength: a halo around the glass (backend at work)
            float _GlowWidth;              // how far the halo reaches past the glass (m)
            float4 _DropA;                 // center x, y; radius x, y (D)
            float4 _DropB;                 // softness sigma (D), opacity, pinch at the bottom, -
            float4 _DropC;                 // color

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert (Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv;
                return o;
            }

            float2 Rotate(float2 p, float angle)
            {
                float s = sin(angle), c = cos(angle);
                return float2(c * p.x + s * p.y, -s * p.x + c * p.y);
            }

            // A Gaussian edge: the share of a blurred step still inside, at signed distance d (negative inside).
            float GaussianEdge(float d, float sigma)
            {
                return 1.0 / (1.0 + exp(1.702 * d / max(sigma, 1e-4)));
            }

            // A three-stop gradient: a at 0, b at stop1, 0 at stop2 (g is the gradient's distance, 0 to 1+).
            float Stops(float g, float a, float b, float stop1, float stop2)
            {
                if (g < stop1)
                    return lerp(a, b, g / max(stop1, 1e-4));
                return lerp(b, 0.0, saturate((g - stop1) / max(stop2 - stop1, 1e-4)));
            }

            void Over(inout float4 acc, float3 color, float alpha)
            {
                alpha = saturate(alpha);
                acc.rgb = color * alpha + acc.rgb * (1.0 - alpha);
                acc.a = alpha + acc.a * (1.0 - alpha);
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float2 pm = (i.uv - 0.5) * _QuadSize.xy + _QuadOffset.xy;   // metres from the orb's center
                float2 p = pm / _Diameter;                                   // in D

                // The glass: a circle, or the pill (a capsule along x). Antialiased.
                float2 q = float2(max(abs(pm.x) - _ClipHalfLength, 0.0), pm.y);
                float dGlass = length(q) - _ClipRadius;
                float aa = max(fwidth(dGlass), 1e-5);
                float glass = 1.0 - smoothstep(-aa, aa, dGlass);

                float4 acc = 0;   // premultiplied

                // A soft halo hugging the glass, outside it and a little inside its edge; behind everything else.
                if (_Glow.a > 0.001)
                {
                    float w = max(_GlowWidth, 1e-4);
                    float x = dGlass > 0.0 ? dGlass / w : dGlass / (0.35 * w);
                    Over(acc, _Glow.rgb, _Glow.a * exp(-x * x));
                }

                int blobs = (int)_BlobCount;
                for (int b = 0; b < MAX_BLOBS; b++)
                {
                    if (b >= blobs)
                        break;
                    float2 r = max(_BlobA[b].zw, 1e-4);
                    float2 local = Rotate(p - _BlobA[b].xy, _BlobB[b].x);
                    float d = (length(local / r) - 1.0) * min(r.x, r.y);
                    Over(acc, _BlobC[b].rgb, _BlobB[b].z * GaussianEdge(d, _BlobB[b].y) * glass);
                }

                int sprites = (int)_SpriteCount;
                for (int s = 0; s < MAX_SPRITES; s++)
                {
                    if (s >= sprites)
                        break;
                    float2 r = max(_SpriteA[s].zw, 1e-4);
                    float2 local = Rotate(p - _SpriteA[s].xy, _SpriteB[s].x);
                    float alpha;
                    if (_SpriteB[s].w < 0.5)
                    {
                        // Ink wash: a radial gradient over the circle; stops are of the half diagonal of its box,
                        // as a CSS radial-gradient's default size.
                        float g = length(local) / (r.x * 1.41421356);
                        alpha = Stops(g, _SpriteD[s].x, _SpriteD[s].y, _SpriteD[s].z, _SpriteD[s].w);
                    }
                    else
                    {
                        // Wisp: a soft ellipse whose outline wobbles with two or three slow lobes.
                        float theta = atan2(local.y / r.y, local.x / r.x);
                        float seed = _SpriteE[s].y, t = _SpriteE[s].z;
                        float warp = 1.0 + _SpriteE[s].x * (0.6 * sin(2.0 * theta + seed + t * 2.1)
                                                           + 0.4 * sin(3.0 * theta + seed * 1.7 - t * 1.6));
                        float e = length(local / r) / warp;
                        float g = e / 1.41421356;
                        float d = (e - 1.0) * min(r.x, r.y);
                        alpha = Stops(g, _SpriteD[s].x, _SpriteD[s].y, _SpriteD[s].z, _SpriteD[s].w)
                                * GaussianEdge(d, _SpriteB[s].y);
                    }
                    Over(acc, _SpriteC[s].rgb, alpha * _SpriteB[s].z * glass);
                }

                // The drop, outside the glass: a teardrop, its lower half a little narrower.
                if (_DropB.y > 0.001)
                {
                    float2 local = p - _DropA.xy;
                    float2 r = max(_DropA.zw, 1e-4);
                    float pinch = 1.0 - _DropB.z * saturate(-local.y / r.y);
                    float2 rr = float2(r.x * pinch, r.y);
                    float d = (length(local / rr) - 1.0) * min(rr.x, rr.y);
                    Over(acc, _DropC.rgb, _DropB.y * GaussianEdge(d, _DropB.x));
                }

                if (acc.a < 0.002)
                    discard;
                return half4(acc.rgb / acc.a, acc.a);
            }
            ENDHLSL
        }
    }
}
