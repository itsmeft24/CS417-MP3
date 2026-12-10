using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Extracts all AnimationClips from SukunaAnims.fbx and SatoruAnims.fbx, remaps their curve paths
/// onto Sukuna.fbx and Satoru.fbx's skeletons, and generates Idle-based Walk cycles matched to
/// PlayerLocomotion.moveSpeedMetersPerSec (6.5 m/s) without integrating or enabling them yet.
/// </summary>
public static class CharacterAnimationExtractor
{
    private const float WalkSpeedMetersPerSec = 6.5f;
    private const float FullStrideLengthMeters = 3.5f; // ~1.75 m per step at brisk 6.5 m/s pace
    private const float SampleFps = 60f;

    [MenuItem("Tools/JJK/Extract Character Animations & Build Walk Cycles")]
    public static void ExtractAll()
    {
        var log = new StringBuilder();
        ProcessCharacter(
            log,
            "Sukuna",
            "Assets/Characters/Sukuna/Sukuna.fbx",
            "Assets/Characters/Sukuna/SukunaAnims.fbx",
            "Assets/Characters/Sukuna/Animations");

        ProcessCharacter(
            log,
            "Satoru",
            "Assets/Characters/Satoru/Satoru.fbx",
            "Assets/Characters/Satoru/SatoruAnims.fbx",
            "Assets/Characters/Satoru/Animations");

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[CharacterAnimationExtractor]\n" + log);
    }

    public static string ExtractAllWithReport()
    {
        var log = new StringBuilder();
        ProcessCharacter(
            log,
            "Sukuna",
            "Assets/Characters/Sukuna/Sukuna.fbx",
            "Assets/Characters/Sukuna/SukunaAnims.fbx",
            "Assets/Characters/Sukuna/Animations");

        ProcessCharacter(
            log,
            "Satoru",
            "Assets/Characters/Satoru/Satoru.fbx",
            "Assets/Characters/Satoru/SatoruAnims.fbx",
            "Assets/Characters/Satoru/Animations");

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        return log.ToString();
    }

