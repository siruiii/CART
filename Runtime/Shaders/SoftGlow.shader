// The agent orb's glow reflected on the surface below it (OrbShadow): a soft patch of colored light, the same capsule
// shape as the shadow, added on top of what is there. It only adds light, so it brightens a virtual surface and, in
// passthrough, the real one (the alpha channel is left alone, so the camera image still shows through).
Shader "CART/SoftGlow"
{
    Properties
    {
        _Color ("Color (a = strength)", Color) = (1, 1, 1, 0.5)
        _Size ("Quad Size (m)", Vector) = (0.4, 0.4, 0, 0)
        _Radius ("Radius (m)", Float) = 0.08
        _HalfLength ("Half Length (m)", Float) = 0
        _Blur ("Blur (m)", Float) = 0.06
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent-9" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "SoftGlow"
            Tags { "LightMode"="UniversalForward" }
            Blend One One
            ColorMask RGB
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
                float2 p = (i.uv - 0.5) * _Size.xy;
                p.x -= clamp(p.x, -_HalfLength, _HalfLength);
                float d = length(p) - _Radius;
                // Brightest under the orb, fading out smoothly past its outline.
                float light = 1.0 - smoothstep(-_Radius, _Blur, d);
                return half4(_Color.rgb * (_Color.a * light * light), 0);
            }
            ENDHLSL
        }
    }
}
