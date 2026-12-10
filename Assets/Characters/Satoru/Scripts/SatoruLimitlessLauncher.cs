using System;
using UnityEngine;
using JJK.Networking;

/// <summary>
/// Listens for SatoruGestureRecognizer's upward wrist flicks and launches:
///  - Right hand upward flick -> Cursed Technique Lapse: Blue (attractive singularity orb)
///  - Left hand upward flick  -> Cursed Technique Reversal: Red (high-speed repulsive hole-punching orb)
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(60)]
public class SatoruLimitlessLauncher : MonoBehaviour
{
    [Header("References")]
    public SatoruGestureRecognizer gestureRecognizer;
    public PlayerStats playerStats;
    public PlayerVoiceEmitter voiceEmitter;
    public Transform xrCamera;
    public GameObject blueOrbPrefab;
    public GameObject redOrbPrefab;

    [Header("Voice Clips (3D Behind Headset)")]
    public AudioClip blueVoiceClip;
    public AudioClip redVoiceClip;

    [Header("Cursed Energy Costs")]
    public float blueCeCost = 10f;
    public float redCeCost = 15f;

    [Header("Spawn Offset (Real-World Meters, Auto-Scaled)")]
    [Tooltip("Forward offset right off Satoru's index fingertip where Blue/Red spawns (meters).")]
    public float fingertipForwardOffsetMeters = 0.06f;
    [Tooltip("Initial visual radius on the fingertip before rapidly expanding to full orb radius (meters).")]
    public float fingertipBirthRadiusMeters = 0.08f;
    [Tooltip("Fallback forward offset from camera if fingertip bones are not found (meters).")]
    public float spawnForwardOffsetMeters = 0.95f;

    [Header("Blue Tuning (Real-World Meters)")]
    public float blueInitialSpeedMetersPerSec = 42f;
    public float blueDecelerationMetersPerSec2 = 55f;
    public float blueOrbRadiusMeters = 0.55f;
    public float blueAttractionRadiusMeters = 24f;
    public float bluePullAccelerationMetersPerSec2 = 34f;
    public float blueShellDampRate = 3.2f;
    public float blueSettledDurationSeconds = 5.0f;

    [Header("Red Tuning (Real-World Meters)")]
    [Tooltip("High constant speed so repulsive acceleration cannot outpace Red on a dead-on Ko-Guy shot.")]
    public float redSpeedMetersPerSec = 75f;
    public float redOrbRadiusMeters = 0.55f;
    public float redHoleRadiusMeters = 1.65f;
    public float redRepulsionRadiusMeters = 16f;
    public float redRepulsionAccelerationMetersPerSec2 = 42f;
    public float redMaxDistanceMeters = 180f;

    /// <summary>Fired when Blue (isRed=false) or Red (isRed=true) is launched.</summary>
    public event Action<bool> OnLimitlessLaunched;

    private Transform _lIndexBase;
    private Transform _lIndexTip;
    private Transform _rIndexBase;
    private Transform _rIndexTip;
    private float _worldScale = 1f;

    private void Awake()
    {
        if (gestureRecognizer == null)
            gestureRecognizer = GetComponent<SatoruGestureRecognizer>();
        if (playerStats == null)
            playerStats = GetComponent<PlayerStats>();
        if (voiceEmitter == null)
            voiceEmitter = GetComponent<PlayerVoiceEmitter>();

        if (xrCamera == null)
            xrCamera = gestureRecognizer != null && gestureRecognizer.xrCamera != null
                ? gestureRecognizer.xrCamera
                : (Camera.main != null ? Camera.main.transform : null);

        ResolveBonesAndScale();
    }

    private void OnEnable()
    {
        if (gestureRecognizer != null)
        {
            gestureRecognizer.OnBlueFlick += LaunchBlue;
            gestureRecognizer.OnRedFlick += LaunchRed;
        }
    }

    private void OnDisable()
    {
        if (gestureRecognizer != null)
        {
            gestureRecognizer.OnBlueFlick -= LaunchBlue;
            gestureRecognizer.OnRedFlick -= LaunchRed;
        }
    }

