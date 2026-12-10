using System.Collections.Generic;
using UnityEngine;
using JJK.Networking;

/// <summary>
/// Runtime controller for Sukuna's Malevolent Shrine Domain Expansion:
///  1. Spawns below the ground and smoothly rises until it settles on the ground.
///  2. Snaps Sukuna (XR Origin) onto CasterAnchor as it emerges and settles.
///  3. Smoothly tints the world's skybox dark red (via a runtime clone so disk assets stay clean).
///  4. Continuously spawns random-angled Dismantle & Cleave slashes to the left and right of Sukuna,
///     facing the same direction as him and raining down on everything in front of him.
/// </summary>
public class SukunaDomainExpansionController : MonoBehaviour
{
    private const float DurationSeconds = 30f;

    [Header("Hierarchy")]
    public Transform casterAnchor;

    [Header("Rise & Skybox Animation")]
    [Tooltip("How far below ground the shrine starts (real-world meters, auto-scaled).")]
    public float riseDepthMeters = 16f;
    [Tooltip("Seconds for the shrine to rise smoothly from underground and settle.")]
    public float riseDurationSeconds = 2.2f;
    [Tooltip("Seconds for the skybox to smoothly tint dark red.")]
    public float skyboxTintDurationSeconds = 2.2f;

    [Header("Dismantle & Cleave Barrage (Real-World Meters)")]
    [Tooltip("Slashes spawned per second to the left and right of Sukuna.")]
    public float slashesPerSecond = 10f;
    [Tooltip("Chance [0..1] that a spawned slash is a 3x3 Cleave grid instead of a single Dismantle slash.")]
    [Range(0f, 0.5f)] public float cleaveGridChance = 0.18f;
    public float minSideOffsetMeters = 2.0f;
    public float maxSideOffsetMeters = 11.5f;
    public float minHeightOffsetMeters = -0.8f;
    public float maxHeightOffsetMeters = 8.5f;
    public float forwardSpawnOffsetMeters = 1.2f;
    public float slashSpeedMetersPerSec = 60f;
    public float slashInitialLengthMeters = 2.2f;
    public float slashLengthGrowthMetersPerSec = 24f;
    public float slashLineWidthMeters = 0.055f;
    public float slashMaxDistanceMeters = 150f;
    [ColorUsage(true, true)] public Color slashColor = new Color(4.8f, 0.10f, 0.10f, 1f);

    private Transform _xrOrigin;
    private Transform _xrCamera;
    private float _worldScale = 100f;
    private float _groundY;
    private float _preDomainOriginY;
    private bool _hasSavedOriginY;
    private Vector3 _startPos;
    private Vector3 _targetPos;
    private float _elapsed;
    private bool _active;
    private bool _isRemoteReplica;
    private bool _snappedToAnchor;
    private float _slashAccumulator;
    private bool _nextSpawnLeft = true;

    private Material _sharedSlashMaterial;
    private readonly List<GameObject> _barrageProjectiles = new List<GameObject>();

    // Runtime skybox tinting
    private Material _originalSkybox;
    private Material _runtimeSkybox;
    private Color _origOverallColor = Color.white;
    private Color _origTopColor;
    private Color _origSkyColor;
    private Color _origMiddleColor;
    private Color _origHorizonColor;
    private Color _origCloud02;
    private Color _origCloud03;

    private static readonly int OverallColorId = Shader.PropertyToID("_OverallColor");
    private static readonly int TopColorId = Shader.PropertyToID("_TopColor");
    private static readonly int SkyColorId = Shader.PropertyToID("_SkyColor");
    private static readonly int MiddleColorId = Shader.PropertyToID("_MiddleColor");
    private static readonly int HorizonColorId = Shader.PropertyToID("_HorizonColor");
    private static readonly int Cloud02Id = Shader.PropertyToID("_CloudColor02");
    private static readonly int Cloud03Id = Shader.PropertyToID("_CloudColor03");

    public void BeginDomain(
        Vector3 targetRootPosition,
        Quaternion targetRotation,
        float groundY,
        float worldScale,
        Transform xrOrigin,
        Transform xrCamera,
        bool isRemoteReplica = false)
    {
        if (casterAnchor == null)
            casterAnchor = transform.Find("CasterAnchor");

        _isRemoteReplica = isRemoteReplica;
        _worldScale = Mathf.Max(1f, worldScale);
        _groundY = groundY;
        _xrOrigin = isRemoteReplica ? null : xrOrigin;
        _xrCamera = isRemoteReplica ? null : xrCamera;
        if (_xrOrigin != null)
        {
            _preDomainOriginY = _xrOrigin.position.y;
            _hasSavedOriginY = true;
        }

        _targetPos = targetRootPosition;
        _startPos = targetRootPosition - Vector3.up * (riseDepthMeters * _worldScale);

        transform.SetPositionAndRotation(_startPos, targetRotation);

        CreateSlashMaterial();
        PrepareRuntimeSkyboxClone();

        _elapsed = 0f;
        _slashAccumulator = 0f;
        _snappedToAnchor = false;
        _active = true;
    }

