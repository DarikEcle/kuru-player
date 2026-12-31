#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

/// <summary>
/// Import settings for the KURU wordmark. The distance field must stay linear
/// and uncompressed, otherwise the shader's one-pixel coverage ramp breaks.
/// </summary>
public class KuryLogoImporter : AssetPostprocessor
{
    private const string Folder = "Assets/KuruPlayer/Resources/Logo/";

    private void OnPreprocessTexture()
    {
        var path = assetPath.Replace('\\', '/');
        if (!path.StartsWith(Folder))
            return;

        var importer = assetImporter as TextureImporter;
        if (importer == null)
            return;

        var isSdf = path.EndsWith("_sdf.png");

        importer.textureType = TextureImporterType.Default;
        importer.textureShape = TextureImporterShape.Texture2D;
        importer.sRGBTexture = !isSdf;
        importer.alphaSource = TextureImporterAlphaSource.None;
        importer.mipmapEnabled = true;
        importer.filterMode = FilterMode.Bilinear;
        importer.wrapMode = TextureWrapMode.Clamp;
        importer.anisoLevel = 0;
        importer.maxTextureSize = 1024;
        importer.npotScale = TextureImporterNPOTScale.None;
        importer.textureCompression = TextureImporterCompression.Uncompressed;
        importer.isReadable = false;
    }
}
#endif
