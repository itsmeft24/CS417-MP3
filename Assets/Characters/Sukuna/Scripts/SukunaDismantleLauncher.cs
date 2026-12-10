using System;
using UnityEngine;
using JJK.Networking;

/// <summary>
/// Listens for Dismantle/Cleave wrist flicks from SukunaGestureRecognizer, records the index fingertip's
/// 3D world-space trace and finger pointing direction into fixed-size arrays (zero per-slash heap allocation)
/// over a short window, solves the orthogonal best-fit straight line perpendicular to the finger's outward
/// direction, and launches either a single red DismantleSlashProjectile (right hand) or 3x3 Cleave
/// DismantleGridProjectile (left hand) outward away from the index finger.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(60)]
public class SukunaDismantleLauncher : MonoBehaviour
{
    private const int MaxSlashSamples = 24;

    [Header("References")]
    public SukunaGestureRecognizer gestureRecognizer;
    public SukunaStats sukunaStats;
    public PlayerVoiceEmitter voiceEmitter;
    public Transform xrCamera;
    [Tooltip("Optional prefab containing DismantleSlashProjectile (e.g. with future particle effects attached). If null, a clean runtime projectile is spawned.")]
    public DismantleSlashProjectile projectilePrefab;
    [Tooltip("Optional prefab containing DismantleGridProjectile for left-hand 3x3 grid Dismantle. If null, a clean runtime grid projectile is spawned.")]
    public DismantleGridProjectile gridProjectilePrefab;

    [Header("Voice Clips (3D Behind Headset)")]
    public AudioClip dismantleVoiceClip;
    public AudioClip cleaveVoiceClip;

    [Header("Cursed Energy Cost")]
    public float dismantleCeCost = 10f;

    [Header("Slash Recording")]
    [Tooltip("Duration (seconds) to record index fingertip samples after a Dismantle wrist flick.")]
    [Range(0.03f, 0.25f)] public float slashRecordDuration = 0.08f;

    [Header("Dismantle Projectile Tuning (Real-World Meters, Auto-Scaled)")]
    [Tooltip("Forward distance outward from the index fingertip trace where the slash spawns (meters).")]
    public float spawnForwardOffsetMeters = 0.25f;
    [Tooltip("Outward travel speed of the Dismantle slash (meters/sec).")]
    public float projectileSpeedMetersPerSec = 55f;
    [Tooltip("Initial length of the red slash line at spawn (meters).")]
    public float initialLengthMeters = 1.4f;
    [Tooltip("Linear length growth rate as the slash travels outward (meters/sec).")]
    public float lengthGrowthMetersPerSec = 22f;
    [Tooltip("Width of the red slash line (meters).")]
    public float lineWidthMeters = 0.045f;
    [Tooltip("Distance at which the slash projectile despawns (meters).")]
    public float maxDistanceMeters = 140f;
    [Tooltip("HDR glowing red color for the slash line (values > 1 trigger URP Bloom).")]
    [ColorUsage(true, true)] public Color slashColor = new Color(4.5f, 0.12f, 0.12f, 1f);

    [Header("Left-Hand 3x3 Grid Dismantle Tuning (Real-World Meters)")]
    [Tooltip("Initial side length of the 3x3 grid at spawn (meters).")]
    public float gridInitialSizeMeters = 1.8f;
    [Tooltip("Linear side-length growth rate of the 3x3 grid as it travels outward (meters/sec).")]
    public float gridSizeGrowthMetersPerSec = 22f;

    /// <summary>Fired when Dismantle (isLeftHand=false) or Cleave (isLeftHand=true) is launched.</summary>
    public event Action<bool> OnSlashLaunched;

    private Transform _lIndexBase;
    private Transform _lIndexTip;
    private Transform _rIndexBase;
    private Transform _rIndexTip;
    private float _worldScale = 1f;
    private Material _sharedSlashMaterial;

