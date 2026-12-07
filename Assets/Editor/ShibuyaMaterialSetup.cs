using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class ShibuyaMaterialSetup
{
    private const string TexturesFolder = "Assets/Worlds/Shibuya/Textures";
    private const string MaterialsFolder = "Assets/Worlds/Shibuya/Materials";
    private const string ShaderPath = "Assets/Shaders/JJK_URP_ORM.shader";
    private const string ShaderName = "JJK_URP_ORM";
    private const string FModelMapsFolder = @"C:\Apps\FModel\Output\Exports\Jujutsu Kaisen CC\Content\Maps";

    // HDR multiplier for Unreal emissive signs/billboards so they glow cleanly under URP ACES + Bloom
    private const float EmissiveHdrBoost = 2.0f;

    private static readonly Regex BlenderSuffixRegex = new Regex(@"\.\d+$", RegexOptions.Compiled);
    private static readonly Regex VariantIndexRegex = new Regex(@"_\d+$", RegexOptions.Compiled);
    private static readonly Regex JsonTexEntryRegex = new Regex(
        "\"([^\"]+)\"\\s*:\\s*\\{\\s*\"ObjectName\"\\s*:\\s*\"Texture2D'([^']+)'\"",
        RegexOptions.Compiled
    );

    private class FModelMaterialInfo
    {
        public Dictionary<string, string> Textures = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public bool IsMasked;
        public float OpacityMaskClipValue = 0.3333f;
        public bool HasEmissiveColor;
        public Color EmissiveColor = Color.white;
        public float EmissiveStrength = 1.0f;
        public float UvScale = 1.0f;
    }

    [MenuItem("Tools/Shibuya/Configure Textures and Auto-Assign Materials")]
    public static void Run()
    {
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

        int normalMapsUpdated = 0;
        int maskMapsUpdated = 0;
        ConfigureTextureImporters(out normalMapsUpdated, out maskMapsUpdated);

        int totalMaterials = 0;
        int materialsUpdatedByName = 0;
        int materialsUpdatedByJson = 0;
        int materialsUnmatched = 0;
        int emissiveCount = 0;
        int alphaClipCount = 0;
        int uvScaledCount = 0;

        AutoAssignMaterials(
            out totalMaterials,
            out materialsUpdatedByName,
            out materialsUpdatedByJson,
            out materialsUnmatched,
            out emissiveCount,
            out alphaClipCount,
            out uvScaledCount
        );

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        int totalUpdated = materialsUpdatedByName + materialsUpdatedByJson;
        Debug.Log(
            $"[ShibuyaMaterialSetup] Complete! " +
            $"Textures updated: {normalMapsUpdated} normal maps, {maskMapsUpdated} linear ORM mask maps. " +
            $"Materials updated: {totalUpdated} / {totalMaterials} " +
            $"({materialsUpdatedByName} by name, {materialsUpdatedByJson} via FModel JSON; unmatched: {materialsUnmatched}). " +
            $"Applied Emissive: {emissiveCount}, AlphaClip (Masked): {alphaClipCount}, UVScale: {uvScaledCount}."
        );
    }

    private static void ConfigureTextureImporters(out int normalMapsUpdated, out int maskMapsUpdated)
    {
        normalMapsUpdated = 0;
        maskMapsUpdated = 0;

        string[] pngFiles = Directory.GetFiles(TexturesFolder, "*.png", SearchOption.TopDirectoryOnly);
        var toReimport = new List<string>();

        AssetDatabase.StartAssetEditing();
        try
        {
            foreach (string filePath in pngFiles)
            {
                string assetPath = filePath.Replace("\\", "/");
                string fileName = Path.GetFileName(assetPath);

                bool isNormal = fileName.EndsWith("_N.png", StringComparison.OrdinalIgnoreCase);
                bool isMask = fileName.EndsWith("_M.png", StringComparison.OrdinalIgnoreCase);

                if (!isNormal && !isMask)
                    continue;

                var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
                if (importer == null)
                    continue;

                bool changed = false;

                if (isNormal)
                {
                    if (importer.textureType != TextureImporterType.NormalMap)
                    {
                        importer.textureType = TextureImporterType.NormalMap;
                        changed = true;
                    }
                    if (changed)
                        normalMapsUpdated++;
                }
                else if (isMask)
                {
                    if (importer.sRGBTexture)
                    {
                        importer.sRGBTexture = false;
                        changed = true;
                    }
                    if (changed)
                        maskMapsUpdated++;
                }

                if (changed)
                {
                    importer.SaveAndReimport();
                    toReimport.Add(assetPath);
                }
            }
        }
        finally
        {
            AssetDatabase.StopAssetEditing();
        }

        Debug.Log($"[ShibuyaMaterialSetup] Configured texture importers: {normalMapsUpdated} *_N.png set to NormalMap, {maskMapsUpdated} *_M.png set to Linear (sRGBTexture=false). Reimported {toReimport.Count} textures.");
    }

    private static Dictionary<string, string> BuildFModelJsonIndex()
    {
        var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(FModelMapsFolder))
            return index;

        foreach (string filePath in Directory.GetFiles(FModelMapsFolder, "*.json", SearchOption.AllDirectories))
        {
            string stem = Path.GetFileNameWithoutExtension(filePath);
            if (!index.ContainsKey(stem))
                index[stem] = filePath;
        }
        return index;
    }

    private static FModelMaterialInfo ParseFModelJsonInfo(
        string jsonPath,
        Dictionary<string, FModelMaterialInfo> cache)
    {
        if (cache.TryGetValue(jsonPath, out var cached))
            return cached;

        var info = new FModelMaterialInfo();
        string text = File.ReadAllText(jsonPath);

        foreach (Match match in JsonTexEntryRegex.Matches(text))
        {
            string paramName = match.Groups[1].Value;
            string texStem = match.Groups[2].Value;
            if (!info.Textures.ContainsKey(paramName))
                info.Textures[paramName] = texStem + ".png";
        }

        // BlendMode: 1 or "EBlendMode::BLEND_Masked"
        if (Regex.IsMatch(text, "\"BlendMode\"\\s*:\\s*(1|\"EBlendMode::BLEND_Masked\")"))
        {
            info.IsMasked = true;
            Match clipMatch = Regex.Match(text, "\"OpacityMaskClipValue\"\\s*:\\s*([-+0-9.eE]+)");
            if (clipMatch.Success && float.TryParse(clipMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float clipVal))
                info.OpacityMaskClipValue = Mathf.Clamp01(clipVal);
        }

        // Emissive_color (UE linear RGB -> convert via .gamma to sRGB for Unity Material.SetColor)
        Match emColMatch = Regex.Match(text, "\"Emissive_color\"\\s*:\\s*\\{([^}]*)\\}", RegexOptions.Singleline);
        if (emColMatch.Success)
        {
            string body = emColMatch.Groups[1].Value;
            float r = ExtractFloat(body, "R", 1f);
            float g = ExtractFloat(body, "G", 1f);
            float b = ExtractFloat(body, "B", 1f);
            info.HasEmissiveColor = true;
            info.EmissiveColor = new Color(r, g, b, 1f).gamma;
        }

        // Emissive_Strength
        Match emStrMatch = Regex.Match(text, "\"Emissive_Strength\"\\s*:\\s*([-+0-9.eE]+)");
        if (emStrMatch.Success && float.TryParse(emStrMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float emStr))
            info.EmissiveStrength = emStr;

        // UVScale
        Match uvMatch = Regex.Match(text, "\"UVScale\"\\s*:\\s*([-+0-9.eE]+)");
        if (uvMatch.Success && float.TryParse(uvMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float uvScale) && uvScale > 0.001f)
            info.UvScale = uvScale;

        cache[jsonPath] = info;
        return info;
    }

    private static float ExtractFloat(string text, string key, float fallback)
    {
        Match m = Regex.Match(text, $"\"{key}\"\\s*:\\s*([-+0-9.eE]+)");
        if (m.Success && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
            return v;
        return fallback;
    }

    private static string PickFirstParam(Dictionary<string, string> paramMap, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (paramMap.TryGetValue(key, out string fileName) && !string.IsNullOrEmpty(fileName))
                return fileName;
        }
        return null;
    }

    private static void AutoAssignMaterials(
        out int totalMaterials,
        out int materialsUpdatedByName,
        out int materialsUpdatedByJson,
        out int materialsUnmatched,
        out int emissiveCount,
        out int alphaClipCount,
        out int uvScaledCount)
    {
        totalMaterials = 0;
        materialsUpdatedByName = 0;
        materialsUpdatedByJson = 0;
        materialsUnmatched = 0;
        emissiveCount = 0;
        alphaClipCount = 0;
        uvScaledCount = 0;

        Shader shader = Shader.Find(ShaderName);
        if (shader == null)
        {
            shader = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath);
        }

        if (shader == null)
        {
            Debug.LogError($"[ShibuyaMaterialSetup] Could not find shader '{ShaderName}' at '{ShaderPath}'. Aborting material assignment.");
            return;
        }

        // Index all PNG textures in Shibuya/Textures by filename (case-insensitive)
        var texturePathMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string[] pngFiles = Directory.GetFiles(TexturesFolder, "*.png", SearchOption.TopDirectoryOnly);
        foreach (string filePath in pngFiles)
        {
            string assetPath = filePath.Replace("\\", "/");
            string fileName = Path.GetFileName(assetPath);
            texturePathMap[fileName] = assetPath;
        }

        var textureCache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        Texture2D LoadTex(string fileName)
        {
            if (string.IsNullOrEmpty(fileName) || !texturePathMap.TryGetValue(fileName, out string assetPath))
                return null;

            if (!textureCache.TryGetValue(assetPath, out Texture2D tex))
            {
                tex = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
                textureCache[assetPath] = tex;
            }
            return tex;
        }

        var fmodelJsonIndex = BuildFModelJsonIndex();
        var fmodelJsonCache = new Dictionary<string, FModelMaterialInfo>(StringComparer.OrdinalIgnoreCase);

        string[] matFiles = Directory.GetFiles(MaterialsFolder, "*.mat", SearchOption.TopDirectoryOnly);
        totalMaterials = matFiles.Length;

        foreach (string filePath in matFiles)
        {
            string assetPath = filePath.Replace("\\", "/");
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (mat == null)
                continue;

            string rawName = Path.GetFileNameWithoutExtension(assetPath);
            string strippedBlender = BlenderSuffixRegex.Replace(rawName, string.Empty);
            string baseName = strippedBlender.StartsWith("MI_", StringComparison.OrdinalIgnoreCase)
                ? strippedBlender.Substring(3)
                : strippedBlender;

            // Always resolve FModel JSON metadata if available (for Emissive, BlendMode/AlphaClip, UVScale, and texture fallbacks)
            FModelMaterialInfo jsonInfo = null;
            if (fmodelJsonIndex.Count > 0)
            {
                string jsonPath = null;
                if (!fmodelJsonIndex.TryGetValue(strippedBlender, out jsonPath))
                {
                    string strippedVariant = VariantIndexRegex.Replace(strippedBlender, string.Empty);
                    if (!string.Equals(strippedVariant, strippedBlender, StringComparison.Ordinal))
                        fmodelJsonIndex.TryGetValue(strippedVariant, out jsonPath);
                }

                if (!string.IsNullOrEmpty(jsonPath))
                    jsonInfo = ParseFModelJsonInfo(jsonPath, fmodelJsonCache);
            }

            Texture2D baseTex = LoadTex($"T_{baseName}_C.png");
            Texture2D normalTex = LoadTex($"T_{baseName}_N.png");
            Texture2D maskTex = LoadTex($"T_{baseName}_M.png");
            Texture2D emissionTex = LoadTex($"T_{baseName}_E.png");

            bool matchedViaJson = false;

            // Fallback 1: strip trailing _\d+$ variant index (e.g., _01) if no exact match was found
            if (baseTex == null && normalTex == null && maskTex == null && emissionTex == null)
            {
                string fallbackBase = VariantIndexRegex.Replace(baseName, string.Empty);
                if (!string.Equals(fallbackBase, baseName, StringComparison.Ordinal))
                {
                    baseTex = LoadTex($"T_{fallbackBase}_C.png");
                    normalTex = LoadTex($"T_{fallbackBase}_N.png");
                    maskTex = LoadTex($"T_{fallbackBase}_M.png");
                    emissionTex = LoadTex($"T_{fallbackBase}_E.png");
                }
            }

            // Fallback 2: fill in missing textures from FModel Material Instance .json
            if (jsonInfo != null)
            {
                bool hadAnyBeforeJson = baseTex != null || normalTex != null || maskTex != null || emissionTex != null;

                if (baseTex == null)
                    baseTex = LoadTex(PickFirstParam(jsonInfo.Textures, "Color", "PM_Diffuse", "MainTexture"));
                if (normalTex == null)
                    normalTex = LoadTex(PickFirstParam(jsonInfo.Textures, "Normal", "PM_Normals"));
                if (maskTex == null)
                    maskTex = LoadTex(PickFirstParam(jsonInfo.Textures, "Multi"));

                // Always allow FModel JSON to supply Emissive (e.g., MI_OB_150_06A uses T_OB_150_06A_C as Emissive)
                if (emissionTex == null)
                {
                    string emFile = PickFirstParam(jsonInfo.Textures, "Emissive", "PM_Emissive");
                    // T_Common_E.png is solid black (0,0,0), so ignore it
                    if (!string.IsNullOrEmpty(emFile) && !string.Equals(emFile, "T_Common_E.png", StringComparison.OrdinalIgnoreCase))
                        emissionTex = LoadTex(emFile);
                }

                if (!hadAnyBeforeJson && (baseTex != null || normalTex != null || maskTex != null || emissionTex != null))
                    matchedViaJson = true;
            }

            if (baseTex == null && normalTex == null && maskTex == null && emissionTex == null)
            {
                materialsUnmatched++;
                continue;
            }

            mat.shader = shader;
            mat.SetColor("_BaseColor", Color.white);
            mat.SetTexture("_BaseMap", baseTex);

            // Apply UVScale from FModel JSON (e.g., 2.5 on Shibuya road asphalt MI_BF_150_01C/01D)
            float uvScale = jsonInfo != null ? jsonInfo.UvScale : 1.0f;
            mat.SetTextureScale("_BaseMap", new Vector2(uvScale, uvScale));
            if (Mathf.Abs(uvScale - 1.0f) > 0.001f)
                uvScaledCount++;

            mat.SetTexture("_BumpMap", normalTex);
            mat.SetFloat("_BumpScale", 1.0f);

            if (maskTex != null)
            {
                mat.SetTexture("_MaskMap", maskTex);
                mat.SetFloat("_UseMaskMap", 1.0f);
                mat.EnableKeyword("_MASKMAP");
                mat.SetFloat("_Metallic", 1.0f);
                mat.SetFloat("_Smoothness", 1.0f);
                mat.SetFloat("_OcclusionStrength", 1.0f);
            }
            else
            {
                mat.SetTexture("_MaskMap", null);
                mat.SetFloat("_UseMaskMap", 0.0f);
                mat.DisableKeyword("_MASKMAP");
            }

            // Configure Emissive (respecting FModel Emissive_color & Emissive_Strength)
            if (emissionTex != null)
            {
                Color emColor = Color.white;
                float emStrength = 1.0f;
                if (jsonInfo != null)
                {
                    if (jsonInfo.HasEmissiveColor)
                        emColor = jsonInfo.EmissiveColor;
                    emStrength = jsonInfo.EmissiveStrength;
                }

                bool isZeroEmission = (emColor.r + emColor.g + emColor.b) <= 0.001f || emStrength <= 0.001f;
                if (!isZeroEmission)
                {
                    mat.SetTexture("_EmissionMap", emissionTex);
                    mat.SetColor("_EmissionColor", emColor * (emStrength * EmissiveHdrBoost));
                    mat.EnableKeyword("_EMISSION");
                    emissiveCount++;
                }
                else
                {
                    mat.SetTexture("_EmissionMap", null);
                    mat.SetColor("_EmissionColor", Color.black);
                    mat.DisableKeyword("_EMISSION");
                }
            }
            else
            {
                mat.SetTexture("_EmissionMap", null);
                mat.SetColor("_EmissionColor", Color.black);
                mat.DisableKeyword("_EMISSION");
            }

            // Configure Alpha Clipping for UE BLEND_Masked materials (e.g., MI_BF_150_02B crosswalk markings, foliage, signs)
            if (jsonInfo != null && jsonInfo.IsMasked)
            {
                mat.SetFloat("_AlphaClip", 1.0f);
                mat.SetFloat("_Cutoff", jsonInfo.OpacityMaskClipValue);
                mat.EnableKeyword("_ALPHATEST_ON");
                mat.SetOverrideTag("RenderType", "TransparentCutout");
                mat.renderQueue = (int)RenderQueue.AlphaTest;
                alphaClipCount++;
            }
            else
            {
                mat.SetFloat("_AlphaClip", 0.0f);
                mat.DisableKeyword("_ALPHATEST_ON");
                mat.SetOverrideTag("RenderType", "Opaque");
                mat.renderQueue = -1;
            }

            EditorUtility.SetDirty(mat);
            if (matchedViaJson)
                materialsUpdatedByJson++;
            else
                materialsUpdatedByName++;
        }
    }
}
