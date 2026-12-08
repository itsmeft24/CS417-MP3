using System;
using System.Collections.Generic;
using System.IO;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.Rendering.Universal;

public static class SukunaXRSetup
{
    private const string PrefabPath = "Assets/Characters/Sukuna/Sukuna.prefab";
    private const string ManifestPath = "Assets/Plugins/Android/AndroidManifest.xml";
    private const string XrOriginName = "XR Origin (Sukuna)";

    [MenuItem("Tools/Sukuna/Setup XR Origin & Quest 3 Body Tracking")]
    public static void Run()
    {
        // 1. Enable Meta Quest 3 Body Tracking in OVRProjectConfig & AndroidManifest.xml
        EnableMetaBodyTrackingProjectSettings();

        // 2. Configure Sukuna.prefab with SukunaBodyTrackingDriver and hide non-arm/hand meshes by default
        int visibleCount = 0;
        int hiddenCount = 0;
        ConfigureSukunaPrefab(out visibleCount, out hiddenCount);

        // 3. Ensure scene Sukuna is linked to Sukuna.prefab
        GameObject sceneSukuna = GameObject.Find("Sukuna");
        if (sceneSukuna == null)
        {
            GameObject prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (prefab != null)
            {
                sceneSukuna = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                sceneSukuna.name = "Sukuna";
            }
        }

        if (sceneSukuna == null)
        {
            Debug.LogError("[SukunaXRSetup] Could not find or instantiate 'Sukuna' in the active scene.");
            return;
        }

        // Apply default mesh visibility on the scene instance as well
        var driver = sceneSukuna.GetComponent<SukunaBodyTrackingDriver>();
        if (driver == null)
            driver = sceneSukuna.AddComponent<SukunaBodyTrackingDriver>();
        driver.hideNonArmMeshes = true;
        driver.ApplyMeshVisibility();

        // Detect Sukuna's true world scale (SK_CP_020_10 is imported at 100x = cm-to-units, matching Shibuya MAP_15)
        float worldScale = DetectCharacterWorldScale(sceneSukuna);

        // 4. Create or update XR Origin (Sukuna) aligned to Sukuna's transform and scale
        GameObject xrOriginGo = GameObject.Find(XrOriginName);
        if (xrOriginGo != null)
            UnityEngine.Object.DestroyImmediate(xrOriginGo);

        DisableOtherMainCameras();

        xrOriginGo = new GameObject(XrOriginName);
        xrOriginGo.transform.position = sceneSukuna.transform.position;
        xrOriginGo.transform.rotation = sceneSukuna.transform.rotation;
        xrOriginGo.transform.localScale = Vector3.one * worldScale;

        XROrigin xrOrigin = xrOriginGo.AddComponent<XROrigin>();
        xrOrigin.RequestedTrackingOriginMode = XROrigin.TrackingOriginMode.Floor;
        xrOrigin.CameraYOffset = 0f;

        OVRManager ovrManager = xrOriginGo.AddComponent<OVRManager>();
        ovrManager.trackingOriginType = OVRManager.TrackingOrigin.FloorLevel;

        OVRBody ovrBody = xrOriginGo.AddComponent<OVRBody>();

        // Camera Offset
        GameObject camOffsetGo = new GameObject("Camera Offset");
        camOffsetGo.transform.SetParent(xrOriginGo.transform, false);
        camOffsetGo.transform.localPosition = Vector3.zero;
        camOffsetGo.transform.localRotation = Quaternion.identity;
        xrOrigin.CameraFloorOffsetObject = camOffsetGo;

        // XR Main Camera (localPosition y=1.62 in tracking meters -> 162 units at 100x scale = Sukuna eye height)
        GameObject camGo = new GameObject("Main Camera");
        camGo.tag = "MainCamera";
        camGo.transform.SetParent(camOffsetGo.transform, false);
        camGo.transform.localPosition = new Vector3(0f, 1.62f, 0f);

        Camera cam = camGo.AddComponent<Camera>();
        cam.nearClipPlane = 0.05f * worldScale;
        cam.farClipPlane = 5000f * worldScale;
        camGo.AddComponent<AudioListener>();
        var urpCam = camGo.AddComponent<UniversalAdditionalCameraData>();
        urpCam.renderPostProcessing = true;

        TrackedPoseDriver tpd = camGo.AddComponent<TrackedPoseDriver>();
        tpd.trackingType = TrackedPoseDriver.TrackingType.RotationAndPosition;
        tpd.updateType = TrackedPoseDriver.UpdateType.UpdateAndBeforeRender;

        var posAction = new InputAction("HMD Position", InputActionType.Value, "<XRHMD>/devicePosition");
        var rotAction = new InputAction("HMD Rotation", InputActionType.Value, "<XRHMD>/deviceRotation");
        tpd.positionInput = new InputActionProperty(posAction);
        tpd.rotationInput = new InputActionProperty(rotAction);

        xrOrigin.Camera = cam;

        // 5. Wire XR Origin & OVRBody into SukunaBodyTrackingDriver
        driver.ovrBody = ovrBody;
        driver.trackingSpace = camOffsetGo.transform;
        driver.xrCamera = camGo.transform;
        driver.rigController = sceneSukuna.GetComponent<SukunaRigController>();
        driver.autoDetectHeadHeight = true;
        driver.enableControllerIkFallback = true;
        driver.headToRootOffset = new Vector3(0f, -1.62f * worldScale, -0.08f * worldScale);
        EditorUtility.SetDirty(driver);

        // 6. Wire SukunaGestureRecognizer (Domain Expansion / Dismantle / Fist + Elbow World Space Canvas)
        var gesture = sceneSukuna.GetComponent<SukunaGestureRecognizer>();
        if (gesture == null)
            gesture = sceneSukuna.AddComponent<SukunaGestureRecognizer>();
        gesture.bodyDriver = driver;
        gesture.xrCamera = camGo.transform;
        EditorUtility.SetDirty(gesture);

        // 7. Wire SukunaDismantleLauncher (single-slash Dismantle projectile)
        var dismantle = sceneSukuna.GetComponent<SukunaDismantleLauncher>();
        if (dismantle == null)
            dismantle = sceneSukuna.AddComponent<SukunaDismantleLauncher>();
        dismantle.gestureRecognizer = gesture;
        dismantle.xrCamera = camGo.transform;
        EditorUtility.SetDirty(dismantle);

        EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
        AssetDatabase.SaveAssets();

        Debug.Log(
            $"[SukunaXRSetup] Complete! " +
            $"Detected Sukuna worldScale={worldScale:F1} (XR Origin scaled to match). " +
            $"BodyTracking enabled in OVRProjectConfig & AndroidManifest.xml. " +
            $"Sukuna.prefab meshes: {visibleCount} visible (arms/hands), {hiddenCount} hidden by default."
        );
    }