    // Pre-allocated fixed-size recording buffers (zero runtime GC allocations)
    private struct SlashRecorder
    {
        public bool IsRecording;
        public float Elapsed;
        public int SampleCount;
        public Vector3[] WorldSamples;
        public Vector2[] PlaneSamples;
        public Vector3 FingerDirAccum;
        public SukunaGestureRecognizer.FlickDirection FallbackDirection;
    }

    private SlashRecorder _leftRecorder;
    private SlashRecorder _rightRecorder;

    private void Awake()
    {
        if (gestureRecognizer == null)
            gestureRecognizer = GetComponent<SukunaGestureRecognizer>();
        if (sukunaStats == null)
            sukunaStats = GetComponent<SukunaStats>();
        if (voiceEmitter == null)
            voiceEmitter = GetComponent<PlayerVoiceEmitter>();

        if (xrCamera == null)
            xrCamera = gestureRecognizer != null && gestureRecognizer.xrCamera != null
                ? gestureRecognizer.xrCamera
                : (Camera.main != null ? Camera.main.transform : null);

        _leftRecorder.WorldSamples = new Vector3[MaxSlashSamples];
        _leftRecorder.PlaneSamples = new Vector2[MaxSlashSamples];
        _rightRecorder.WorldSamples = new Vector3[MaxSlashSamples];
        _rightRecorder.PlaneSamples = new Vector2[MaxSlashSamples];

        ResolveBonesAndScale();
        CreateSharedSlashMaterial();
    }

    private void OnEnable()
    {
        if (gestureRecognizer != null)
            gestureRecognizer.OnDismantleFlick += HandleDismantleFlick;
    }

    private void OnDisable()
    {
        if (gestureRecognizer != null)
            gestureRecognizer.OnDismantleFlick -= HandleDismantleFlick;
    }

    private void OnDestroy()
    {
        if (_sharedSlashMaterial != null)
            Destroy(_sharedSlashMaterial);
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

    private void CreateSharedSlashMaterial()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null)
            shader = Shader.Find("Sprites/Default");

