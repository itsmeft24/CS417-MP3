using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

public static class ShibuyaEnvironmentSetup
{
    private const string TexturesFolder = "Assets/Worlds/Shibuya/Textures";
    private const string MaterialsFolder = "Assets/Worlds/Shibuya/Materials";
    private const string ShibuyaFolder = "Assets/Worlds/Shibuya";

    private const string SkyboxShaderName = "Skybox/JJK_Shibuya_Night";
    private const string SkyboxShaderPath = "Assets/Shaders/JJK_Shibuya_Skybox.shader";
    private const string SkyboxMatPath = "Assets/Worlds/Shibuya/Materials/M_Shibuya_Skybox.mat";
    private const string GlobalVolumeProfilePath = "Assets/Worlds/Shibuya/Shibuya_GlobalVolumeProfile.asset";

    private const string FModelMap15Dir = @"C:\Apps\FModel\Output\Exports\Jujutsu Kaisen CC\Content\Maps\MAP_15";
    private const string FModelMap15TexturesDir = @"C:\Apps\FModel\Output\Exports\Jujutsu Kaisen CC\Content\Maps\MAP_15\Textures";

    private const string RigRootName = "Shibuya_EnvironmentRig";

    [MenuItem("Tools/Shibuya/Setup Skybox, Lighting, Fog & Reflections")]
    public static void Run()
    {
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

        // 1. Copy & configure cubemaps (T_Common_HDR + T_BF_150_SceneCapture_01A..D if exported)
        var cubemaps = ImportAndConfigureCubemaps();

        // 2. Create & assign Shibuya Skybox material
        Material skyboxMat = CreateOrUpdateSkyboxMaterial();
        if (skyboxMat != null)
            RenderSettings.skybox = skyboxMat;

        // 3. Locate SHIBUYA root transform in active scene for exact coordinate alignment
        Transform shibuyaRoot = FindShibuyaRoot();
        float unitScale = 1.0f;
        if (shibuyaRoot != null)
        {
            unitScale = Mathf.Abs(shibuyaRoot.lossyScale.x);
            if (unitScale < 0.0001f) unitScale = 1.0f;
            Debug.Log($"[ShibuyaEnvironmentSetup] Aligning to '{shibuyaRoot.name}' (pos={shibuyaRoot.position}, rot={shibuyaRoot.rotation.eulerAngles}, scale={unitScale}).");
        }
        else
        {
            Debug.LogWarning("[ShibuyaEnvironmentSetup] Could not find SHIBUYA mesh hierarchy in the active scene; placing rig at world origin (1:1 meters).");
        }

        // 4. Configure RenderSettings (Ambient GI, Reflections, scale-aware Fog)
        ConfigureRenderSettings(cubemaps, unitScale);

        // 5. Recreate Shibuya_EnvironmentRig in active scene
        GameObject existingRig = GameObject.Find(RigRootName);
        if (existingRig != null)
            UnityEngine.Object.DestroyImmediate(existingRig);

        GameObject rigRoot = new GameObject(RigRootName);
        DisableDefaultSceneLighting();

        // 6. Directional Light (Moonlight from MAP_15_Environment.json)
        CreateDirectionalMoonLight(rigRoot.transform, shibuyaRoot);

        // 7. LightBuild Rig (2 SpotLights + 30 RectLights from MAP_15_LightBuild.json)
        int lightCount = CreateLightBuildRig(rigRoot.transform, shibuyaRoot, unitScale);

        // 8. 6 Reflection Probes (SphereReflectionCapture_0..5 from MAP_15_Environment.json)
        int probeCount = CreateReflectionProbes(rigRoot.transform, shibuyaRoot, unitScale, cubemaps);

        // 9. URP Global Post-Process Volume (from MAP_15_Environment.json PostProcessVolume_0)
        CreateGlobalPostProcessVolume(rigRoot.transform);

        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();

        Debug.Log(
            $"[ShibuyaEnvironmentSetup] Complete! " +
            $"Skybox='{SkyboxMatPath}', Cubemaps loaded={cubemaps.Count}, " +
            $"Lights created={lightCount + 1} (1 Directional + {lightCount} LightBuild), " +
            $"Reflection Probes={probeCount}, Fog + Global Volume configured."
        );
    }