    private static void EnableMetaBodyTrackingProjectSettings()
    {
        // Set OVRProjectConfig.bodyTrackingSupport = Supported
        try
        {
            OVRProjectConfig cfg = OVRProjectConfig.CachedProjectConfig;
            if (cfg != null && cfg.bodyTrackingSupport == OVRProjectConfig.FeatureSupport.None)
            {
                cfg.bodyTrackingSupport = OVRProjectConfig.FeatureSupport.Supported;
                OVRProjectConfig.CommitProjectConfig(cfg);
                Debug.Log("[SukunaXRSetup] Set OVRProjectConfig.bodyTrackingSupport = Supported.");
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[SukunaXRSetup] Could not update OVRProjectConfig automatically: {ex.Message}");
        }

        // Ensure BODY_TRACKING permission & feature exist in AndroidManifest.xml
        if (File.Exists(ManifestPath))
        {
            string xml = File.ReadAllText(ManifestPath);
            bool modified = false;

            const string permLine = "  <uses-permission android:name=\"com.oculus.permission.BODY_TRACKING\" />";
            const string featLine = "  <uses-feature android:name=\"com.oculus.software.body_tracking\" android:required=\"false\" />";

            if (!xml.Contains("com.oculus.permission.BODY_TRACKING"))
            {
                xml = xml.Replace("</manifest>", permLine + Environment.NewLine + "</manifest>");
                modified = true;
            }
            if (!xml.Contains("com.oculus.software.body_tracking"))
            {
                xml = xml.Replace("</manifest>", featLine + Environment.NewLine + "</manifest>");
                modified = true;
            }

            if (modified)
            {
                File.WriteAllText(ManifestPath, xml);
                Debug.Log("[SukunaXRSetup] Added BODY_TRACKING permission and feature to AndroidManifest.xml.");
            }
        }
    }

    private static void ConfigureSukunaPrefab(out int visibleCount, out int hiddenCount)
    {
        visibleCount = 0;
        hiddenCount = 0;

        if (!File.Exists(PrefabPath))
        {
            Debug.LogWarning($"[SukunaXRSetup] Prefab not found at '{PrefabPath}'.");
            return;
        }

        var visibleNames = new List<string>();
        var hiddenNames = new List<string>();

        using (var scope = new PrefabUtility.EditPrefabContentsScope(PrefabPath))
        {
            GameObject root = scope.prefabContentsRoot;
            var driver = root.GetComponent<SukunaBodyTrackingDriver>();
            if (driver == null)
                driver = root.AddComponent<SukunaBodyTrackingDriver>();

            driver.rigController = root.GetComponent<SukunaRigController>();
            driver.hideNonArmMeshes = true;
            driver.visibleMeshKeywords = new[] { "_Arms", "_Hands", "_Skin" };
            driver.ApplyMeshVisibility();

            var gesture = root.GetComponent<SukunaGestureRecognizer>();
            if (gesture == null)
                gesture = root.AddComponent<SukunaGestureRecognizer>();
            gesture.bodyDriver = driver;

            var dismantle = root.GetComponent<SukunaDismantleLauncher>();
            if (dismantle == null)
                dismantle = root.AddComponent<SukunaDismantleLauncher>();
            dismantle.gestureRecognizer = gesture;

            foreach (SkinnedMeshRenderer smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr.enabled)
                {
                    smr.updateWhenOffscreen = true;
                    visibleCount++;
                    visibleNames.Add(smr.gameObject.name);
                }
                else
                {
                    hiddenCount++;
                    hiddenNames.Add(smr.gameObject.name);
                }
            }
        }

        Debug.Log($"[SukunaXRSetup] Visible arm/hand meshes ({visibleCount}): {string.Join(", ", visibleNames)}");
        Debug.Log($"[SukunaXRSetup] Hidden body meshes ({hiddenCount}): {string.Join(", ", hiddenNames)}");
    }

    private static float DetectCharacterWorldScale(GameObject sukunaRoot)
    {
        Animator anim = sukunaRoot.GetComponent<Animator>();
        Transform head = anim != null && anim.isHuman ? anim.GetBoneTransform(HumanBodyBones.Head) : null;
        if (head == null)
        {
            foreach (Transform t in sukunaRoot.GetComponentsInChildren<Transform>(true))
            {
                if (string.Equals(t.name, "head", StringComparison.OrdinalIgnoreCase))
                {
                    head = t;
                    break;
                }
            }
        }

        if (head != null)
        {
            float headHeight = head.position.y - sukunaRoot.transform.position.y;
            if (headHeight > 20f)
                return 100f; // cm-scale character matching Shibuya MAP_15
        }
        return 1f;
    }

    private static void DisableOtherMainCameras()
    {
        foreach (Camera cam in UnityEngine.Object.FindObjectsByType<Camera>())
        {
            if (cam.CompareTag("MainCamera") && cam.transform.root.name != XrOriginName)
            {
                cam.gameObject.SetActive(false);
                Debug.Log($"[SukunaXRSetup] Disabled previous Main Camera '{cam.gameObject.name}'.");
            }
        }
    }
}
