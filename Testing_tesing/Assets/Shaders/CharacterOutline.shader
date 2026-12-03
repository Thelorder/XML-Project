// Colored outline around a character (inverted hull): the mesh is drawn again, pushed outwards
// along its normals by a fixed number of pixels and with front faces culled, so only a rim shows.
// Used as an extra material on each renderer by Dialog.CharacterOutline.
Shader "Dialog/CharacterOutline"
{
    Properties
    {
        [HDR] _OutlineColor ("Outline Color", Color) = (1, 0.8, 0.2, 1)
        _OutlineWidth ("Outline Width (pixels)", Float) = 3
        _DepthPush ("Depth Push (m)", Float) = 0.05
        _BaseMap ("Alpha Map (hair)", 2D) = "white" {}
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.4
        [Toggle(_ALPHATEST_ON)] _AlphaClip ("Use Alpha Map", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry+10" }

        Pass
        {
            Name "Outline"
            Tags { "LightMode" = "SRPDefaultUnlit" }
            Cull Front
            ZWrite On
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_instancing
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _OutlineColor;
                float _OutlineWidth;
                float _DepthPush;
                float4 _BaseMap_ST;
                float _Cutoff;
                float _AlphaClip;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                // push the hull a few cm away from the camera so it only shows at the silhouette,
                // not through concave parts of the face (eyes, nose, mouth)
                float3 positionVS = TransformWorldToView(TransformObjectToWorld(input.positionOS.xyz));
                positionVS.z -= _DepthPush;
                float4 positionCS = TransformWViewToHClip(positionVS);
                float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
                float2 normalCS = mul((float3x3)UNITY_MATRIX_VP, normalWS).xy;
                // constant width in pixels, whatever the distance
                float2 offset = normalize(normalCS + 1e-5) * _OutlineWidth * 2.0 / _ScreenParams.xy;
                positionCS.xy += offset * positionCS.w;
                output.positionCS = positionCS;
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                #ifdef _ALPHATEST_ON
                clip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).a - _Cutoff);
                #endif
                return half4(_OutlineColor.rgb, 1);
            }
            ENDHLSL
        }
    }
}
