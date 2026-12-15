// Soft color blob for the agent orb (AgentOrb.cs): topic colors, the drop, splash wisps, the backend halo and
// the voice mist. A sphere whose alpha falls off toward its silhouette, so it reads like the blurred CSS blobs.
// _Wobble/_Phase gently deform it (the script only advances _Phase while the model speaks).
Shader "CART/OrbBlob"
{
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _Softness ("Softness", Float) = 1.5
        _Wobble ("Wobble", Float) = 0
        _Phase ("Phase", Float) = 0
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "Blob"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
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
                float _Softness;
                float _Wobble;
                float _Phase;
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
                float3 normalWS : TEXCOORD0;
                float3 posWS : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings vert (Attributes v)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                float3 p = v.positionOS.xyz;
                float3 n = normalize(v.normalOS);
                float w = sin(p.x * 9.0 + _Phase) * sin(p.y * 7.0 + _Phase * 1.3) + 0.6 * sin(p.z * 8.0 - _Phase * 0.8);
                p += n * (_Wobble * w * 0.5);
                o.posWS = TransformObjectToWorld(p);
                o.normalWS = TransformObjectToWorldNormal(n);
                o.positionCS = TransformWorldToHClip(o.posWS);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float3 viewDir = GetWorldSpaceNormalizeViewDir(i.posWS);
                float s = saturate(dot(normalize(i.normalWS), viewDir));
                return half4(_Color.rgb, pow(s, max(_Softness, 0.01)) * _Color.a);
            }
            ENDHLSL
        }
    }
}