    private void OnDestroy()
    {
        if (_active && !_isRemoteReplica)
            MultiplayerCombatEvents.RaiseLocalDomainEnded();

        // Snap player back down to their pre-domain ground height (preserving CharacterHeightAdjuster offset)
        if (_hasSavedOriginY && _xrOrigin != null)
        {
            Vector3 p = _xrOrigin.position;
            p.y = _preDomainOriginY;
            _xrOrigin.position = p;
        }

        foreach (GameObject projectile in _barrageProjectiles)
        {
            if (projectile != null)
                Destroy(projectile);
        }

        if (_sharedSlashMaterial != null)
            Destroy(_sharedSlashMaterial);
        if (_runtimeSkybox != null)
        {
            if (RenderSettings.skybox == _runtimeSkybox)
                RenderSettings.skybox = _originalSkybox;
            Destroy(_runtimeSkybox);
        }
    }

    private void CreateSlashMaterial()
    {
        Shader shader = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
        _sharedSlashMaterial = new Material(shader) { name = "M_MalevolentShrine_Slash_Runtime" };
        if (_sharedSlashMaterial.HasProperty("_BaseColor"))
            _sharedSlashMaterial.SetColor("_BaseColor", slashColor);
        if (_sharedSlashMaterial.HasProperty("_Color"))
            _sharedSlashMaterial.SetColor("_Color", slashColor);
    }

    private void PrepareRuntimeSkyboxClone()
    {
        _originalSkybox = RenderSettings.skybox;
        if (_originalSkybox == null)
            return;

        _runtimeSkybox = new Material(_originalSkybox);
        RenderSettings.skybox = _runtimeSkybox;

        if (_runtimeSkybox.HasProperty(OverallColorId)) _origOverallColor = _runtimeSkybox.GetColor(OverallColorId);
        if (_runtimeSkybox.HasProperty(TopColorId))     _origTopColor = _runtimeSkybox.GetColor(TopColorId);
        if (_runtimeSkybox.HasProperty(SkyColorId))     _origSkyColor = _runtimeSkybox.GetColor(SkyColorId);
        if (_runtimeSkybox.HasProperty(MiddleColorId))  _origMiddleColor = _runtimeSkybox.GetColor(MiddleColorId);
        if (_runtimeSkybox.HasProperty(HorizonColorId)) _origHorizonColor = _runtimeSkybox.GetColor(HorizonColorId);
        if (_runtimeSkybox.HasProperty(Cloud02Id))      _origCloud02 = _runtimeSkybox.GetColor(Cloud02Id);
        if (_runtimeSkybox.HasProperty(Cloud03Id))      _origCloud03 = _runtimeSkybox.GetColor(Cloud03Id);
    }

    private void Update()
    {
        if (!_active)
            return;

        float dt = Time.deltaTime;
        _elapsed += dt;
        if (_elapsed >= DurationSeconds)
        {
            Destroy(gameObject);
            return;
        }

        // 1. Smoothly rise shrine from below ground until it settles on groundY
        float riseT = Mathf.Clamp01(_elapsed / Mathf.Max(0.01f, riseDurationSeconds));
        float easedRise = Mathf.SmoothStep(0f, 1f, riseT);
        transform.position = Vector3.LerpUnclamped(_startPos, _targetPos, easedRise);

        // 2. Snap Sukuna onto CasterAnchor as soon as CasterAnchor emerges above ground (and hold through rise)
        if (casterAnchor != null && _xrOrigin != null)
        {
            if (casterAnchor.position.y >= _groundY - 0.05f * _worldScale)
            {
                if (riseT < 1f || !_snappedToAnchor)
                {
                    SnapPlayerToCasterAnchor();
                    if (riseT >= 1f)
                        _snappedToAnchor = true;
                }
            }
        }

        // 3. Smoothly tint the skybox dark red
        UpdateSkyboxDarkRedTint();

        // 4. Once shrine has mostly risen, rain Dismantle & Cleave slashes (local caster only; remote receives AttackSpawnEvent)
        if (!_isRemoteReplica && riseT >= 0.7f)
            UpdateSlashBarrage(dt);
    }

    private void SnapPlayerToCasterAnchor()
    {
        Vector3 anchorPos = casterAnchor.position;
        if (_xrCamera != null)
        {
            // Keep HMD's local XZ offset aligned so Sukuna's feet stand directly on CasterAnchor
            Vector3 camXZOffset = new Vector3(
                _xrCamera.position.x - _xrOrigin.position.x,
                0f,
                _xrCamera.position.z - _xrOrigin.position.z);
            _xrOrigin.position = anchorPos - camXZOffset;
        }
        else
        {
            _xrOrigin.position = anchorPos;
        }
    }

    private void UpdateSkyboxDarkRedTint()
    {
        if (_runtimeSkybox == null)
            return;

        float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(_elapsed / Mathf.Max(0.01f, skyboxTintDurationSeconds)));

