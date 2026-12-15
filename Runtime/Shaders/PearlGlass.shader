// Transparent pearl glass for ordinary meshes (e.g. the demo scene's Agent > Orb sphere).
// Nearly clear in the middle, opaque toward the rim, with pastel pearl colors that shift with the viewing angle,
// a soft milky sheen and a sharp highlight from the scene's main light.
Shader "CART/PearlGlass"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.97, 0.95, 0.96, 1)
        _CenterAlpha ("Center Alpha", Range(0, 1)) = 0.04
        _RimAlpha ("Rim Alpha", Range(0, 1)) = 0.6
        _RimPower ("Rim Falloff", Range(1, 6)) = 2.5
        _Pearl ("Pearl Strength", Range(0, 1)) = 0.75
        _PearlShift ("Pearl Hue Shift", Range(0, 3)) = 1.2
        _Sheen ("Milky Sheen", Range(0, 1)) = 0
        _Gloss ("Highlight", Range(0, 2)) = 0
        _SpecPower ("Highlight Sharpness", Range(8, 256)) = 96
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent" "RenderPipeline"="UniversalPipeline" "IgnoreProjector"="True" }
        Pass
        {
            Name "PearlGlass"
            Tags { "LightMode"="UniversalForward" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest LEqual
            Cull Back

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float _CenterAlpha;
                float _RimAlpha;
                float _RimPower;
                float _Pearl;
                float _PearlShift;
                float _Sheen;
                float _Gloss;
                float _SpecPower;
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
                o.normalWS = TransformObjectToWorldNormal(v.normalOS);
                o.positionCS = TransformWorldToHClip(o.posWS);
                return o;
            }

            half4 frag (Varyings i) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(i);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float3 n = normalize(i.normalWS);
                float3 v = GetWorldSpaceNormalizeViewDir(i.posWS);
                float f = 1.0 - saturate(dot(n, v));

                Light light = GetMainLight();
                float3 l = light.direction;
                float3 h = normalize(l + v);
                float wrap = saturate(dot(n, l) * 0.5 + 0.5);

                // Soft lighting so it still reads as a ball in a dim scene.
                float3 col = _BaseColor.rgb * (0.7 + 0.3 * wrap) * lerp(float3(1, 1, 1), light.color, 0.3);

                // Pearl: pastel pink / aqua / lavender / gold that slides with angle, strongest toward the rim.
                float hue = f * _PearlShift + n.y * 0.15 + dot(n, l) * 0.1;
                float3 iri = 0.5 + 0.5 * cos(6.28318 * (hue + float3(0.0, 0.33, 0.67)));
                float3 pastel = lerp(float3(1, 1, 1), iri, 0.45);
                float pearlMask = _Pearl * lerp(0.3, 1.0, smoothstep(0.0, 0.85, f));
                col = lerp(col, col * pastel * 1.1, pearlMask);

                // Sheen and highlight are off by default (0), matching PearlPill, which has none.
                float sheen = pow(saturate(dot(n, h)), 6.0) * _Sheen;
                float spec = pow(saturate(dot(n, h)), _SpecPower) * _Gloss;
                col += sheen * float3(1.0, 0.97, 0.98) + spec * light.color;

                float rim = pow(f, _RimPower);
                float alpha = lerp(_CenterAlpha, _RimAlpha, rim);
                alpha = saturate(alpha + spec + sheen * 0.1 + pearlMask * rim * 0.2) * _BaseColor.a;
                return half4(col, alpha);
            }
            ENDHLSL
        }
    }
}