    private static void ProcessCharacter(
        StringBuilder log,
        string charName,
        string modelPath,
        string animsPath,
        string outDir)
    {
        log.AppendLine($"=== {charName} ===");

        // 1. Ensure character FBX has Generic Avatar so clips can play cleanly when later wired
        var modelImp = AssetImporter.GetAtPath(modelPath) as ModelImporter;
        if (modelImp != null)
        {
            bool changed = false;
            if (modelImp.animationType != ModelImporterAnimationType.Generic)
            {
                modelImp.animationType = ModelImporterAnimationType.Generic;
                changed = true;
            }
            if (modelImp.avatarSetup != ModelImporterAvatarSetup.CreateFromThisModel)
            {
                modelImp.avatarSetup = ModelImporterAvatarSetup.CreateFromThisModel;
                changed = true;
            }
            if (changed)
            {
                modelImp.SaveAndReimport();
                log.AppendLine($"  Reimported {modelPath} with Generic Avatar.");
            }
        }

        var modelGo = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
        var animsGo = AssetDatabase.LoadAssetAtPath<GameObject>(animsPath);
        if (modelGo == null || animsGo == null)
        {
            log.AppendLine($"  ERROR: Missing FBX ({modelPath} or {animsPath}).");
            return;
        }

        EnsureFolder(outDir);

        // 2. Detect skeleton prefix mismatch (e.g., SK_CP_020_10/ or SK_CP_050_00/ vs root)
        var modelPaths = new HashSet<string>();
        CollectTransformPaths(modelGo.transform, "", modelPaths);

        string detectedPrefix = DetectSkeletonPrefix(modelGo.transform, animsGo.transform, modelPaths);
        log.AppendLine($"  Detected curve path prefix: '{detectedPrefix}'");

        // 3. Extract and remap every AnimationClip from *Anims.fbx
        var srcClips = AssetDatabase.LoadAllAssetsAtPath(animsPath)
            .OfType<AnimationClip>()
            .Where(c => c != null && !c.name.StartsWith("__preview__", StringComparison.OrdinalIgnoreCase))
            .ToList();

        AnimationClip idleClip = null;
        foreach (var src in srcClips)
        {
            string cleanName = SanitizeClipName(src.name);
            string outPath = $"{outDir}/{charName}_{cleanName}.anim";

            bool shouldLoop =
                cleanName.IndexOf("Idle", StringComparison.OrdinalIgnoreCase) >= 0 ||
                cleanName.IndexOf("Walk", StringComparison.OrdinalIgnoreCase) >= 0 ||
                cleanName.IndexOf("Run", StringComparison.OrdinalIgnoreCase) >= 0 ||
                cleanName.IndexOf("Loop", StringComparison.OrdinalIgnoreCase) >= 0;

            var extracted = ExtractRemappedClip(src, detectedPrefix, modelPaths, outPath, shouldLoop);
            log.AppendLine($"  Extracted '{outPath}' (len={extracted.length:F3}s, fps={extracted.frameRate}, loop={shouldLoop})");

            if (idleClip == null && cleanName.IndexOf("Idle", StringComparison.OrdinalIgnoreCase) >= 0)
                idleClip = extracted;
        }

        if (idleClip == null && srcClips.Count > 0)
        {
            // Fallback to first extracted clip if none had "Idle" in its name
            string fallbackName = SanitizeClipName(srcClips[0].name);
            idleClip = AssetDatabase.LoadAssetAtPath<AnimationClip>($"{outDir}/{charName}_{fallbackName}.anim");
        }

        // 4. Synthesize simple looping Walk cycle based on Idle pose matched to 6.5 m/s walking speed
        string walkPath = $"{outDir}/{charName}_Walk.anim";
        var walkClip = GenerateIdleBasedWalkClip(modelGo, idleClip, walkPath, log);
        if (walkClip != null)
            log.AppendLine($"  Generated '{walkPath}' (len={walkClip.length:F3}s, matched to {WalkSpeedMetersPerSec:F1} m/s)");
    }

    private static AnimationClip ExtractRemappedClip(
        AnimationClip src,
        string prefix,
        HashSet<string> validModelPaths,
        string outPath,
        bool loopTime)
    {
        var dst = new AnimationClip
        {
            name = Path.GetFileNameWithoutExtension(outPath),
            frameRate = src.frameRate > 0f ? src.frameRate : SampleFps,
            wrapMode = loopTime ? WrapMode.Loop : WrapMode.Once
        };

        var bindings = AnimationUtility.GetCurveBindings(src);
        foreach (var b in bindings)
        {
            var curve = AnimationUtility.GetEditorCurve(src, b);
            var remapped = b;

            if (!string.IsNullOrEmpty(prefix))
            {
                string candidate = string.IsNullOrEmpty(b.path) ? prefix : (prefix + "/" + b.path);
                if (validModelPaths.Contains(candidate))
                    remapped.path = candidate;
                else if (validModelPaths.Contains(b.path))
                    remapped.path = b.path;
                else
                    remapped.path = candidate;
            }

            AnimationUtility.SetEditorCurve(dst, remapped, curve);
        }

        var settings = AnimationUtility.GetAnimationClipSettings(src);
        settings.loopTime = loopTime;
        AnimationUtility.SetAnimationClipSettings(dst, settings);

        if (File.Exists(outPath))
            AssetDatabase.DeleteAsset(outPath);
        AssetDatabase.CreateAsset(dst, outPath);
        return AssetDatabase.LoadAssetAtPath<AnimationClip>(outPath);
    }

