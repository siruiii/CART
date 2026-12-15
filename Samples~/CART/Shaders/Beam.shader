// A line of light for LineRenderers (OrbObjectHighlighter): the beam a topic's color travels as from the orb to an
// object, and the lines that trace the object's edges. Across its width it is a hot core with a soft glow falling off
// to clear edges; along its length it takes the LineRenderer's colors (use their alpha to fade a beam's tail).
Shader "CART/Beam"
{
    Properties
    {
        _Intensity ("Color Brightness", Float) = 1.6
        _Core ("Hot Core", Range(0, 1)) = 0.55
        _Falloff ("Glow Falloff", Range(0.5, 4)) = 1.6
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent+10" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "Beam"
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
                float across = abs(i.uv.y * 2.0 - 1.0);           // 0 at the middle of the line, 1 at its sides
                float glow = pow(saturate(1.0 - across), _Falloff);
                float core = pow(saturate(1.0 - across), 8.0) * _Core;
                float3 color = i.color.rgb * _Intensity + core;   // the middle runs hot, toward white
                return half4(color, saturate(i.color.a * (glow + core)));
            }
            ENDHLSL
        }
    }
}
