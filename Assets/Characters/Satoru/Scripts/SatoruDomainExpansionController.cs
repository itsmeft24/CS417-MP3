using System.Collections.Generic;
using UnityEngine;
using JJK.Networking;

/// <summary>
/// Controls Gojo Satoru's Unlimited Void Domain Expansion cast and idle animation:
///  1. Cast Phase 1 (~1s): DomainBarrier starts fully transparent; a small white circular texture
///     expands outward from the center point behind CasterAnchor until it engulfs the entire sphere.
///  2. Cast Phase 2: DomainBarrier smoothly fades from white into the SpaceNebula.jpg texture while
///     SM_FX_CP_050_Hemisphere_03 and SM_SQ_SuperCursedEnergy_CP_050_Circle fade from transparent to opaque.
///  3. Idle Phase: Hemisphere and Circle slowly rotate at 1 deg/s on the Roll axis while the
///     sphere's SpaceNebula scrolls smoothly from left to right.
/// Supports full Edit Mode / Prefab Stage previewing via MaterialPropertyBlock (no leaked materials).
/// </summary>
[ExecuteAlways]
[DisallowMultipleComponent]
public class SatoruDomainExpansionController : MonoBehaviour
{
    private const float DurationSeconds = 30f;

    [Header("Hierarchy References")]
    public Renderer domainBarrierRenderer;
    public Transform casterAnchor;
    public Transform hemisphereTransform;
    public Renderer hemisphereRenderer;
    public Transform circleTransform;
    public Renderer circleRenderer;

    [Header("Cast Animation Timing")]
    [Tooltip("Automatically plays the cast + idle sequence on Start in Play Mode.")]
    public bool playOnStart = true;
    [Tooltip("Duration (seconds) for the white circular expansion behind CasterAnchor to engulf the entire sphere.")]
    public float whiteExpandDuration = 1.0f;
    [Tooltip("Duration (seconds) to fade from white to SpaceNebula and fade in Hemisphere & Circle.")]
    public float nebulaFadeDuration = 1.6f;

    [Header("Idle Animation")]
    [Tooltip("Roll rotation speed of Hemisphere and Circle (degrees/second).")]
    public float rollDegreesPerSecond = 1.0f;
    [Tooltip("Horizontal left-to-right scroll speed of the SpaceNebula texture (UV cycles/second).")]
    public float nebulaScrollSpeed = 0.015f;
    [Tooltip("Prefab-local Roll axis for Hemisphere & Circle (X points from (-800,0,0) through CasterAnchor to center).")]
    public Vector3 rollAxisLocal = Vector3.right;

    [Header("Networking")]
    [Tooltip("True when spawned on the opponent's screen to visualize and stun them inside Unlimited Void.")]
    public bool isRemoteReplica = false;

    [Header("Runtime / Preview State")]
    [SerializeField, HideInInspector] private float _elapsedTime;
    [SerializeField, HideInInspector] private bool _isPlaying;

    // Authored base rotations captured before preview/play so Reset restores them cleanly
    private Quaternion _hemisphereBaseRot;
    private Quaternion _circleBaseRot;
    private bool _capturedBaseRots;

    private MaterialPropertyBlock _barrierMpb;
    private MaterialPropertyBlock _hemisphereMpb;
    private MaterialPropertyBlock _circleMpb;
    private bool _worldHidden;
    private Transform _xrOrigin;
    private float _preDomainOriginY;
    private bool _hasSavedOriginY;
    private readonly List<Renderer> _hiddenRenderers = new List<Renderer>();
    private readonly List<KoGuyController> _frozenEnemies = new List<KoGuyController>();

    private static readonly int OriginDirId = Shader.PropertyToID("_OriginDir");
    private static readonly int ExpandProgressId = Shader.PropertyToID("_ExpandProgress");
    private static readonly int NebulaFadeId = Shader.PropertyToID("_NebulaFade");
    private static readonly int ScrollOffsetId = Shader.PropertyToID("_ScrollOffset");
    private static readonly int OverallAlphaId = Shader.PropertyToID("_OverallAlpha");
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");

    public float ElapsedTime => _elapsedTime;
    public bool IsPlaying => _isPlaying;
    public float CastTotalDuration => Mathf.Max(0.01f, whiteExpandDuration) + Mathf.Max(0.01f, nebulaFadeDuration);