    private static Dictionary<string, Cubemap> ImportAndConfigureCubemaps()
    {
        var result = new Dictionary<string, Cubemap>(StringComparer.OrdinalIgnoreCase);
        string[] candidateStems =
        {
            "T_Common_HDR",
            "T_BF_150_SceneCapture_01A",
            "T_BF_150_SceneCapture_01B",
            "T_BF_150_SceneCapture_01C",
            "T_BF_150_SceneCapture_01D"
        };

        string[] exts = { ".hdr", ".exr", ".png" };
        bool copiedAny = false;

        // Copy T_BF_150_SceneCapture_* from FModel if present and not yet in project
        if (Directory.Exists(FModelMap15TexturesDir))
        {
            foreach (string stem in candidateStems)
            {
                foreach (string ext in exts)
                {
                    string src = Path.Combine(FModelMap15TexturesDir, stem + ext);
                    string dst = Path.Combine(TexturesFolder, stem + ext);
                    if (File.Exists(src) && !File.Exists(dst))
                    {
                        File.Copy(src, dst, true);
                        copiedAny = true;
                    }
                }
            }
        }

        if (copiedAny)
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

        foreach (string stem in candidateStems)
        {
            foreach (string ext in exts)
            {
                string assetPath = $"{TexturesFolder}/{stem}{ext}";
                if (!File.Exists(assetPath))
                    continue;

                var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
                if (importer != null)
                {
                    bool changed = false;
                    if (importer.textureShape != TextureImporterShape.TextureCube)
                    {
                        importer.textureShape = TextureImporterShape.TextureCube;
                        changed = true;
                    }
                    if (importer.generateCubemap != TextureImporterGenerateCubemap.AutoCubemap)
                    {
                        importer.generateCubemap = TextureImporterGenerateCubemap.AutoCubemap;
                        changed = true;
                    }
                    if (changed)
                        importer.SaveAndReimport();
                }

                Cubemap cube = AssetDatabase.LoadAssetAtPath<Cubemap>(assetPath);
                if (cube != null && !result.ContainsKey(stem))
                    result[stem] = cube;
            }
        }

        return result;
    }

