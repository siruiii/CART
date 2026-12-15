// Soft contact shadow for the agent orb (OrbShadow) and the objects (ObjectShadows): a blurred capsule or rounded
// rectangle drawn on a quad lying on the surface below. Half length 0 is a round shadow; a longer half length
// stretches it with the orb's pill; a half width too makes a rounded rectangle (a cube's). All sizes are in metres
// on the quad (OrbShadow sizes the quad to _Size). The alpha channel is blended so the shadow also darkens the real
// world in passthrough, not only virtual surfaces.
Shader "CART/SoftShadow"
{
    Properties
    {
        _Color ("Color", Color) = (0, 0, 0, 0.45)
        _Size ("Quad Size (m)", Vector) = (0.3, 0.3, 0, 0)
        _Radius ("Radius (m)", Float) = 0.05
        _HalfLength ("Half Length (m)", Float) = 0
        _HalfWidth ("Half Width (m)", Float) = 0
        _Blur ("Blur (m)", Float) = 0.03
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent-10" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "SoftShadow"
            Tags { "LightMode"="UniversalForward" }
            // Color over what is behind; alpha accumulates normally so passthrough is darkened too.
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
                float4 _Color;
                float4 _Size;
                float _Radius;
                float _HalfLength;
                float _HalfWidth;
                float _Blur;
            CBUFFER_END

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
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert (Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_TRANSFER_INSTANCE_ID(v, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
                o.uv = v.uv;
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                // Distance from this point to the outline, in metres (negative inside): a rectangle of half size
                // (Half Length, Half Width) with its corners rounded by Radius. Half Width 0 is a capsule (the orb).
                float2 p = (i.uv - 0.5) * _Size.xy;
                float2 q = abs(p) - float2(_HalfLength, _HalfWidth);
                float d = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - _Radius;

                // Darkest under the orb, fading smoothly out across the blur.
                float shade = 1.0 - smoothstep(-_Blur * 0.6, _Blur, d);
                return half4(_Color.rgb, _Color.a * shade * shade);
            }
            ENDHLSL
        }
    }
}