    private void Reset()
    {
        AutoBindReferences();
    }

    private void Awake()
    {
        AutoBindReferences();
        CaptureBaseRotations();
    }

    private void OnEnable()
    {
        AutoBindReferences();
        CaptureBaseRotations();

        if (Application.isPlaying && playOnStart)
        {
            PlayFromStart();
        }
    }

    private void Start()
    {
        if (Application.isPlaying && playOnStart && !_isPlaying)
        {
            PlayFromStart();
        }
    }

    private void Update()
    {
        if (!Application.isPlaying || !_isPlaying)
            return;

        _elapsedTime += Time.deltaTime;
        if (_elapsedTime >= DurationSeconds)
        {
            Destroy(gameObject);
            return;
        }

        EvaluateAtTime(_elapsedTime);
        if (isRemoteReplica)
            UpdateRemoteOpponentStun();
        else
            FreezeKoGuysInsideBarrier();

        // Once the expanding white circle engulfs the sphere, turn the entire Shibuya landscape & floor invisible
        if (!_worldHidden && _elapsedTime >= Mathf.Max(0.01f, whiteExpandDuration))
        {
            HideWorldLandscapeAndFloor();
        }
    }

    private void UpdateRemoteOpponentStun()
    {
        if (domainBarrierRenderer == null)
        {
            MultiplayerCombatEvents.IsStunnedByUnlimitedVoid = true;
            return;
        }

        Vector3 localPos = PlayerLocomotion.Active != null
            ? PlayerLocomotion.Active.WorldCenter
            : (Camera.main != null ? Camera.main.transform.position : Vector3.zero);

        Transform barrierTf = domainBarrierRenderer.transform;
        float barrierRadius = 0.5f * Mathf.Max(
            Mathf.Abs(barrierTf.lossyScale.x),
            Mathf.Max(Mathf.Abs(barrierTf.lossyScale.y), Mathf.Abs(barrierTf.lossyScale.z)));
        bool inside = (localPos - barrierTf.position).sqrMagnitude <= barrierRadius * barrierRadius;
        MultiplayerCombatEvents.IsStunnedByUnlimitedVoid = inside;
    }

    /// <summary>Records the player's XR Origin & pre-domain ground height so dispelling snaps them cleanly back.</summary>
    public void BindPlayerOrigin(Transform xrOrigin)
    {
        _xrOrigin = xrOrigin;
        if (_xrOrigin != null)
        {
            _preDomainOriginY = _xrOrigin.position.y;
            _hasSavedOriginY = true;
        }
    }

    private void OnDisable()
    {
        if (Application.isPlaying)
        {
            if (isRemoteReplica)
                MultiplayerCombatEvents.IsStunnedByUnlimitedVoid = false;
            else if (_isPlaying)
                MultiplayerCombatEvents.RaiseLocalDomainEnded();
        }

        if (Application.isPlaying && _hasSavedOriginY && _xrOrigin != null)
        {
            Vector3 p = _xrOrigin.position;
            p.y = _preDomainOriginY;
            _xrOrigin.position = p;
        }

        foreach (Renderer hiddenRenderer in _hiddenRenderers)
        {
            if (hiddenRenderer != null)
                hiddenRenderer.enabled = true;
        }
        _hiddenRenderers.Clear();
        _worldHidden = false;

        foreach (KoGuyController enemy in _frozenEnemies)
        {
            if (enemy != null)
                enemy.UnfreezeFromUnlimitedVoid();
        }
        _frozenEnemies.Clear();
    }

    private void HideRenderer(Renderer worldRenderer)
    {
        if (worldRenderer == null || !worldRenderer.enabled)
            return;

        worldRenderer.enabled = false;
        _hiddenRenderers.Add(worldRenderer);
    }

    private void HideWorldLandscapeAndFloor()
    {
        _worldHidden = true;

        // Disable all renderers under MAP_15 (buildings, roads, ground/floor, props) while keeping colliders intact
        GameObject mapRoot = GameObject.Find("MAP_15");
        if (mapRoot != null)
        {
            Renderer[] renderers = mapRoot.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                HideRenderer(renderers[i]);
            }
        }

