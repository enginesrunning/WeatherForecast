using UnityEditor;
using UnityEngine;

namespace WeatherReport.EditorTools
{
    /// <summary>
    /// Import settings for the city-lights picture (Resources/Globe/NightLights.png, made by
    /// tools/weatherprep/build_night_lights.py): one grayscale channel, compressed (BC4), up to 16384 px wide,
    /// wrapping round at the date line. Applied on every import, so changes in the Inspector are reset.
    /// </summary>
    public class NightLightsImporter : AssetPostprocessor
    {
        private const string Path = "Assets/_Project/Resources/Globe/NightLights.png";

        private void OnPreprocessTexture()
        {
            if (assetPath != Path) return;
            var importer = (TextureImporter)assetImporter;

            importer.textureType = TextureImporterType.Default;
            importer.textureShape = TextureImporterShape.Texture2D;
            importer.sRGBTexture = false;                  // brightness values; the shader applies its own curve
            importer.alphaSource = TextureImporterAlphaSource.None;
            importer.isReadable = false;
            importer.npotScale = TextureImporterNPOTScale.None;
            importer.mipmapEnabled = true;
            importer.wrapModeU = TextureWrapMode.Repeat;   // longitude wraps round
            importer.wrapModeV = TextureWrapMode.Clamp;    // latitude stops at the poles
            importer.filterMode = FilterMode.Trilinear;
            importer.anisoLevel = 4;
            importer.maxTextureSize = 16384;
            importer.textureCompression = TextureImporterCompression.Compressed;

            TextureImporterPlatformSettings standalone = importer.GetPlatformTextureSettings("Standalone");
            standalone.overridden = true;
            standalone.maxTextureSize = 16384;
            standalone.format = TextureImporterFormat.BC4;   // one channel, 4 bits per pixel
            importer.SetPlatformTextureSettings(standalone);
        }
    }
}
