using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using JJK.Networking;

/// <summary>
/// Builds RemoteSukuna.prefab and RemoteSatoru.prefab under Assets/Networking/Prefabs/
/// with all extracted Idle, Walk, Facial, and SuperCursedEnergy animations pre-wired onto
/// RemotePlayerAvatarController (including Sukuna's upper-body mask on SuperCursedEnergy_02_01).
/// </summary>
public static class RemoteAvatarPrefabBuilder
{
    [MenuItem("Tools/JJK/Build Remote Avatar Prefabs")]
    public static void BuildAll()
    {
        EnsureFolder("Assets/Networking/Resources");

        BuildRemotePrefab(
            "RemoteSukuna",
            PlayableCharacter.Sukuna,
            "Assets/Characters/Sukuna/Sukuna.fbx",
            "Assets/Characters/Sukuna/Animations",
            "Sukuna_AS_CP_020_00",
            "Sukuna_Walk",
            maskSecondDomainClipToUpperBody: true);

        BuildRemotePrefab(
            "RemoteSatoru",
            PlayableCharacter.Gojo,
            "Assets/Characters/Satoru/Satoru.fbx",
            "Assets/Characters/Satoru/Animations",
            "Satoru_AS_CP_050_00",
            "Satoru_Walk",
            maskSecondDomainClipToUpperBody: false);

        AssetDatabase.SaveAssets();
        AssetDatabase.Refresh();
        Debug.Log("[RemoteAvatarPrefabBuilder] Built RemoteSukuna.prefab and RemoteSatoru.prefab under Assets/Networking/Prefabs/.");
    }

    private static void BuildRemotePrefab(
        string prefabName,
        PlayableCharacter character,
        string fbxPath,
        string animDir,
        string clipPrefix,
        string walkClipName,
        bool maskSecondDomainClipToUpperBody)
    {
        var fbx = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
        if (fbx == null)
        {
            Debug.LogError("[RemoteAvatarPrefabBuilder] Missing FBX: " + fbxPath);
            return;
        }

        var avatar = AssetDatabase.LoadAllAssetsAtPath(fbxPath).OfType<Avatar>().FirstOrDefault();

        var inst = (GameObject)PrefabUtility.InstantiatePrefab(fbx);
        inst.name = prefabName;
        try
        {
            var anim = inst.GetComponent<Animator>();
            if (anim == null) anim = inst.AddComponent<Animator>();
            if (avatar != null) anim.avatar = avatar;
            anim.applyRootMotion = false;
            anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            var ctrl = inst.AddComponent<RemotePlayerAvatarController>();
            ctrl.character = character;
            ctrl.maskSecondDomainClipToUpperBody = maskSecondDomainClipToUpperBody;

            ctrl.idleClip            = LoadClip($"{animDir}/{clipPrefix}_Idle_01.anim");
            ctrl.walkClip            = LoadClip($"{animDir}/{walkClipName}.anim");
            ctrl.facialDefaultClip   = LoadClip($"{animDir}/{clipPrefix}_Facial_01_Default_01.anim");
            ctrl.facialBlinkClip     = LoadClip($"{animDir}/{clipPrefix}_Facial_01_Blink_01.anim");
            ctrl.facialAttackClip    = LoadClip($"{animDir}/{clipPrefix}_Facial_01_Attack_01.anim");
            ctrl.facialDamageClip    = LoadClip($"{animDir}/{clipPrefix}_Facial_01_Damage_01.anim");
            ctrl.facialSurprisedClip = LoadClip($"{animDir}/{clipPrefix}_Facial_01_Surprised_01.anim");
            ctrl.domainClip01        = LoadClip($"{animDir}/{clipPrefix}_SuperCursedEnergy_01_01.anim");
            ctrl.domainClip02        = LoadClip($"{animDir}/{clipPrefix}_SuperCursedEnergy_02_01.anim");
            ctrl.domainClip03        = LoadClip($"{animDir}/{clipPrefix}_SuperCursedEnergy_03_01.anim");

            ctrl.EnableAllFullBodyMeshes();

            string outPath = $"Assets/Networking/Resources/{prefabName}.prefab";
            PrefabUtility.SaveAsPrefabAsset(inst, outPath);
        }
        finally
        {
            Object.DestroyImmediate(inst);
        }
    }

    private static AnimationClip LoadClip(string path)
    {
        var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
        if (clip == null)
            Debug.LogWarning("[RemoteAvatarPrefabBuilder] Missing clip: " + path);
        return clip;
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