        // Also hide any detached/sliced building fragments and rubble chunks currently in the world
        var buildings = ShibuyaSliceableBuilding.ActiveBuildings;
        for (int i = 0; i < buildings.Count; i++)
        {
            if (buildings[i] == null) continue;
            HideRenderer(buildings[i].GetComponent<Renderer>());
        }

        var chunks = HeavySlicedChunk.ActiveChunks;
        for (int i = 0; i < chunks.Count; i++)
        {
            if (chunks[i] == null) continue;
            HideRenderer(chunks[i].GetComponent<Renderer>());
        }
    }

    private void FreezeKoGuysInsideBarrier()
    {
        if (domainBarrierRenderer == null)
            return;

        var enemies = KoGuyController.ActiveEnemies;
        if (enemies.Count == 0)
            return;

        Transform barrierTf = domainBarrierRenderer.transform;
        Vector3 barrierCenter = barrierTf.position;
        // Built-in Unity Sphere mesh has radius 0.5 in local space
        float barrierRadius = 0.5f * Mathf.Max(
            Mathf.Abs(barrierTf.lossyScale.x),
            Mathf.Max(Mathf.Abs(barrierTf.lossyScale.y), Mathf.Abs(barrierTf.lossyScale.z)));
        float rSq = barrierRadius * barrierRadius;

        for (int i = 0; i < enemies.Count; i++)
        {
            KoGuyController enemy = enemies[i];
            if (enemy == null || !enemy.IsAlive || enemy.IsFrozenInVoid)
                continue;

            if ((enemy.WorldCenter - barrierCenter).sqrMagnitude <= rSq)
            {
                enemy.FreezeInUnlimitedVoid();
                _frozenEnemies.Add(enemy);
            }
        }
    }

    /// <summary>Auto-finds the expected child objects inside Satoru's DomainExpansion prefab.</summary>
    public void AutoBindReferences()
    {
        if (domainBarrierRenderer == null)
        {
            Transform t = transform.Find("DomainBarrier");
            if (t != null) domainBarrierRenderer = t.GetComponent<Renderer>();
        }
        if (casterAnchor == null)
            casterAnchor = transform.Find("CasterAnchor");

        if (hemisphereTransform == null)
            hemisphereTransform = transform.Find("SM_FX_CP_050_Hemisphere_03");
        if (hemisphereRenderer == null && hemisphereTransform != null)
            hemisphereRenderer = hemisphereTransform.GetComponentInChildren<Renderer>(true);

        if (circleTransform == null)
            circleTransform = transform.Find("SM_SQ_SuperCursedEnergy_CP_050_Circle");
        if (circleRenderer == null && circleTransform != null)
            circleRenderer = circleTransform.GetComponentInChildren<Renderer>(true);
    }

    public void CaptureBaseRotations(bool force = false)
    {
        if (_capturedBaseRots && !force)
            return;

        if (hemisphereTransform != null)
            _hemisphereBaseRot = hemisphereTransform.localRotation;
        if (circleTransform != null)
            _circleBaseRot = circleTransform.localRotation;
        _capturedBaseRots = true;
    }

    /// <summary>Starts the full cast + idle sequence from t = 0.</summary>
    public void PlayFromStart()
    {
        AutoBindReferences();
        CaptureBaseRotations();
        _elapsedTime = 0f;
        _isPlaying = true;
        EvaluateAtTime(0f);
    }

    /// <summary>Evaluates the exact visual state of the cast and idle animation at time t (seconds).</summary>
    public void EvaluateAtTime(float t)
    {
        AutoBindReferences();
        CaptureBaseRotations();

        _elapsedTime = Mathf.Max(0f, t);

        float expandDur = Mathf.Max(0.01f, whiteExpandDuration);
        float fadeDur = Mathf.Max(0.01f, nebulaFadeDuration);

        // Phase 1 (0 -> expandDur): White circle expands from behind CasterAnchor to engulf the entire sphere
        float expandLinear = Mathf.Clamp01(_elapsedTime / expandDur);
        float expandProgress = Mathf.SmoothStep(0f, 1f, expandLinear);

        // Phase 2 (expandDur -> expandDur + fadeDur): Fade white -> SpaceNebula, fade in Hemisphere & Circle
        float fadeLinear = Mathf.Clamp01((_elapsedTime - expandDur) / fadeDur);
        float nebulaFade = Mathf.SmoothStep(0f, 1f, fadeLinear);
        float meshAlpha = nebulaFade;

        // Phase 3 (continuous): Left-to-right nebula scroll + 1 deg/s Roll rotation
        float scrollOffset = (_elapsedTime * nebulaScrollSpeed) % 1f;
        float rollAngleDeg = _elapsedTime * rollDegreesPerSecond;

        // 1. Update DomainBarrier shader properties via MaterialPropertyBlock
        if (domainBarrierRenderer != null)
        {
            if (_barrierMpb == null) _barrierMpb = new MaterialPropertyBlock();
            domainBarrierRenderer.GetPropertyBlock(_barrierMpb);

            Vector3 originDirOS = ComputeBarrierOriginDirOS();
            _barrierMpb.SetVector(OriginDirId, new Vector4(originDirOS.x, originDirOS.y, originDirOS.z, 0f));
            _barrierMpb.SetFloat(ExpandProgressId, expandProgress);
            _barrierMpb.SetFloat(NebulaFadeId, nebulaFade);
            _barrierMpb.SetFloat(ScrollOffsetId, scrollOffset);
            _barrierMpb.SetFloat(OverallAlphaId, 1f);
            domainBarrierRenderer.SetPropertyBlock(_barrierMpb);
        }

        // 2. Fade & roll-rotate Hemisphere and Circle
        Vector3 axis = rollAxisLocal.sqrMagnitude > 0.0001f ? rollAxisLocal.normalized : Vector3.right;
        Quaternion rollDelta = Quaternion.AngleAxis(rollAngleDeg, axis);

        if (hemisphereTransform != null)
            hemisphereTransform.localRotation = rollDelta * _hemisphereBaseRot;
        if (circleTransform != null)
            circleTransform.localRotation = rollDelta * _circleBaseRot;

        ApplyRendererAlpha(hemisphereRenderer, ref _hemisphereMpb, meshAlpha);
        ApplyRendererAlpha(circleRenderer, ref _circleMpb, meshAlpha);
    }

    /// <summary>Restores the prefab to its clean authored pose and full visibility (for stopping Editor preview).</summary>
    public void RestoreAuthoredState()
    {
        _isPlaying = false;
        _elapsedTime = 0f;

        if (_capturedBaseRots)
        {
            if (hemisphereTransform != null) hemisphereTransform.localRotation = _hemisphereBaseRot;
            if (circleTransform != null) circleTransform.localRotation = _circleBaseRot;
        }

        if (domainBarrierRenderer != null)
            domainBarrierRenderer.SetPropertyBlock(null);
        if (hemisphereRenderer != null)
            hemisphereRenderer.SetPropertyBlock(null);
        if (circleRenderer != null)
            circleRenderer.SetPropertyBlock(null);
    }

    private Vector3 ComputeBarrierOriginDirOS()
    {
        if (domainBarrierRenderer == null || casterAnchor == null)
            return Vector3.left;

        // Direction in DomainBarrier's object space toward the side behind CasterAnchor
        Vector3 anchorInBarrierOS = domainBarrierRenderer.transform.InverseTransformPoint(casterAnchor.position);
        if (anchorInBarrierOS.sqrMagnitude < 1e-6f)
            return Vector3.left;
        return anchorInBarrierOS.normalized;
    }

    private static void ApplyRendererAlpha(Renderer r, ref MaterialPropertyBlock mpb, float alpha)
    {
        if (r == null)
            return;

        if (mpb == null) mpb = new MaterialPropertyBlock();
        r.GetPropertyBlock(mpb);

        Color baseCol = Color.white;
        Material shared = r.sharedMaterial;
        if (shared != null)
        {
            if (shared.HasProperty(BaseColorId))
                baseCol = shared.GetColor(BaseColorId);
            else if (shared.HasProperty(ColorId))
                baseCol = shared.GetColor(ColorId);
        }

        baseCol.a = Mathf.Clamp01(alpha);
        mpb.SetColor(BaseColorId, baseCol);
        mpb.SetColor(ColorId, baseCol);
        r.SetPropertyBlock(mpb);
    }
}
