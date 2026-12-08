using System;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class SukunaPrefabSetup
{
    private const string FbxPath = "Assets/Characters/Sukuna/Sukuna.fbx";
    private const string PrefabPath = "Assets/Characters/Sukuna/Sukuna.prefab";
    private const string ControllerPath = "Assets/Characters/Sukuna/Animations/SukunaController.controller";

    [MenuItem("Tools/Sukuna/Sync Scene Sukuna to Prefab & Audit Rig")]
    public static void Run()
    {
        // 1. Verify FBX ModelImporter settings (Humanoid + all bones exposed for code)
        var importer = AssetImporter.GetAtPath(FbxPath) as ModelImporter;
        if (importer != null)
        {
            bool changed = false;
            if (importer.animationType != ModelImporterAnimationType.Human)
            {
                importer.animationType = ModelImporterAnimationType.Human;
                changed = true;
            }
            if (importer.optimizeGameObjects)
            {
                importer.optimizeGameObjects = false;
                changed = true;
            }
            if (changed)
                importer.SaveAndReimport();
        }

        // 2. Ensure IKPass is enabled on Base Layer of SukunaController.controller
        var controller = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
        if (controller != null && controller.layers.Length > 0)
        {
            var layers = controller.layers;
            if (!layers[0].iKPass)
            {
                layers[0].iKPass = true;
                controller.layers = layers;
                EditorUtility.SetDirty(controller);
            }
        }

        // 3. Load Sukuna.prefab and ensure SukunaRigController + Animator are properly wired
        GameObject prefabAsset = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
        if (prefabAsset == null)
        {
            Debug.LogError($"[SukunaPrefabSetup] Could not load prefab at '{PrefabPath}'.");
            return;
        }

        using (var scope = new PrefabUtility.EditPrefabContentsScope(PrefabPath))
        {
            GameObject root = scope.prefabContentsRoot;
            Animator anim = root.GetComponent<Animator>();
            if (anim == null)
                anim = root.AddComponent<Animator>();

            if (controller != null)
                anim.runtimeAnimatorController = controller;
            anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            anim.applyRootMotion = false;

            SukunaRigController rigCtrl = root.GetComponent<SukunaRigController>();
            if (rigCtrl == null)
                rigCtrl = root.AddComponent<SukunaRigController>();
            rigCtrl.animator = anim;
        }

        AssetDatabase.SaveAssets();
        prefabAsset = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);

        // 4. Replace raw Sukuna.fbx instance in the active scene with Sukuna.prefab at the exact same Transform
        GameObject sceneSukuna = GameObject.Find("Sukuna");
        if (sceneSukuna != null)
        {
            GameObject currentSource = PrefabUtility.GetCorrespondingObjectFromSource(sceneSukuna);
            bool alreadyLinked = currentSource == prefabAsset;

            if (!alreadyLinked)
            {
                Transform parent = sceneSukuna.transform.parent;
                Vector3 pos = sceneSukuna.transform.position;
                Quaternion rot = sceneSukuna.transform.rotation;
                Vector3 scale = sceneSukuna.transform.localScale;
                int siblingIndex = sceneSukuna.transform.GetSiblingIndex();

                GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(prefabAsset);
                instance.name = "Sukuna";
                instance.transform.SetParent(parent, false);
                instance.transform.position = pos;
                instance.transform.rotation = rot;
                instance.transform.localScale = scale;
                instance.transform.SetSiblingIndex(siblingIndex);

                Undo.RegisterCreatedObjectUndo(instance, "Replace Sukuna with Prefab");
                Undo.DestroyObjectImmediate(sceneSukuna);
                sceneSukuna = instance;

                EditorSceneManager.MarkSceneDirty(EditorSceneManager.GetActiveScene());
                Debug.Log($"[SukunaPrefabSetup] Linked scene 'Sukuna' to '{PrefabPath}' at pos={pos}, rot={rot.eulerAngles}, scale={scale}.");
            }
            else
            {
                Debug.Log($"[SukunaPrefabSetup] Scene 'Sukuna' is already linked to '{PrefabPath}'.");
            }
        }
        else
        {
            Debug.LogWarning("[SukunaPrefabSetup] No GameObject named 'Sukuna' found in the active scene.");
        }

        // 5. Audit skeleton & Avatar on the prefab
        AuditRig(sceneSukuna != null ? sceneSukuna : prefabAsset);
    }

    private static void AuditRig(GameObject target)
    {
        Animator anim = target.GetComponent<Animator>();
        SkinnedMeshRenderer[] renderers = target.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        Transform[] allTransforms = target.GetComponentsInChildren<Transform>(true);

        int mappedHumanBones = 0;
        int missingRequired = 0;
        HumanBodyBones[] required =
        {
            HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest,
            HumanBodyBones.Neck, HumanBodyBones.Head,
            HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand,
            HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, HumanBodyBones.RightHand,
            HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot,
            HumanBodyBones.RightUpperLeg, HumanBodyBones.RightLowerLeg, HumanBodyBones.RightFoot
        };

        if (anim != null && anim.isHuman)
        {
            foreach (HumanBodyBones hb in Enum.GetValues(typeof(HumanBodyBones)))
            {
                if (hb == HumanBodyBones.LastBone) continue;
                if (anim.GetBoneTransform(hb) != null)
                    mappedHumanBones++;
            }

            foreach (HumanBodyBones req in required)
            {
                if (anim.GetBoneTransform(req) == null)
                {
                    missingRequired++;
                    Debug.LogWarning($"[SukunaPrefabSetup] Missing required Humanoid bone: {req}");
                }
            }
        }

        Debug.Log(
            $"[SukunaPrefabSetup] Rig Audit -> " +
            $"AvatarValid={(anim != null && anim.avatar != null && anim.avatar.isValid)}, " +
            $"IsHuman={(anim != null && anim.isHuman)}, " +
            $"HumanoidBonesMapped={mappedHumanBones}/55 (MissingRequired={missingRequired}), " +
            $"TotalExposedTransforms={allTransforms.Length}, " +
            $"SkinnedMeshRenderers={renderers.Length}, " +
            $"Controller={(anim != null && anim.runtimeAnimatorController != null ? anim.runtimeAnimatorController.name : "NONE")}."
        );
    }
}