        if (_runtimeSkybox.HasProperty(OverallColorId))
            _runtimeSkybox.SetColor(OverallColorId, Color.Lerp(_origOverallColor, new Color(1.0f, 0.16f, 0.14f, 1f), t));
        if (_runtimeSkybox.HasProperty(TopColorId))
            _runtimeSkybox.SetColor(TopColorId, Color.Lerp(_origTopColor, new Color(0.05f, 0.004f, 0.004f, 1f), t));
        if (_runtimeSkybox.HasProperty(SkyColorId))
            _runtimeSkybox.SetColor(SkyColorId, Color.Lerp(_origSkyColor, new Color(0.14f, 0.01f, 0.01f, 1f), t));
        if (_runtimeSkybox.HasProperty(MiddleColorId))
            _runtimeSkybox.SetColor(MiddleColorId, Color.Lerp(_origMiddleColor, new Color(0.32f, 0.024f, 0.02f, 1f), t));
        if (_runtimeSkybox.HasProperty(HorizonColorId))
            _runtimeSkybox.SetColor(HorizonColorId, Color.Lerp(_origHorizonColor, new Color(0.46f, 0.032f, 0.024f, 1f), t));
        if (_runtimeSkybox.HasProperty(Cloud02Id))
            _runtimeSkybox.SetColor(Cloud02Id, Color.Lerp(_origCloud02, new Color(0.22f, 0.018f, 0.016f, 1f), t));
        if (_runtimeSkybox.HasProperty(Cloud03Id))
            _runtimeSkybox.SetColor(Cloud03Id, Color.Lerp(_origCloud03, new Color(0.18f, 0.014f, 0.012f, 1f), t));
    }

    private void UpdateSlashBarrage(float dt)
    {
        _slashAccumulator += slashesPerSecond * dt;
        while (_slashAccumulator >= 1f)
        {
            _slashAccumulator -= 1f;
            SpawnBarrageSlash();
        }
    }

    private void SpawnBarrageSlash()
    {
        Vector3 originRef = casterAnchor != null ? casterAnchor.position : transform.position;
        Vector3 fwd = transform.forward;
        fwd.y = 0f;
        if (fwd.sqrMagnitude < 0.001f) fwd = Vector3.forward;
        fwd.Normalize();
        Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

        // Alternate left and right of Sukuna
        float sideSign = _nextSpawnLeft ? -1f : 1f;
        _nextSpawnLeft = !_nextSpawnLeft;

        float sideDist = Random.Range(minSideOffsetMeters, maxSideOffsetMeters) * _worldScale;
        float heightOffset = Random.Range(minHeightOffsetMeters, maxHeightOffsetMeters) * _worldScale;
        float fwdOffset = Random.Range(-0.5f, forwardSpawnOffsetMeters) * _worldScale;

        Vector3 spawnPos = originRef + right * (sideSign * sideDist) + Vector3.up * heightOffset + fwd * fwdOffset;

        // Face the same direction as Sukuna with a slight downward/inward rain spread onto everything in front
        Vector3 travelDir = (fwd + right * Random.Range(-0.14f, 0.14f) + Vector3.up * Random.Range(-0.14f, 0.04f)).normalized;

        // Random slash angle around the travel direction
        float angleRad = Random.Range(0f, Mathf.PI * 2f);
        Vector3 perpA = Vector3.Cross(travelDir, Vector3.up);
        if (perpA.sqrMagnitude < 0.001f) perpA = Vector3.right;
        perpA.Normalize();
        Vector3 perpB = Vector3.Cross(travelDir, perpA).normalized;
        Vector3 slashAxis = (perpA * Mathf.Cos(angleRad) + perpB * Mathf.Sin(angleRad)).normalized;

        bool spawnGrid = Random.value < cleaveGridChance;
        MultiplayerCombatEvents.RaiseLocalAttackSpawned(
            spawnGrid ? RemoteTechniqueKind.Cleave : RemoteTechniqueKind.Dismantle,
            spawnPos, travelDir, slashAxis);

        if (spawnGrid)
        {
            GameObject go = new GameObject("Shrine_CleaveGrid");
            _barrageProjectiles.Add(go);
            var grid = go.AddComponent<DismantleGridProjectile>();
            grid.Initialize(
                spawnPos,
                travelDir,
                slashAxis,
                slashSpeedMetersPerSec * _worldScale,
                slashInitialLengthMeters * _worldScale,
                slashLengthGrowthMetersPerSec * _worldScale,
                slashLineWidthMeters * _worldScale,
                slashMaxDistanceMeters * _worldScale,
                _sharedSlashMaterial
            );
        }
        else
        {
            GameObject go = new GameObject("Shrine_DismantleSlash");
            _barrageProjectiles.Add(go);
            var slash = go.AddComponent<DismantleSlashProjectile>();
            slash.Initialize(
                spawnPos,
                travelDir,
                slashAxis,
                slashSpeedMetersPerSec * _worldScale,
                slashInitialLengthMeters * _worldScale,
                slashLengthGrowthMetersPerSec * _worldScale,
                slashLineWidthMeters * _worldScale,
                slashMaxDistanceMeters * _worldScale,
                _sharedSlashMaterial
            );
        }
    }
}