    private static Material CreateOrUpdateSkyboxMaterial()
    {
        Shader shader = Shader.Find(SkyboxShaderName);
        if (shader == null)
            shader = AssetDatabase.LoadAssetAtPath<Shader>(SkyboxShaderPath);

        if (shader == null)
        {
            Debug.LogError($"[ShibuyaEnvironmentSetup] Skybox shader '{SkyboxShaderName}' not found at '{SkyboxShaderPath}'.");
            return null;
        }

        Material mat = AssetDatabase.LoadAssetAtPath<Material>(SkyboxMatPath);
        if (mat == null)
        {
            mat = new Material(shader);
            AssetDatabase.CreateAsset(mat, SkyboxMatPath);
        }
        else
        {
            mat.shader = shader;
        }

        // Exact MI_BF_150_Sky parameters (UE linear values converted to sRGB via .gamma for Unity Material.SetColor)
        mat.SetColor("_TopColor", new Color(0.000711f, 0.001665f, 0.003f, 1f).gamma);
        mat.SetColor("_SkyColor", new Color(0.00375f, 0.004013f, 0.005f, 1f).gamma);
        mat.SetColor("_MiddleColor", new Color(0.086456f, 0.1f, 0.092099f, 1f).gamma);
        mat.SetColor("_HorizonColor", new Color(0.041667f, 0.041124f, 0.039497f, 1f).gamma);
        mat.SetColor("_OverallColor", Color.white);
        mat.SetFloat("_TopVolume", 0.3f);
        mat.SetFloat("_MiddleVolume", 0.4f);
        mat.SetFloat("_HorizonFalloff", 20.0f);
        mat.SetFloat("_HorizonPower", 0.5f);

        Texture2D cloudTex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{TexturesFolder}/T_VB_010_Sky.png");
        Texture2D moonTex = AssetDatabase.LoadAssetAtPath<Texture2D>($"{TexturesFolder}/T_Moon_Light.png");
        mat.SetTexture("_CloudTex", cloudTex);
        mat.SetTexture("_MoonTex", moonTex);

        mat.SetColor("_CloudColor01", new Color(0.0f, 0.0f, 0.0f, 1f).gamma);
        mat.SetColor("_CloudColor02", new Color(0.02832f, 0.031074f, 0.046875f, 1f).gamma);
        mat.SetColor("_CloudColor03", new Color(0.030436f, 0.03125f, 0.027181f, 1f).gamma);
        mat.SetColor("_CloudColor04", new Color(0.004136f, 0.002658f, 0.005208f, 1f).gamma);
        mat.SetFloat("_CloudOpacity", 1.0f);
        mat.SetFloat("_CloudSpeed01", 7.0f);
        mat.SetFloat("_CloudSpeed02", 3.0f);
        mat.SetFloat("_NoisePower01", 0.4f);
        mat.SetFloat("_NoisePower02", 0.16f);

        // UE Moon_Position = (0.055, -1.47, 0.84) -> Unity normalized direction
        Vector3 moonDir = new Vector3(-0.055f, 0.84f, 1.47f).normalized;
        mat.SetVector("_MoonDirection", new Vector4(moonDir.x, moonDir.y, moonDir.z, 0f));
        mat.SetColor("_MoonColor", new Color(0.015228f, 0.019766f, 0.036458f, 1f).gamma);
        mat.SetColor("_MoonCloudColor", new Color(0.015124f, 0.016181f, 0.020833f, 1f).gamma);
        mat.SetFloat("_MoonBrightness", 10.0f);
        mat.SetFloat("_MoonLightPower", 0.032f);
        mat.SetFloat("_MoonLightScale", 1.04f);
        mat.SetFloat("_MoonCloudPower", 7.823904f);
        mat.SetFloat("_MoonCloudScale", 16.529211f);
        mat.SetFloat("_Rotation", 4.0f); // SM_SkySphere Yaw = -4 deg
        mat.SetFloat("_Exposure", 1.5f);

        EditorUtility.SetDirty(mat);
        return mat;
    }