    private Transform FindBone(string exactName, string fallbackName = null)
    {
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (string.Equals(t.name, exactName, StringComparison.OrdinalIgnoreCase))
                return t;
        }
        if (!string.IsNullOrEmpty(fallbackName))
        {
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
            {
                if (string.Equals(t.name, fallbackName, StringComparison.OrdinalIgnoreCase))
                    return t;
            }
        }
        return null;
    }

    private void ResolveBonesAndScale()
    {
        _lIndexBase = FindBone("L_indexfinger_A", "L_hand");
        _lIndexTip = FindBone("L_indexfinger_C_end", "L_indexfinger_C");
        _rIndexBase = FindBone("R_indexfinger_A", "R_hand");
        _rIndexTip = FindBone("R_indexfinger_C_end", "R_indexfinger_C");

        Transform head = FindBone("head");
        if (head != null)
        {
            float headHeight = head.position.y - transform.position.y;
            _worldScale = headHeight > 20f ? (headHeight / 1.56f) : 1f;
        }
    }

    private Vector3 ComputeFingerAimDirection(
        ref Transform fingerBase,
        ref Transform fingerTip,
        string baseBone,
        string baseFallback,
        string tipBone,
        string tipFallback)
    {
        if (fingerBase == null)
            fingerBase = FindBone(baseBone, baseFallback);
        if (fingerTip == null)
            fingerTip = FindBone(tipBone, tipFallback);

        if (fingerBase != null && fingerTip != null)
        {
            Vector3 fingerVec = fingerTip.position - fingerBase.position;
            if (fingerVec.sqrMagnitude > 1e-6f)
                return fingerVec.normalized;
        }

        return xrCamera != null ? xrCamera.forward.normalized : transform.forward;
    }

    private Vector3 ComputeOrbSpawnPosition(ref Transform fingertip, string primaryBone, string fallbackBone, Vector3 travelDir)
    {
        if (fingertip == null)
            fingertip = FindBone(primaryBone, fallbackBone);

        if (fingertip != null)
            return fingertip.position + travelDir * (fingertipForwardOffsetMeters * _worldScale);

        return xrCamera.position + travelDir * (spawnForwardOffsetMeters * _worldScale);
    }

    private void LaunchBlue()
    {
        if (MultiplayerCombatEvents.IsMatchCountdownFrozen)
            return;

        if (xrCamera == null && gestureRecognizer != null)
            xrCamera = gestureRecognizer.xrCamera;
        if (xrCamera == null)
            return;

        PlayerStats stats = playerStats != null ? playerStats : PlayerStats.Active;
        if (stats != null && !stats.TrySpendCursedEnergy(blueCeCost))
        {
            TechniqueWarnings.ReportNotEnoughCursedEnergy(stats, "Blue", blueCeCost);
            return;
        }

        if (voiceEmitter != null && blueVoiceClip != null)
            voiceEmitter.PlayTechniqueLine(blueVoiceClip);
        OnLimitlessLaunched?.Invoke(false);

        Vector3 dir = ComputeFingerAimDirection(
            ref _rIndexBase, ref _rIndexTip,
            "R_indexfinger_A", "R_hand",
            "R_indexfinger_C_end", "R_indexfinger_C");
        Vector3 spawnPos = ComputeOrbSpawnPosition(ref _rIndexTip, "R_indexfinger_C_end", "R_indexfinger_C", dir);
        MultiplayerCombatEvents.RaiseLocalAttackSpawned(RemoteTechniqueKind.Blue, spawnPos, dir, Vector3.up);

        GameObject go = blueOrbPrefab != null
            ? Instantiate(blueOrbPrefab, spawnPos, Quaternion.identity)
            : CreateFallbackOrb("Limitless_Blue", new Color(0.12f, 0.52f, 1.0f, 1f));

        LimitlessBlueProjectile blue = go.GetComponent<LimitlessBlueProjectile>();
        if (blue == null)
            blue = go.AddComponent<LimitlessBlueProjectile>();

        blue.Initialize(
            spawnPos,
            dir,
            blueInitialSpeedMetersPerSec * _worldScale,
            blueDecelerationMetersPerSec2 * _worldScale,
            blueOrbRadiusMeters * _worldScale,
            blueAttractionRadiusMeters * _worldScale,
            bluePullAccelerationMetersPerSec2 * _worldScale,
            blueShellDampRate,
            blueSettledDurationSeconds,
            fingertipBirthRadiusMeters * _worldScale
        );
    }

    private void LaunchRed()
    {
        if (MultiplayerCombatEvents.IsMatchCountdownFrozen)
            return;

        if (xrCamera == null && gestureRecognizer != null)
            xrCamera = gestureRecognizer.xrCamera;
        if (xrCamera == null)
            return;

        PlayerStats stats = playerStats != null ? playerStats : PlayerStats.Active;
        if (stats != null && !stats.TrySpendCursedEnergy(redCeCost))
        {
            TechniqueWarnings.ReportNotEnoughCursedEnergy(stats, "Red", redCeCost);
            return;
        }

        if (voiceEmitter != null && redVoiceClip != null)
            voiceEmitter.PlayTechniqueLine(redVoiceClip);
        OnLimitlessLaunched?.Invoke(true);

        Vector3 dir = ComputeFingerAimDirection(
            ref _lIndexBase, ref _lIndexTip,
            "L_indexfinger_A", "L_hand",
            "L_indexfinger_C_end", "L_indexfinger_C");
        Vector3 spawnPos = ComputeOrbSpawnPosition(ref _lIndexTip, "L_indexfinger_C_end", "L_indexfinger_C", dir);
        MultiplayerCombatEvents.RaiseLocalAttackSpawned(RemoteTechniqueKind.Red, spawnPos, dir, Vector3.up);

        GameObject go = redOrbPrefab != null
            ? Instantiate(redOrbPrefab, spawnPos, Quaternion.identity)
            : CreateFallbackOrb("Limitless_Red", new Color(1.0f, 0.12f, 0.12f, 1f));

        LimitlessRedProjectile red = go.GetComponent<LimitlessRedProjectile>();
        if (red == null)
            red = go.AddComponent<LimitlessRedProjectile>();

        red.Initialize(
            spawnPos,
            dir,
            redSpeedMetersPerSec * _worldScale,
            redOrbRadiusMeters * _worldScale,
            redHoleRadiusMeters * _worldScale,
            redRepulsionRadiusMeters * _worldScale,
            redRepulsionAccelerationMetersPerSec2 * _worldScale,
            redMaxDistanceMeters * _worldScale,
            fingertipBirthRadiusMeters * _worldScale
        );
    }

    private static GameObject CreateFallbackOrb(string name, Color color)
    {
        GameObject go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        go.name = name;
        Collider col = go.GetComponent<Collider>();
        if (col != null) Destroy(col);

        MeshRenderer mr = go.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            Shader s = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
            Material m = new Material(s);
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", color);
            if (m.HasProperty("_Color")) m.SetColor("_Color", color);
            mr.material = m;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            mr.receiveShadows = false;
        }
        return go;
    }
}
