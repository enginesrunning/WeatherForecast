// Globe tile: unlit texture, with the surface raised by the terrain height stored in the mesh.
// TEXCOORD1.x = ground height in metres (sea floor is flattened to sea level), TEXCOORD1.y = 1 for skirt vertices.
// _GlobeHeightScale (set by GlobeBuilder every frame) = globe units per metre, exaggeration included.
// _HeightMul = 0 draws a tile flat (used for coarse tiles drawn underneath sharper ones).
Shader "WeatherReport/GlobeTile"
{
    Properties
    {
        _BaseMap ("Texture", 2D) = "white" {}
        _HeightMul ("Height multiplier", Float) = 1
        _Sink ("Sink below surface", Float) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "RenderPipeline" = "UniversalPipeline" "Queue" = "Geometry" }

        Pass
        {
            Name "Unlit"
            Tags { "LightMode" = "UniversalForward" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _HeightMul;
                float _Sink;
            CBUFFER_END

            float _GlobeHeightScale;
            float _GlobeSkirtDepth;

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                float2 terrain : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionHCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 up = normalize(IN.normalOS);
                float raise = max(IN.terrain.x, 0.0) * _GlobeHeightScale * _HeightMul;
                float skirt = IN.terrain.y * _GlobeSkirtDepth;
                float3 pos = IN.positionOS.xyz + up * (raise - skirt - _Sink);
                OUT.positionHCS = TransformObjectToHClip(pos);
                OUT.uv = IN.uv;
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                return SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv);
            }
            ENDHLSL
        }
    }
}