    private static void ConfigureRenderSettings(Dictionary<string, Cubemap> cubemaps, float unitScale)
    {
        // Ambient lighting (from SkyLightComponent: LightColor=#ACACAC, LowerHemisphere=#212121)
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.ambientSkyColor = new Color(0.28f, 0.32f, 0.38f, 1f);
        RenderSettings.ambientEquatorColor = new Color(0.18f, 0.20f, 0.24f, 1f);
        RenderSettings.ambientGroundColor = new Color(0.08f, 0.08f, 0.10f, 1f);
        RenderSettings.ambientIntensity = 1.0f;

        // Default environment reflection cubemap (prefer T_BF_150_SceneCapture_01D or 01A, else T_Common_HDR)
        Cubemap envCube = null;
        if (cubemaps.TryGetValue("T_BF_150_SceneCapture_01D", out var cD)) envCube = cD;
        else if (cubemaps.TryGetValue("T_BF_150_SceneCapture_01A", out var cA)) envCube = cA;
        else if (cubemaps.TryGetValue("T_Common_HDR", out var cCommon)) envCube = cCommon;

        if (envCube != null)
        {
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            RenderSettings.customReflectionTexture = envCube;
        }
        else
        {
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
        }
        RenderSettings.reflectionIntensity = 0.85f;

        // Scale-aware Fog (UE StartDistance=3000cm=30m, Cutoff=200000cm=2000m, Inscattering=#202227)
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.125f, 0.133f, 0.153f, 1f); // sRGB #202227
        RenderSettings.fogStartDistance = 30f * unitScale;
        RenderSettings.fogEndDistance = 1200f * unitScale;
    }

    private static Transform FindShibuyaRoot()
    {
        // Find a known mesh from SHIBUYA.fbx and walk up to its scene root
        string[] probeNames = { "VG_010_01I2", "BF_150_01A", "BF_150_00", "SHIBUYA" };
        foreach (string name in probeNames)
        {
            GameObject go = GameObject.Find(name);
            if (go != null)
            {
                Transform t = go.transform;
                while (t.parent != null)
                    t = t.parent;
                return t;
            }
        }
        return null;
    }

    private static Vector3 UeLocationToUnityWorld(Vector3 ueCm, Transform shibuyaRoot)
    {
        // Verified via VG_010_01I2: UE (X, Y, Z) cm -> SHIBUYA local (-X*0.01, -Y*0.01, Z*0.01)
        Vector3 localPos = new Vector3(-ueCm.x * 0.01f, -ueCm.y * 0.01f, ueCm.z * 0.01f);
        if (shibuyaRoot != null)
            return shibuyaRoot.TransformPoint(localPos);

        // Fallback standard UE -> Unity world (Y-up meters)
        return new Vector3(-ueCm.x * 0.01f, ueCm.z * 0.01f, -ueCm.y * 0.01f);
    }

    private static Quaternion UeRotationToUnityWorld(float pitchDeg, float yawDeg, float rollDeg, Transform shibuyaRoot)
    {
        // Unreal forward is +X; compute UE forward/up vectors from (Pitch, Yaw, Roll), then map to Unity
        float p = pitchDeg * Mathf.Deg2Rad;
        float y = yawDeg * Mathf.Deg2Rad;

        float cp = Mathf.Cos(p), sp = Mathf.Sin(p);
        float cy = Mathf.Cos(y), sy = Mathf.Sin(y);

        // UE forward (+X rotated by Pitch around Y, Yaw around Z)
        Vector3 ueForward = new Vector3(cp * cy, cp * sy, sp);
        Vector3 ueUp = new Vector3(-sp * cy, -sp * sy, cp);

        Vector3 localFwd = new Vector3(-ueForward.x, -ueForward.y, ueForward.z);
        Vector3 localUp = new Vector3(-ueUp.x, -ueUp.y, ueUp.z);

        Vector3 worldFwd, worldUp;
        if (shibuyaRoot != null)
        {
            worldFwd = shibuyaRoot.TransformDirection(localFwd).normalized;
            worldUp = shibuyaRoot.TransformDirection(localUp).normalized;
        }
        else
        {
            worldFwd = new Vector3(-ueForward.x, ueForward.z, -ueForward.y).normalized;
            worldUp = new Vector3(-ueUp.x, ueUp.z, -ueUp.y).normalized;
        }

        if (worldFwd.sqrMagnitude < 0.0001f)
            return Quaternion.Euler(50f, -30f, 0f);
        return Quaternion.LookRotation(worldFwd, worldUp);
    }

    private static void DisableDefaultSceneLighting()
    {
        GameObject defaultSun = GameObject.Find("Directional Light");
        if (defaultSun != null)
            defaultSun.SetActive(false);

        GameObject defaultVolume = GameObject.Find("Global Volume");
        if (defaultVolume != null)
            defaultVolume.SetActive(false);
    }

    private static void CreateDirectionalMoonLight(Transform parent, Transform shibuyaRoot)
    {
        // From MAP_15_Environment.json: Intensity=4.0, LightColor=#6D7F89, Pitch=-62.597935, Yaw=60.0
        GameObject go = new GameObject("Shibuya_DirectionalLight_Moon");
        go.transform.SetParent(parent, false);
        go.transform.position = UeLocationToUnityWorld(new Vector3(1700f, -1000f, 3500f), shibuyaRoot);
        go.transform.rotation = UeRotationToUnityWorld(-62.597935f, 60.0f, 0f, shibuyaRoot);

        Light light = go.AddComponent<Light>();
        light.type = LightType.Directional;
        light.color = new Color(109f / 255f, 127f / 255f, 137f / 255f, 1f); // #6D7F89
        light.intensity = 2.2f;
        light.shadows = LightShadows.Soft;
        light.shadowStrength = 0.85f;
        light.lightmapBakeType = LightmapBakeType.Mixed;

        RenderSettings.sun = light;
    }

    private static int CreateLightBuildRig(Transform parent, Transform shibuyaRoot, float unitScale)
    {
        string jsonPath = Path.Combine(FModelMap15Dir, "MAP_15_LightBuild.json");
        if (!File.Exists(jsonPath))
        {
            Debug.LogWarning($"[ShibuyaEnvironmentSetup] '{jsonPath}' not found; skipping LightBuild lights.");
            return 0;
        }

        GameObject container = new GameObject("Shibuya_LightBuild");
        container.transform.SetParent(parent, false);

        string text = File.ReadAllText(jsonPath);
        int created = 0;

        // Parse each top-level JSON object block for SpotLightComponent and RectLightComponent
        foreach (string block in SplitTopLevelJsonObjects(text))
        {
            bool isSpot = block.Contains("\"Type\": \"SpotLightComponent\"");
            bool isRect = block.Contains("\"Type\": \"RectLightComponent\"");
            if (!isSpot && !isRect)
                continue;

            string outerName = ExtractRegexGroup(block, "\"Outer\"\\s*:\\s*\\{[^}]*\"ObjectName\"\\s*:\\s*\"[^\"]*'[^.]*\\.([^']+)'\"");
            if (string.IsNullOrEmpty(outerName))
                outerName = isSpot ? $"SpotLight_{created}" : $"RectLight_{created}";

            Vector3 ueLoc = ExtractUeVector3(block, "RelativeLocation", Vector3.zero);
            Vector3 ueRot = ExtractUeRotator(block, "RelativeRotation", Vector3.zero);
            Color color = ExtractUeColor(block, "LightColor", Color.white);
            float intensity = ExtractFloat(block, "Intensity", isSpot ? 250f : 100f);
            float radiusCm = ExtractFloat(block, "AttenuationRadius", 2000f);

            GameObject go = new GameObject(outerName);
            go.transform.SetParent(container.transform, false);
            go.transform.position = UeLocationToUnityWorld(ueLoc, shibuyaRoot);
            go.transform.rotation = UeRotationToUnityWorld(ueRot.x, ueRot.y, ueRot.z, shibuyaRoot);

            Light light = go.AddComponent<Light>();
            light.color = color;
            light.range = (radiusCm * 0.01f) * unitScale;

            if (isSpot)
            {
                light.type = LightType.Spot;
                light.lightmapBakeType = LightmapBakeType.Mixed;
                float innerCone = ExtractFloat(block, "InnerConeAngle", 20f);
                float outerCone = ExtractFloat(block, "OuterConeAngle", 44f);
                light.spotAngle = Mathf.Clamp(outerCone * 2f, 10f, 170f);
                light.innerSpotAngle = Mathf.Clamp(innerCone * 2f, 5f, light.spotAngle);
                // Calibrate UE Candelas to URP Spot intensity
                light.intensity = Mathf.Clamp(intensity * 0.05f, 1f, 50f);
                light.shadows = LightShadows.Soft;
            }
            else
            {
                light.type = LightType.Rectangle;
                light.lightmapBakeType = LightmapBakeType.Baked;
                float widthM = (ExtractFloat(block, "SourceWidth", 500f) * 0.01f) * unitScale;
                float heightM = (ExtractFloat(block, "SourceHeight", 500f) * 0.01f) * unitScale;
                light.areaSize = new Vector2(Mathf.Max(0.1f, widthM), Mathf.Max(0.1f, heightM));
                light.intensity = Mathf.Clamp(intensity * 0.025f, 0.5f, 15f);
            }

            created++;
        }

        return created;
    }

    private static int CreateReflectionProbes(
        Transform parent,
        Transform shibuyaRoot,
        float unitScale,
        Dictionary<string, Cubemap> cubemaps)
    {
        GameObject container = new GameObject("Shibuya_ReflectionProbes");
        container.transform.SetParent(parent, false);

        // Exact 6 SphereReflectionCapture actors from MAP_15_Environment.json
        var probes = new (string name, Vector3 uePosCm, float radiusCm, string cubeStem, int importance)[]
        {
            ("ReflectionProbe_10_Global", new Vector3(-40f, 450f, 300f), 30000f, "T_BF_150_SceneCapture_01D", 1),
            ("ReflectionProbe_20_02", new Vector3(-6140f, 5250f, 300f), 4000f, "T_BF_150_SceneCapture_01B", 2),
            ("ReflectionProbe_20_01", new Vector3(-3734f, 1290f, 300f), 2400f, "T_BF_150_SceneCapture_01B", 2),
            ("ReflectionProbe_30_01", new Vector3(4590f, 10880f, 300f), 5203.1f, "T_BF_150_SceneCapture_01C", 2),
            ("ReflectionProbe_30_02", new Vector3(4290f, 2765f, 300f), 5203.1f, "T_BF_150_SceneCapture_01C", 2),
            ("ReflectionProbe_30_03", new Vector3(2555f, 515f, 300f), 3000f, "T_BF_150_SceneCapture_01C", 2),
        };

        foreach (var p in probes)
        {
            GameObject go = new GameObject(p.name);
            go.transform.SetParent(container.transform, false);
            go.transform.position = UeLocationToUnityWorld(p.uePosCm, shibuyaRoot);

            ReflectionProbe probe = go.AddComponent<ReflectionProbe>();
            float diameter = (p.radiusCm * 2f * 0.01f) * unitScale;
            probe.size = new Vector3(diameter, Mathf.Min(diameter, 60f * unitScale), diameter);
            probe.importance = p.importance;
            probe.intensity = 1.0f;
            probe.boxProjection = false;

            if (cubemaps.TryGetValue(p.cubeStem, out Cubemap customCube))
            {
                probe.mode = ReflectionProbeMode.Custom;
                probe.customBakedTexture = customCube;
            }
            else
            {
                probe.mode = ReflectionProbeMode.Baked;
                probe.resolution = 256;
            }
        }

        return probes.Length;
    }

    private static void CreateGlobalPostProcessVolume(Transform parent)
    {
        VolumeProfile profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(GlobalVolumeProfilePath);
        if (profile == null)
        {
            profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, GlobalVolumeProfilePath);
        }

        // Tonemapping (ACES — matches UE Filmic Tonemapper)
        if (!profile.TryGet(out Tonemapping tonemapping))
            tonemapping = profile.Add<Tonemapping>(true);
        tonemapping.mode.overrideState = true;
        tonemapping.mode.value = TonemappingMode.ACES;

        // White Balance (UE WhiteTemp = 6700K -> slightly warm shift in URP)
        if (!profile.TryGet(out WhiteBalance wb))
            wb = profile.Add<WhiteBalance>(true);
        wb.temperature.overrideState = true;
        wb.temperature.value = 3.0f;

        // Color Adjustments (UE ColorContrast = 1.25 -> URP Contrast +25)
        if (!profile.TryGet(out ColorAdjustments colorAdj))
            colorAdj = profile.Add<ColorAdjustments>(true);
        colorAdj.contrast.overrideState = true;
        colorAdj.contrast.value = 25.0f;
        colorAdj.postExposure.overrideState = true;
        colorAdj.postExposure.value = 0.25f;

        // Bloom (calibrated for URP from UE PostProcessVolume_0)
        if (!profile.TryGet(out Bloom bloom))
            bloom = profile.Add<Bloom>(true);
        bloom.threshold.overrideState = true;
        bloom.threshold.value = 0.9f;
        bloom.intensity.overrideState = true;
        bloom.intensity.value = 0.65f;
        bloom.scatter.overrideState = true;
        bloom.scatter.value = 0.7f;

        EditorUtility.SetDirty(profile);

        GameObject volGo = new GameObject("Shibuya_GlobalVolume");
        volGo.transform.SetParent(parent, false);
        Volume vol = volGo.AddComponent<Volume>();
        vol.isGlobal = true;
        vol.priority = 10f;
        vol.sharedProfile = profile;
    }

    // ---- Lightweight JSON parsing helpers (zero external dependencies) ----

    private static IEnumerable<string> SplitTopLevelJsonObjects(string json)
    {
        int depth = 0;
        int start = -1;
        bool inString = false;
        bool escape = false;

        for (int i = 0; i < json.Length; i++)
        {
            char c = json[i];
            if (escape) { escape = false; continue; }
            if (c == '\\' && inString) { escape = true; continue; }
            if (c == '"') { inString = !inString; continue; }
            if (inString) continue;

            if (c == '{')
            {
                if (depth == 0) start = i;
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0 && start >= 0)
                {
                    yield return json.Substring(start, i - start + 1);
                    start = -1;
                }
            }
        }
    }

    private static string ExtractRegexGroup(string text, string pattern)
    {
        Match m = Regex.Match(text, pattern, RegexOptions.Singleline);
        return m.Success ? m.Groups[1].Value : null;
    }

    private static float ExtractFloat(string text, string key, float fallback)
    {
        Match m = Regex.Match(text, $"\"{key}\"\\s*:\\s*([-+0-9.eE]+)");
        if (m.Success && float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v))
            return v;
        return fallback;
    }

    private static Vector3 ExtractUeVector3(string text, string key, Vector3 fallback)
    {
        Match m = Regex.Match(text, $"\"{key}\"\\s*:\\s*\\{{([^}}]*)\\}}", RegexOptions.Singleline);
        if (!m.Success) return fallback;
        string body = m.Groups[1].Value;
        return new Vector3(
            ExtractFloat(body, "X", fallback.x),
            ExtractFloat(body, "Y", fallback.y),
            ExtractFloat(body, "Z", fallback.z)
        );
    }

    private static Vector3 ExtractUeRotator(string text, string key, Vector3 fallback)
    {
        Match m = Regex.Match(text, $"\"{key}\"\\s*:\\s*\\{{([^}}]*)\\}}", RegexOptions.Singleline);
        if (!m.Success) return fallback;
        string body = m.Groups[1].Value;
        return new Vector3(
            ExtractFloat(body, "Pitch", fallback.x),
            ExtractFloat(body, "Yaw", fallback.y),
            ExtractFloat(body, "Roll", fallback.z)
        );
    }

    private static Color ExtractUeColor(string text, string key, Color fallback)
    {
        Match m = Regex.Match(text, $"\"{key}\"\\s*:\\s*\\{{([^}}]*)\\}}", RegexOptions.Singleline);
        if (!m.Success) return fallback;
        string body = m.Groups[1].Value;
        float r = ExtractFloat(body, "R", 255f) / 255f;
        float g = ExtractFloat(body, "G", 255f) / 255f;
        float b = ExtractFloat(body, "B", 255f) / 255f;
        return new Color(r, g, b, 1f);
    }
}