    private static AnimationClip GenerateIdleBasedWalkClip(
        GameObject modelPrefab,
        AnimationClip idleClip,
        string outPath,
        StringBuilder log)
    {
        float cycleDuration = FullStrideLengthMeters / WalkSpeedMetersPerSec; // ~0.538s at 6.5 m/s
        int steps = Mathf.Max(16, Mathf.RoundToInt(cycleDuration * SampleFps));
        cycleDuration = steps / SampleFps; // exact integer frame count at 60 fps

        var walkClip = new AnimationClip
        {
            name = Path.GetFileNameWithoutExtension(outPath),
            frameRate = SampleFps,
            wrapMode = WrapMode.Loop
        };

        // Instantiate temporary model to sample exact Idle pose and compute true anatomical world axes
        var inst = (GameObject)PrefabUtility.InstantiatePrefab(modelPrefab);
        inst.hideFlags = HideFlags.HideAndDontSave;
        inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        inst.transform.localScale = Vector3.one;

        try
        {
            if (idleClip != null)
                idleClip.SampleAnimation(inst, 0f);

            // Capture static Idle curves for all bones from the Idle clip (so upper body / hands keep Idle pose)
            var animatedPaths = new HashSet<string>();

            Transform pelvis = FindBoneByKeywords(inst.transform, "waist", "pelvis", "hips", "jointroot");
            Transform spine  = FindBoneByKeywords(inst.transform, "spine2", "spine_02", "spine1", "spine_01", "spine", "chest");
            Transform lThigh = FindBoneByKeywords(inst.transform, "l_thigh", "l_upleg", "l_leg_a", "l_leg", "thigh_l");
            Transform rThigh = FindBoneByKeywords(inst.transform, "r_thigh", "r_upleg", "r_leg_a", "r_leg", "thigh_r");
            Transform lKnee  = FindBoneByKeywords(inst.transform, "l_knee", "l_shin", "l_calf", "l_lowleg", "l_leg_b", "calf_l");
            Transform rKnee  = FindBoneByKeywords(inst.transform, "r_knee", "r_shin", "r_calf", "r_lowleg", "r_leg_b", "calf_r");
            Transform lFoot  = FindBoneByKeywords(inst.transform, "l_foot", "l_ankle", "foot_l");
            Transform rFoot  = FindBoneByKeywords(inst.transform, "r_foot", "r_ankle", "foot_r");

            log.AppendLine($"  Walk bones: pelvis={pelvis?.name}, spine={spine?.name}, L=({lThigh?.name},{lKnee?.name},{lFoot?.name}), R=({rThigh?.name},{rKnee?.name},{rFoot?.name})");

            // Copy constant t=0 Idle pose curves for every bone first
            if (idleClip != null)
            {
                foreach (var b in AnimationUtility.GetCurveBindings(idleClip))
                {
                    var srcCurve = AnimationUtility.GetEditorCurve(idleClip, b);
                    float v0 = srcCurve.Evaluate(0f);
                    var flat = new AnimationCurve(
                        new Keyframe(0f, v0),
                        new Keyframe(cycleDuration, v0));
                    AnimationUtility.SetEditorCurve(walkClip, b, flat);
                }
            }

            // World-space anatomical axes relative to character root (facing +Z, right +X, up +Y)
            Vector3 charRight = inst.transform.right;
            Vector3 charUp = inst.transform.up;

            // Helper to bake a bone's local rotation curve by applying world-space pitch & yaw deltas onto its Idle rotation
            void BakeLegOrTorsoRotation(Transform bone, Func<float, float> pitchDegFn, Func<float, float> yawDegFn)
            {
                if (bone == null) return;
                string path = GetRelativePath(inst.transform, bone);
                animatedPaths.Add(path);

                Quaternion baseLocalRot = bone.localRotation;
                Vector3 localRightAxis = bone.InverseTransformDirection(charRight).normalized;
                Vector3 localUpAxis = bone.InverseTransformDirection(charUp).normalized;

                var rx = new AnimationCurve();
                var ry = new AnimationCurve();
                var rz = new AnimationCurve();
                var rw = new AnimationCurve();

                Quaternion prevQ = baseLocalRot;
                for (int i = 0; i <= steps; i++)
                {
                    float tNorm = (float)i / steps;
                    float time = tNorm * cycleDuration;
                    float phase = tNorm * Mathf.PI * 2f;

                    Quaternion q = baseLocalRot;
                    if (pitchDegFn != null)
                        q = q * Quaternion.AngleAxis(pitchDegFn(phase), localRightAxis);
                    if (yawDegFn != null)
                        q = q * Quaternion.AngleAxis(yawDegFn(phase), localUpAxis);

                    // Ensure shortest-path quaternion hemisphere continuity
                    if (i > 0 && Quaternion.Dot(prevQ, q) < 0f)
                        q = new Quaternion(-q.x, -q.y, -q.z, -q.w);
                    prevQ = q;

                    rx.AddKey(time, q.x);
                    ry.AddKey(time, q.y);
                    rz.AddKey(time, q.z);
                    rw.AddKey(time, q.w);
                }

                AnimationUtility.SetEditorCurve(walkClip, EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalRotation.x"), rx);
                AnimationUtility.SetEditorCurve(walkClip, EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalRotation.y"), ry);
                AnimationUtility.SetEditorCurve(walkClip, EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalRotation.z"), rz);
                AnimationUtility.SetEditorCurve(walkClip, EditorCurveBinding.FloatCurve(path, typeof(Transform), "m_LocalRotation.w"), rw);
            }

            // Pelvis bob (2x stride frequency) + gentle yaw
            if (pelvis != null)
            {
                string pelvisPath = GetRelativePath(inst.transform, pelvis);
                Vector3 basePos = pelvis.localPosition;
                Vector3 localUpInParent = pelvis.parent != null
                    ? pelvis.parent.InverseTransformDirection(charUp)
                    : charUp;
                Vector3 localRightInParent = pelvis.parent != null
                    ? pelvis.parent.InverseTransformDirection(charRight)
                    : charRight;

                // Determine bone-space scale for 0.04m vertical bob
                float bobMag = 0.04f * (pelvis.lossyScale.y > 20f ? 1f : 1f);
                Vector3 bobVec = pelvis.parent != null
                    ? pelvis.parent.InverseTransformVector(charUp * 0.04f)
                    : charUp * 0.04f;
                Vector3 swayVec = pelvis.parent != null
                    ? pelvis.parent.InverseTransformVector(charRight * 0.025f)
                    : charRight * 0.025f;

                var px = new AnimationCurve();
                var py = new AnimationCurve();
                var pz = new AnimationCurve();
                for (int i = 0; i <= steps; i++)
                {
                    float tNorm = (float)i / steps;
                    float time = tNorm * cycleDuration;
                    float phase = tNorm * Mathf.PI * 2f;

                    float bob = -Mathf.Cos(phase * 2f) * 0.5f; // highest at mid-stance, lowest at double-support
                    float sway = Mathf.Sin(phase);
                    Vector3 p = basePos + bobVec * bob + swayVec * sway;

                    px.AddKey(time, p.x);
                    py.AddKey(time, p.y);
                    pz.AddKey(time, p.z);
                }

                AnimationUtility.SetEditorCurve(walkClip, EditorCurveBinding.FloatCurve(pelvisPath, typeof(Transform), "m_LocalPosition.x"), px);
                AnimationUtility.SetEditorCurve(walkClip, EditorCurveBinding.FloatCurve(pelvisPath, typeof(Transform), "m_LocalPosition.y"), py);
                AnimationUtility.SetEditorCurve(walkClip, EditorCurveBinding.FloatCurve(pelvisPath, typeof(Transform), "m_LocalPosition.z"), pz);

                BakeLegOrTorsoRotation(pelvis, null, phase => Mathf.Sin(phase) * 5f);
            }

            // Counter-twist upper spine slightly against pelvis yaw
            BakeLegOrTorsoRotation(spine, phase => 4f, phase => -Mathf.Sin(phase) * 6f);

            // Thighs: negative pitch swings leg forward (+Z), positive swings back (-Z)
            BakeLegOrTorsoRotation(lThigh, phase => -Mathf.Sin(phase) * 32f, null);
            BakeLegOrTorsoRotation(rThigh, phase => -Mathf.Sin(phase + Mathf.PI) * 32f, null);

            // Knees: always bend backward (+pitch), peaking during swing recovery
            BakeLegOrTorsoRotation(lKnee, phase => Mathf.Max(0f, Mathf.Sin(phase - 0.9f)) * 52f + 6f, null);
            BakeLegOrTorsoRotation(rKnee, phase => Mathf.Max(0f, Mathf.Sin(phase + Mathf.PI - 0.9f)) * 52f + 6f, null);

            // Ankles: gentle heel-strike & toe-off pitch
            BakeLegOrTorsoRotation(lFoot, phase => Mathf.Sin(phase - 0.4f) * 14f, null);
            BakeLegOrTorsoRotation(rFoot, phase => Mathf.Sin(phase + Mathf.PI - 0.4f) * 14f, null);
        }
        finally
        {
            UnityEngine.Object.DestroyImmediate(inst);
        }

        var settings = AnimationUtility.GetAnimationClipSettings(walkClip);
        settings.loopTime = true;
        AnimationUtility.SetAnimationClipSettings(walkClip, settings);

        if (File.Exists(outPath))
            AssetDatabase.DeleteAsset(outPath);
        AssetDatabase.CreateAsset(walkClip, outPath);
        return AssetDatabase.LoadAssetAtPath<AnimationClip>(outPath);
    }

    private static string DetectSkeletonPrefix(Transform modelRoot, Transform animsRoot, HashSet<string> modelPaths)
    {
        var animsPaths = new HashSet<string>();
        CollectTransformPaths(animsRoot, "", animsPaths);

        int directHits = animsPaths.Count(p => modelPaths.Contains(p));
        string bestPrefix = "";
        int bestHits = directHits;

        for (int i = 0; i < modelRoot.childCount; i++)
        {
            string candidate = modelRoot.GetChild(i).name;
            int hits = animsPaths.Count(p => modelPaths.Contains(candidate + "/" + p));
            if (hits > bestHits)
            {
                bestHits = hits;
                bestPrefix = candidate;
            }
        }
        return bestPrefix;
    }

    private static Transform FindBoneByKeywords(Transform root, params string[] keywords)
    {
        var all = root.GetComponentsInChildren<Transform>(true);
        foreach (string kw in keywords)
        {
            foreach (Transform t in all)
            {
                if (string.Equals(t.name, kw, StringComparison.OrdinalIgnoreCase))
                    return t;
            }
        }
        foreach (string kw in keywords)
        {
            foreach (Transform t in all)
            {
                if (t.name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    return t;
            }
        }
        return null;
    }

    private static string GetRelativePath(Transform root, Transform target)
    {
        var stack = new Stack<string>();
        Transform cur = target;
        while (cur != null && cur != root)
        {
            stack.Push(cur.name);
            cur = cur.parent;
        }
        return string.Join("/", stack);
    }

    private static void CollectTransformPaths(Transform t, string prefix, HashSet<string> set)
    {
        foreach (Transform c in t)
        {
            string p = string.IsNullOrEmpty(prefix) ? c.name : prefix + "/" + c.name;
            set.Add(p);
            CollectTransformPaths(c, p, set);
        }
    }

    private static string SanitizeClipName(string raw)
    {
        int pipe = raw.LastIndexOf('|');
        string s = pipe >= 0 && pipe + 1 < raw.Length ? raw.Substring(pipe + 1) : raw;
        foreach (char c in Path.GetInvalidFileNameChars())
            s = s.Replace(c, '_');
        return s.Trim();
    }

    private static void EnsureFolder(string assetPath)
    {
        if (AssetDatabase.IsValidFolder(assetPath))
            return;
        string parent = Path.GetDirectoryName(assetPath)?.Replace('\\', '/');
        string folderName = Path.GetFileName(assetPath);
        if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
            EnsureFolder(parent);
        AssetDatabase.CreateFolder(parent, folderName);
    }
}