        _sharedSlashMaterial = new Material(shader);
        _sharedSlashMaterial.name = "M_DismantleSlash_Runtime";
        if (_sharedSlashMaterial.HasProperty("_BaseColor"))
            _sharedSlashMaterial.SetColor("_BaseColor", slashColor);
        if (_sharedSlashMaterial.HasProperty("_Color"))
            _sharedSlashMaterial.SetColor("_Color", slashColor);
    }

    private void HandleDismantleFlick(bool isLeftHand, SukunaGestureRecognizer.FlickDirection direction)
    {
        if (MultiplayerCombatEvents.IsMatchCountdownFrozen)
            return;

        if (xrCamera == null && gestureRecognizer != null && gestureRecognizer.xrCamera != null)
            xrCamera = gestureRecognizer.xrCamera;

        if (isLeftHand)
            StartRecording(ref _leftRecorder, _lIndexBase, _lIndexTip, direction);
        else
            StartRecording(ref _rightRecorder, _rIndexBase, _rIndexTip, direction);
    }

    private void StartRecording(
        ref SlashRecorder rec,
        Transform indexBase,
        Transform indexTip,
        SukunaGestureRecognizer.FlickDirection fallbackDir)
    {
        rec.IsRecording = true;
        rec.Elapsed = 0f;
        rec.SampleCount = 0;
        rec.FingerDirAccum = Vector3.zero;
        rec.FallbackDirection = fallbackDir;

        RecordSample(ref rec, indexBase, indexTip);
    }

    private void LateUpdate()
    {
        UpdateRecorder(ref _leftRecorder, _lIndexBase, _lIndexTip, isLeftHand: true);
        UpdateRecorder(ref _rightRecorder, _rIndexBase, _rIndexTip, isLeftHand: false);
    }

    private void UpdateRecorder(ref SlashRecorder rec, Transform indexBase, Transform indexTip, bool isLeftHand)
    {
        if (!rec.IsRecording)
            return;

        rec.Elapsed += Time.deltaTime;
        RecordSample(ref rec, indexBase, indexTip);

        if (rec.Elapsed >= slashRecordDuration || rec.SampleCount >= MaxSlashSamples)
        {
            rec.IsRecording = false;
            SolveAndLaunchSlash(ref rec, indexBase, indexTip, isLeftHand);
        }
    }

    private void RecordSample(ref SlashRecorder rec, Transform indexBase, Transform indexTip)
    {
        if (indexTip == null || rec.SampleCount >= MaxSlashSamples)
            return;

        rec.WorldSamples[rec.SampleCount] = indexTip.position;
        rec.SampleCount++;

        if (indexBase != null)
        {
            Vector3 fingerVec = indexTip.position - indexBase.position;
            if (fingerVec.sqrMagnitude > 1e-6f)
                rec.FingerDirAccum += fingerVec.normalized;
        }
    }

    private void SolveAndLaunchSlash(ref SlashRecorder rec, Transform indexBase, Transform indexTip, bool isLeftHand)
    {
        // Both Dismantle and Cleave use the same cursed energy cost.
        SukunaStats stats = sukunaStats != null ? sukunaStats : SukunaStats.Instance;
        if (stats == null || !(isLeftHand ? stats.HasSecondTechnique : stats.HasFirstTechnique))
            return;
        if (!stats.TrySpendCursedEnergy(dismantleCeCost))
        {
            TechniqueWarnings.ReportNotEnoughCursedEnergy(stats, isLeftHand ? "Cleave" : "Dismantle", dismantleCeCost);
            return;
        }

        // 1. Outward travel direction projected away from the index finger (independent of HMD rotation)
        Vector3 travelDir;
        if (rec.FingerDirAccum.sqrMagnitude > 1e-6f)
        {
            travelDir = rec.FingerDirAccum.normalized;
        }
        else if (indexBase != null && indexTip != null && (indexTip.position - indexBase.position).sqrMagnitude > 1e-6f)
        {
            travelDir = (indexTip.position - indexBase.position).normalized;
        }
        else
        {
            travelDir = xrCamera != null ? xrCamera.forward.normalized : transform.forward;
        }

        // 2. Compute 3D centroid of traced fingertip positions for spawn origin
        Vector3 centroidWS;
        if (rec.SampleCount > 0)
        {
            centroidWS = Vector3.zero;
            for (int i = 0; i < rec.SampleCount; i++)
                centroidWS += rec.WorldSamples[i];
            centroidWS /= rec.SampleCount;
        }
        else if (indexTip != null)
        {
            centroidWS = indexTip.position;
        }
        else
        {
            centroidWS = xrCamera != null ? xrCamera.position : transform.position;
        }

        // 3. Project traced 3D fingertip positions onto the plane perpendicular to travelDir
        Vector3 planeRight = Vector3.Cross(Vector3.up, travelDir);
        if (planeRight.sqrMagnitude < 1e-4f)
            planeRight = Vector3.Cross(Vector3.right, travelDir);
        planeRight.Normalize();
        Vector3 planeUp = Vector3.Cross(travelDir, planeRight).normalized;

        for (int i = 0; i < rec.SampleCount; i++)
        {
            Vector3 rel = rec.WorldSamples[i] - centroidWS;
            rec.PlaneSamples[i] = new Vector2(Vector3.Dot(rel, planeRight), Vector3.Dot(rel, planeUp));
        }

        // 4. Solve total-least-squares (PCA) straight line in the finger-perpendicular plane
        Vector2 lineDir2D = SolveBestFitLine2D(rec.PlaneSamples, rec.SampleCount, rec.FallbackDirection);
        Vector3 slashAxisWS = (planeRight * lineDir2D.x + planeUp * lineDir2D.y).normalized;
        Vector3 spawnPos = centroidWS + travelDir * (spawnForwardOffsetMeters * _worldScale);

        // 3. Left hand fires a 3x3 Cleave/Dismantle grid (Hachi); right hand fires a single Dismantle slash (Kai)
        OnSlashLaunched?.Invoke(isLeftHand);
        MultiplayerCombatEvents.RaiseLocalAttackSpawned(
            isLeftHand ? RemoteTechniqueKind.Cleave : RemoteTechniqueKind.Dismantle,
            spawnPos, travelDir, slashAxisWS);
        if (isLeftHand)
        {
            if (voiceEmitter != null && cleaveVoiceClip != null)
                voiceEmitter.PlayTechniqueLine(cleaveVoiceClip);

            DismantleGridProjectile gridProj;
            if (gridProjectilePrefab != null)
            {
                gridProj = Instantiate(gridProjectilePrefab, spawnPos, Quaternion.identity);
            }
            else
            {
                GameObject go = new GameObject("Dismantle_Grid3x3");
                gridProj = go.AddComponent<DismantleGridProjectile>();
            }

            gridProj.Initialize(
                spawnPos,
                travelDir,
                slashAxisWS,
                projectileSpeedMetersPerSec * _worldScale,
                gridInitialSizeMeters * _worldScale,
                gridSizeGrowthMetersPerSec * _worldScale,
                lineWidthMeters * _worldScale,
                maxDistanceMeters * _worldScale,
                _sharedSlashMaterial
            );
            return;
        }

        if (voiceEmitter != null && dismantleVoiceClip != null)
            voiceEmitter.PlayTechniqueLine(dismantleVoiceClip);

        DismantleSlashProjectile proj;
        if (projectilePrefab != null)
        {
            proj = Instantiate(projectilePrefab, spawnPos, Quaternion.identity);
        }
        else
        {
            GameObject go = new GameObject("Dismantle_Slash");
            proj = go.AddComponent<DismantleSlashProjectile>();
        }

        proj.Initialize(
            spawnPos,
            travelDir,
            slashAxisWS,
            projectileSpeedMetersPerSec * _worldScale,
            initialLengthMeters * _worldScale,
            lengthGrowthMetersPerSec * _worldScale,
            lineWidthMeters * _worldScale,
            maxDistanceMeters * _worldScale,
            _sharedSlashMaterial
        );
    }

    /// <summary>
    /// Orthogonal (total least-squares) 2D line fit via 2x2 covariance principal eigenvector.
    /// Handles horizontal, vertical, and diagonal slashes cleanly with zero allocations.
    /// </summary>
    private static Vector2 SolveBestFitLine2D(
        Vector2[] samples,
        int count,
        SukunaGestureRecognizer.FlickDirection fallback)
    {
        if (count < 2)
            return FallbackDirection2D(fallback);

        float mx = 0f, my = 0f;
        for (int i = 0; i < count; i++)
        {
            mx += samples[i].x;
            my += samples[i].y;
        }
        float invN = 1f / count;
        mx *= invN;
        my *= invN;

        float sxx = 0f, syy = 0f, sxy = 0f;
        for (int i = 0; i < count; i++)
        {
            float dx = samples[i].x - mx;
            float dy = samples[i].y - my;
            sxx += dx * dx;
            syy += dy * dy;
            sxy += dx * dy;
        }

        // If motion variance is tiny, fall back to the detected flick cardinal direction
        if (sxx + syy < 1e-6f)
            return FallbackDirection2D(fallback);

        float theta = 0.5f * Mathf.Atan2(2f * sxy, sxx - syy);
        return new Vector2(Mathf.Cos(theta), Mathf.Sin(theta));
    }

    private static Vector2 FallbackDirection2D(SukunaGestureRecognizer.FlickDirection dir)
    {
        switch (dir)
        {
            case SukunaGestureRecognizer.FlickDirection.Up:
            case SukunaGestureRecognizer.FlickDirection.Down:
                return Vector2.up;
            case SukunaGestureRecognizer.FlickDirection.Left:
            case SukunaGestureRecognizer.FlickDirection.Right:
            default:
                return Vector2.right;
        }
    }
}
