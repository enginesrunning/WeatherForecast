// Globe tile: the map texture, with the surface raised by the terrain height stored in the mesh,
// and day and night from the sun (set by SunClock; without it the globe is drawn fully lit, as before),
// and in the Temperature map mode, temperature colours on top (set by TemperatureLayer).
// TEXCOORD1.x = ground height in metres (sea floor is flattened to sea level), TEXCOORD1.y = 1 for skirt vertices.
// _GlobeHeightScale (set by GlobeBuilder every frame) = globe units per metre, exaggeration included.
// _HeightMul = 0 draws a tile flat (used for coarse tiles drawn underneath sharper ones).
// _TileRect (set by GlobeBuilder per tile) = west longitude, south latitude, size in degrees; used to find the city lights.
Shader "WeatherReport/GlobeTile"
{
    Properties
    {
        _BaseMap ("Texture", 2D) = "white" {}
        _HeightMul ("Height multiplier", Float) = 1
        _Sink ("Sink below surface", Float) = 0
        [HideInInspector] _TileRect ("Tile west, south, size (degrees)", Vector) = (-180, -90, 360, 0)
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
            TEXTURE2D(_NightLightsMap);
            SAMPLER(sampler_NightLightsMap);
            TEXTURE2D(_TempMapA);
            SAMPLER(sampler_TempMapA);
            TEXTURE2D(_TempMapB);
            SAMPLER(sampler_TempMapB);
            TEXTURE2D(_TempRamp);
            SAMPLER(sampler_TempRamp);

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                float _HeightMul;
                float _Sink;
                float4 _TileRect;
            CBUFFER_END

            float _GlobeHeightScale;
            float _GlobeSkirtDepth;

            // Day and night, set by SunClock every frame. _DayNightOn = 0 (no SunClock in the scene) = fully lit.
            float _DayNightOn;
            float3 _SunDirection;      // unit vector from the globe's centre towards the sun
            float _NightBrightness;
            float3 _NightTint;
            float _SunShading;
            float _TwilightGlow;
            float3 _CityLightsColor;   // colour x intensity
            float _CityLightsGamma;

            // Temperature, set by TemperatureLayer every frame. _TempOn = 0 outside the Temperature map mode.
            float _TempOn;
            float _TempBlend;          // 0 = the hour before (A), 1 = the hour after (B)
            float4 _TempUV;            // longitude, latitude -> texture coordinates: xy = scale, zw = offset
            float4 _TempDecode;        // texture value 0..1 -> degrees C: x = scale, y = offset
            float4 _TempRange;         // x = coldest colour stop (degrees C), y = 1 / (hottest - coldest)
            float _TempOpacity;
            float _TempNightLight;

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
                float3 up : TEXCOORD1;     // straight up from the globe's centre (ignores mountains)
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
                OUT.up = TransformObjectToWorldNormal(IN.normalOS);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float4 colour = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, IN.uv);

                // This pixel's longitude and latitude, worked out from the tile's own corner and size,
                // so there is no seam at the date line.
                float lon = _TileRect.x + IN.uv.x * _TileRect.z;
                float lat = _TileRect.y + IN.uv.y * _TileRect.z;

                float3 result = colour.rgb;
                float day = 1.0;

                if (_DayNightOn > 0.5)
                {
                    // Sine of the sun's height above the horizon here: 1 = overhead, 0 = on the horizon, negative = below.
                    float sunHeight = dot(normalize(IN.up), _SunDirection);

                    // Daylight fades out between the sun 9 degrees above and 6 degrees below the horizon (dusk).
                    day = smoothstep(-0.10, 0.15, sunHeight);
                    // A little darker where the sun is low, so the globe looks round.
                    float shade = lerp(1.0 - _SunShading, 1.0, sqrt(saturate(sunHeight)));
                    // Warm, orange light near sunrise and sunset.
                    float low = day * (1.0 - smoothstep(0.0, 0.3, sunHeight));
                    float3 sunColour = lerp(float3(1.0, 1.0, 1.0), float3(1.0, 0.62, 0.38), low * _TwilightGlow);
                    float3 light = day * shade * sunColour + (1.0 - day) * _NightBrightness * _NightTint;

                    // City lights: one picture of the whole world, longitude -180..180 left to right, latitude -90..90 bottom to top.
                    float2 worldUV = float2((lon + 180.0) / 360.0, (lat + 90.0) / 180.0);
                    float lights = SAMPLE_TEXTURE2D(_NightLightsMap, sampler_NightLightsMap, worldUV).r;
                    // Lights switch on as the sun sinks below the horizon.
                    float dark = 1.0 - smoothstep(-0.12, 0.02, sunHeight);
                    float3 glow = pow(max(lights, 1e-5), _CityLightsGamma) * dark * _CityLightsColor;

                    result = colour.rgb * light + glow;
                }

                if (_TempOn > 0.5)
                {
                    // Temperature here, blended between the hour before and the hour after.
                    float2 tempUV = float2(lon, lat) * _TempUV.xy + _TempUV.zw;
                    float before = SAMPLE_TEXTURE2D(_TempMapA, sampler_TempMapA, tempUV).r;
                    float after = SAMPLE_TEXTURE2D(_TempMapB, sampler_TempMapB, tempUV).r;
                    float celsius = lerp(before, after, _TempBlend) * _TempDecode.x + _TempDecode.y;

                    // Its colour on the scale (coldest stop on the left of the colour strip, hottest on the right).
                    float x = saturate((celsius - _TempRange.x) * _TempRange.y);
                    float3 tint = SAMPLE_TEXTURE2D(_TempRamp, sampler_TempRamp, float2(x * (255.0 / 256.0) + 0.5 / 256.0, 0.5)).rgb;

                    // Dimmer on the night side, but still readable.
                    result = lerp(result, tint * lerp(_TempNightLight, 1.0, day), _TempOpacity);
                }

                return half4(result, colour.a);
            }
            ENDHLSL
        }
    }
}
