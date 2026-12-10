using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Controls a Ko-Guy enemy:
///  - Grazes slowly around its patrol area in Shibuya Crossing.
///  - Fires tiny green cube projectiles forward that despawn on contact with Sukuna.
///  - Supports exact Dismantle mesh slicing along the slash cut plane, including
///    multi-slash slicing within a tiny time window before exploding into falling
///    debris that lands on the ground and despawns after 1 second.
/// </summary>
public class KoGuyController : MonoBehaviour
{
    private const float BodyRadiusMeters = 0.5f;
    private const float BodyHeightMeters = 1.8f;
    private const float FloorClearanceMeters = 0.08f;
    private const float ObstacleClearanceMeters = 0.06f;
    private const float PursuitHealthThreshold = 0.75f;
    private const float FastHealthThreshold = 0.5f;
    private const float FastSpeedMultiplier = 1.5f;
    private const float PursuitStopDistanceMeters = 1.35f;
    private static readonly float[] DetourAngles = { 45f, -45f, 90f, -90f };

    // Global zero-allocation registry for DismantleSlashProjectile hit detection
    public static readonly List<KoGuyController> ActiveEnemies = new List<KoGuyController>(8);

    [Header("Grazing / Patrol (Real-World Meters, Auto-Scaled)")]
    public float grazeSpeedMetersPerSec = 1.4f;
    public float turnSpeedDegPerSec = 90f;
    public float grazeRadiusMeters = 12f;
    public float minIdleTime = 0.8f;
    public float maxIdleTime = 2.2f;

    [Header("Green Cube Projectile")]
    public Material projectileMaterial;
    public float fireIntervalSeconds = 2.4f;
    public float projectileSpeedMetersPerSec = 10f;
    public float projectileSizeMeters = 0.22f;
    public float sukunaHitRadiusMeters = 0.85f;

    [Header("Dismantle Slicing & Explosion")]
    public Material cutInteriorMaterial;
    [Tooltip("Hit radius around Ko-Guy's center for Dismantle slash intersection (meters).")]
    public float hitRadiusMeters = 1.15f;
    [Tooltip("Tiny time window (seconds) after the 1st slash during which a 2nd slash can slice him again before exploding.")]
    public float multiSliceWindowSeconds = 0.16f;
    [Tooltip("Outward explosion speed of sliced parts (meters/sec).")]
    public float explosionSpeedMetersPerSec = 5.5f;
    [Tooltip("Seconds after landing on the ground before sliced parts despawn.")]
    public float despawnAfterLandSeconds = 1.0f;

    public event Action<KoGuyController> OnKilled;

    /// <summary>Fired when any Ko-Guy is killed (for achievements / tutorials).</summary>
    public static event Action<KoGuyController> AnyKilled;

    /// <summary>
    /// Fired whenever a player attack lands on a live Ko-Guy (drives the combo meter).
    /// </summary>
    public static event Action<KoGuyController> AnyHit;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticEvents()
    {
        AnyKilled = null;
        AnyHit = null;
    }

    private void ReportDeath()
    {
        Vector3 dropPosition = transform.position;
        dropPosition.y = _groundY;
        if (!IsPositionClear(dropPosition, _worldScale))
            dropPosition = _lastClearGroundPosition;
        KoGuyExperienceOrb.Spawn(dropPosition, _worldScale);
        AnyHit?.Invoke(this);
        OnKilled?.Invoke(this);
        AnyKilled?.Invoke(this);
    }

    private Vector3 _homeCenter;
    private Vector3 _lastClearGroundPosition;
    private bool _spawnAreaConfigured;
    private Vector3 _grazeTarget;
    private float _idleTimer;
    private float _fireTimer;
    private float _worldScale = 100f;
    private float _groundY;
    private Transform _sukunaTransform;

    // Multi-slice state
    private bool _isDying;
    private float _sliceWindowTimer;
    private readonly List<int> _processedSlashIds = new List<int>(4);
    private readonly List<GameObject> _currentPieces = new List<GameObject>(12);
    private readonly List<Vector3> _pieceCutNormals = new List<Vector3>(12);
    private Vector3 _lastCutCenter;

    // Animation
    private static readonly int IsRunningHash = Animator.StringToHash("IsRunning");
    private Animator _animator;
    private bool _isRunningAnim;

    // External Limitless force (Blue attraction / Red repulsion) & Unlimited Void freeze state
    private Vector3 _externalVelocity;
    private bool _isUnderExternalForce;
    private bool _receivedForceThisFrame;
    private bool _isFrozenInVoid;
    private float _animatorSpeedBeforeVoid;

    public bool IsAlive => !_isDying;
    public bool IsFrozenInVoid => _isFrozenInVoid;
    public bool CanBeSliced => !_isDying || _sliceWindowTimer > 0f;
    public float WorldHitRadius => hitRadiusMeters * _worldScale;
    public Vector3 WorldCenter => transform.position + Vector3.up * (0.95f * _worldScale);

    private void OnEnable()
    {
        if (!ActiveEnemies.Contains(this))
            ActiveEnemies.Add(this);
    }

    private void OnDisable()
    {
        ActiveEnemies.Remove(this);
    }

    private void Start()
    {
        if (!_spawnAreaConfigured)
        {
            _homeCenter = transform.position;
            _groundY = transform.position.y;
            DetectWorldScale();
        }
        _lastClearGroundPosition = transform.position;
        _animator = GetComponentInChildren<Animator>();
        SetRunningAnimation(false);

        if (PlayerStats.Active != null)
            _sukunaTransform = PlayerStats.Active.transform;
        else
        {
            var playerDriver = FindAnyObjectByType<PlayerBodyTrackingDriver>();
            if (playerDriver != null)
                _sukunaTransform = playerDriver.transform;
        }

        _fireTimer = UnityEngine.Random.Range(0.8f, fireIntervalSeconds);
        PickNewGrazeTarget();
    }

    private void SetRunningAnimation(bool running)
    {
        if (_animator == null || !_animator.isActiveAndEnabled)
            return;
        if (_isRunningAnim == running)
            return;
        _isRunningAnim = running;
        _animator.SetBool(IsRunningHash, running);
    }

    public void ConfigureSpawnArea(Vector3 center, float groundY, float worldScale, Transform sukuna)
    {
        _spawnAreaConfigured = true;
        _homeCenter = center;
        _groundY = groundY;
        _worldScale = worldScale;
        _sukunaTransform = sukuna;
        PickNewGrazeTarget();
    }

    private void DetectWorldScale()
    {
        // Infer scale from renderer bounds height (~110-180 units at 100x Shibuya scale)
        Renderer[] renderers = GetComponentsInChildren<Renderer>();
        if (renderers.Length > 0)
        {
            Bounds b = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
                b.Encapsulate(renderers[i].bounds);
            if (b.size.y > 20f)
                _worldScale = 100f;
            else
                _worldScale = 1f;
        }
    }

    private void Update()
    {
        float dt = Time.deltaTime;

        if (_isDying)
        {
            _sliceWindowTimer -= dt;
            if (_sliceWindowTimer <= 0f)
                ExplodeAllPiecesAndDestroyRoot();
            return;
        }

        if (_isFrozenInVoid)
            return;

        if (_isUnderExternalForce)
        {
            SetRunningAnimation(false);
            UpdateExternalMotion(dt);
            return;
        }

        PlayerStats player = PlayerStats.Active;
        UpdateGroundMovement(dt, player);
        UpdateShooting(dt);
    }

    /// <summary>
    /// Instantly freezes this Ko-Guy in place when caught inside Gojo Satoru's Unlimited Void barrier.
    /// </summary>
    public void FreezeInUnlimitedVoid()
    {
        if (_isDying || _isFrozenInVoid)
            return;

        _isFrozenInVoid = true;
        _isUnderExternalForce = false;
        _receivedForceThisFrame = false;
        _externalVelocity = Vector3.zero;

        if (_animator == null)
            _animator = GetComponentInChildren<Animator>();
        if (_animator != null)
        {
            _animatorSpeedBeforeVoid = _animator.speed;
            _animator.speed = 0f;
        }
    }

    public void UnfreezeFromUnlimitedVoid()
    {
        if (!_isFrozenInVoid)
            return;

        _isFrozenInVoid = false;
        if (_animator != null)
            _animator.speed = _animatorSpeedBeforeVoid;
    }

    /// <summary>
    /// Pulls an alive Ko-Guy toward the outer shell of a Limitless Blue orb so it clusters
    /// around the outside of the orb without obscuring the orb itself.
    /// </summary>
    public void PullTowardOrbShell(Vector3 orbCenter, float shellRadius, float pullAccel, float dampRate, float dt)
    {
        if (!IsAlive || dt <= 0.00001f)
            return;

        _isUnderExternalForce = true;
        _receivedForceThisFrame = true;

        Vector3 offset = WorldCenter - orbCenter;
        float dist = offset.magnitude;
        Vector3 radialDir = dist > 0.001f ? (offset / dist) : Vector3.up;

        // Signed radial error: positive = outside shell (pull inward), negative = inside shell (push outward)
        float radialError = dist - shellRadius;
        float radialFactor = Mathf.Clamp(radialError / Mathf.Max(0.25f * _worldScale, shellRadius * 0.6f), -2.5f, 1.5f);
        Vector3 accel = -radialDir * (pullAccel * radialFactor);

        // Subtle tangential swirl so captured enemies orbit cleanly outside the sphere
        Vector3 tangent = Vector3.Cross(Vector3.up, radialDir);
        if (tangent.sqrMagnitude < 0.01f)
            tangent = Vector3.Cross(Vector3.right, radialDir);
        tangent.Normalize();
        accel += tangent * (pullAccel * 0.12f);

        _externalVelocity += accel * dt;
        _externalVelocity *= Mathf.Exp(-dampRate * dt);
    }

    /// <summary>
    /// Applies a repulsive or external acceleration (e.g. Limitless Red) to an alive Ko-Guy.
    /// </summary>
    public void ApplyExternalAcceleration(Vector3 accel, float dt)
    {
        if (!IsAlive || dt <= 0.00001f)
            return;

        _isUnderExternalForce = true;
        _receivedForceThisFrame = true;
        _externalVelocity += accel * dt;
    }

    /// <summary>
    /// Immediately explodes an alive Ko-Guy on direct contact with Limitless Red.
    /// </summary>
    public void ExplodeFromRedImpact(Vector3 impactCenter)
    {
        ShatterFromImpact(impactCenter);
    }

    public void ShatterFromImpact(Vector3 impactCenter)
    {
        if (_isDying)
            return;

        _isDying = true;
        _sliceWindowTimer = 0f;
        _lastCutCenter = impactCenter;
        ReportDeath();

        // Collect original child meshes (both static MeshFilters and animated SkinnedMeshRenderers)
        CollectSliceablePieces();

        // Apply 2 quick orthogonal slices through his center so he shatters into visible exploding chunks
        Vector3 center = WorldCenter;
        SliceCurrentPiecesByPlane(new Plane(Vector3.up, center));
        SliceCurrentPiecesByPlane(new Plane(transform.right.sqrMagnitude > 0.01f ? transform.right : Vector3.right, center));

        ExplodeAllPiecesAndDestroyRoot();
    }

    private void CollectSliceablePieces()
    {
        if (_animator != null)
            _animator.enabled = false;

        MeshFilter[] childFilters = GetComponentsInChildren<MeshFilter>();
        foreach (MeshFilter mf in childFilters)
        {
            if (mf == null || mf.sharedMesh == null) continue;
            MeshRenderer mr = mf.GetComponent<MeshRenderer>();
            if (mr == null || !mr.enabled) continue;
            _currentPieces.Add(mf.gameObject);
            _pieceCutNormals.Add(Vector3.zero);
        }

        SkinnedMeshRenderer[] skinnedRenderers = GetComponentsInChildren<SkinnedMeshRenderer>();
        foreach (SkinnedMeshRenderer smr in skinnedRenderers)
        {
            if (smr == null || !smr.enabled || smr.sharedMesh == null) continue;

            Mesh baked = new Mesh { name = smr.name + "_Baked" };
            // useScale: false preserves the FBX's 100x skeleton world-space size when placed at scale (1,1,1)
            smr.BakeMesh(baked, false);
            baked.RecalculateBounds();

            GameObject bakedGo = new GameObject(smr.name + "_Sliceable");
            bakedGo.transform.position = smr.transform.position;
            bakedGo.transform.rotation = smr.transform.rotation;
            bakedGo.transform.localScale = Vector3.one;

            MeshFilter bmf = bakedGo.AddComponent<MeshFilter>();
            bmf.sharedMesh = baked;

            MeshRenderer bmr = bakedGo.AddComponent<MeshRenderer>();
            bmr.sharedMaterials = smr.sharedMaterials;

            smr.enabled = false;
            _currentPieces.Add(bakedGo);
            _pieceCutNormals.Add(Vector3.zero);
        }
    }

    private void SliceCurrentPiecesByPlane(Plane worldPlane)
    {
        var nextPieces = new List<GameObject>(_currentPieces.Count * 2);
        var nextNormals = new List<Vector3>(_currentPieces.Count * 2);

        for (int i = 0; i < _currentPieces.Count; i++)
        {
            GameObject piece = _currentPieces[i];
            Vector3 prevNorm = _pieceCutNormals[i];
            if (piece == null) continue;

            MeshFilter mf = piece.GetComponent<MeshFilter>();
            MeshRenderer mr = piece.GetComponent<MeshRenderer>();
            if (mf == null || mf.sharedMesh == null || mr == null)
            {
                nextPieces.Add(piece);
                nextNormals.Add(prevNorm);
                continue;
            }

            MeshSlicer.SliceResult sliced = MeshSlicer.Slice(mf.sharedMesh, piece.transform, worldPlane);
            if (!sliced.WasSliced)
            {
                float side = worldPlane.GetDistanceToPoint(mr.bounds.center) >= 0f ? 1f : -1f;
                nextPieces.Add(piece);
                nextNormals.Add((prevNorm + worldPlane.normal * side).normalized);
                continue;
            }

            Material baseMat = mr.sharedMaterial;
            Material capMat = cutInteriorMaterial != null ? cutInteriorMaterial : baseMat;

            GameObject posGo = CreateSlicedPieceObject(piece, sliced.PositiveMesh, baseMat, capMat, "_Pos");
            GameObject negGo = CreateSlicedPieceObject(piece, sliced.NegativeMesh, baseMat, capMat, "_Neg");

            nextPieces.Add(posGo);
            nextNormals.Add((prevNorm + worldPlane.normal).normalized);
            nextPieces.Add(negGo);
            nextNormals.Add((prevNorm - worldPlane.normal).normalized);

            Destroy(piece);
        }

        _currentPieces.Clear();
        _pieceCutNormals.Clear();
        _currentPieces.AddRange(nextPieces);
        _pieceCutNormals.AddRange(nextNormals);
    }

    private void UpdateExternalMotion(float dt)
    {
        if (!_receivedForceThisFrame)
        {
            // Gravity pulls airborne Ko-Guy back to the ground once Blue/Red stops acting on it
            _externalVelocity.y -= 9.81f * _worldScale * dt;
            _externalVelocity.x *= Mathf.Exp(-1.2f * dt);
            _externalVelocity.z *= Mathf.Exp(-1.2f * dt);
        }
        _receivedForceThisFrame = false;

        Vector3 displacement = _externalVelocity * dt;
        displacement.y = Mathf.Max(displacement.y, _groundY - transform.position.y);
        transform.position += LimitMovement(displacement, out Vector3 obstacleNormal);
        if (obstacleNormal != Vector3.zero && Vector3.Dot(_externalVelocity, obstacleNormal) < 0f)
            _externalVelocity = Vector3.ProjectOnPlane(_externalVelocity, obstacleNormal);
        RememberClearGroundPosition();

        // Ground collision
        if (transform.position.y <= _groundY)
        {
            Vector3 p = transform.position;
            p.y = _groundY;
            transform.position = p;
            if (_externalVelocity.y < 0f)
                _externalVelocity.y = 0f;

            // Friction on ground
            _externalVelocity.x *= Mathf.Exp(-6f * dt);
            _externalVelocity.z *= Mathf.Exp(-6f * dt);

            if (_externalVelocity.sqrMagnitude < (0.15f * _worldScale) * (0.15f * _worldScale))
            {
                _externalVelocity = Vector3.zero;
                _isUnderExternalForce = false;
                PickNewGrazeTarget();
            }
        }
    }

    private void UpdateGroundMovement(float dt, PlayerStats player)
    {
        bool pursuing = player != null && player.health > 0f && player.HealthNormalized <= PursuitHealthThreshold;
        if (!pursuing && _idleTimer > 0f)
        {
            SetRunningAnimation(false);
            _idleTimer -= dt;
            return;
        }

        Vector3 target = pursuing ? player.transform.position : _grazeTarget;
        Vector3 toTarget = target - transform.position;
        toTarget.y = 0f;
        float dist = toTarget.magnitude;

        float stopDistance = (pursuing ? PursuitStopDistanceMeters : 0.6f) * _worldScale;
        if (dist <= stopDistance)
        {
            SetRunningAnimation(false);
            if (!pursuing)
            {
                _idleTimer = UnityEngine.Random.Range(minIdleTime, maxIdleTime);
                PickNewGrazeTarget();
            }
            return;
        }

        Vector3 moveDir = toTarget / dist;
        float speedMultiplier = pursuing && player.HealthNormalized <= FastHealthThreshold ? FastSpeedMultiplier : 1f;
        float step = Mathf.Min(grazeSpeedMetersPerSec * speedMultiplier * _worldScale * dt, dist - stopDistance);
        Vector3 movement = LimitMovement(moveDir * step, out _);
        if (movement.sqrMagnitude < step * step * 0.99f)
        {
            foreach (float angle in DetourAngles)
            {
                Vector3 detour = Quaternion.AngleAxis(angle, Vector3.up) * moveDir * step;
                Vector3 available = LimitMovement(detour, out _);
                if (available.sqrMagnitude <= movement.sqrMagnitude)
                    continue;
                movement = available;
                if (movement.sqrMagnitude >= step * step * 0.99f)
                    break;
            }
        }

        bool moving = movement.sqrMagnitude > 0.0001f;
        SetRunningAnimation(moving);
        if (!moving && !pursuing)
            PickNewGrazeTarget();

        Vector3 facing = pursuing || !moving ? moveDir : movement.normalized;
        Quaternion desiredRot = Quaternion.LookRotation(facing, Vector3.up);
        transform.rotation = Quaternion.RotateTowards(transform.rotation, desiredRot, turnSpeedDegPerSec * dt);
        transform.position += movement;
        if (moving)
            _lastClearGroundPosition = transform.position;
    }

    internal static bool IsPositionClear(Vector3 position, float worldScale)
    {
        GetBodyCapsule(position, worldScale, out Vector3 bottom, out Vector3 top, out float radius);
        return !Physics.CheckCapsule(bottom, top, radius, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
    }

    private static void GetBodyCapsule(Vector3 position, float scale, out Vector3 bottom, out Vector3 top, out float radius)
    {
        radius = BodyRadiusMeters * scale;
        bottom = position + Vector3.up * ((FloorClearanceMeters + BodyRadiusMeters) * scale);
        top = position + Vector3.up * ((BodyHeightMeters - BodyRadiusMeters) * scale);
    }

    private Vector3 LimitMovement(Vector3 displacement, out Vector3 obstacleNormal)
    {
        obstacleNormal = Vector3.zero;
        float distance = displacement.magnitude;
        if (distance <= Mathf.Epsilon)
            return Vector3.zero;

        Vector3 direction = displacement / distance;
        float clearance = ObstacleClearanceMeters * _worldScale;
        GetBodyCapsule(transform.position, _worldScale, out Vector3 bottom, out Vector3 top, out float radius);
        if (Physics.CapsuleCast(bottom, top, radius, direction, out RaycastHit hit,
                distance + clearance, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            obstacleNormal = hit.normal;
            displacement = direction * Mathf.Max(0f, hit.distance - clearance);
        }

        // Sweeps skip colliders that already overlap the capsule, such as newly fallen rubble.
        return IsPositionClear(transform.position + displacement, _worldScale) ? displacement : Vector3.zero;
    }

    private void RememberClearGroundPosition()
    {
        Vector3 position = transform.position;
        position.y = _groundY;
        if (IsPositionClear(position, _worldScale))
            _lastClearGroundPosition = position;
    }

    private void PickNewGrazeTarget()
    {
        Vector2 rand = UnityEngine.Random.insideUnitCircle * (grazeRadiusMeters * _worldScale);
        _grazeTarget = new Vector3(_homeCenter.x + rand.x, _groundY, _homeCenter.z + rand.y);
    }

    private void UpdateShooting(float dt)
    {
        _fireTimer -= dt;
        if (_fireTimer > 0f)
            return;

        _fireTimer = fireIntervalSeconds;
        FireGreenCubeProjectile();
    }

    private void FireGreenCubeProjectile()
    {
        GameObject projGo = GameObject.CreatePrimitive(PrimitiveType.Cube);
        projGo.name = "KoGuy_GreenCubeProjectile";

        float size = projectileSizeMeters * _worldScale;
        projGo.transform.localScale = Vector3.one * size;
        projGo.transform.position = transform.position + Vector3.up * (1.45f * _worldScale) + transform.forward * (0.65f * _worldScale);
        projGo.transform.rotation = transform.rotation;

        Collider col = projGo.GetComponent<Collider>();
        if (col != null) col.isTrigger = true;

        MeshRenderer mr = projGo.GetComponent<MeshRenderer>();
        if (mr != null)
        {
            if (projectileMaterial != null)
            {
                mr.sharedMaterial = projectileMaterial;
            }
            else
            {
                Shader s = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                Material m = new Material(s);
                if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", new Color(0.15f, 0.95f, 0.25f, 1f));
                if (m.HasProperty("_Color")) m.SetColor("_Color", new Color(0.15f, 0.95f, 0.25f, 1f));
                mr.material = m;
            }
        }

        KoGuyProjectile proj = projGo.AddComponent<KoGuyProjectile>();
        proj.Initialize(
            transform.forward,
            projectileSpeedMetersPerSec * _worldScale,
            PlayerStats.Active != null ? PlayerStats.Active.transform : _sukunaTransform,
            sukunaHitRadiusMeters * _worldScale,
            8f
        );
    }

    /// <summary>
    /// Slices Ko-Guy (or his already-sliced pieces during the multi-slice window) along the exact Dismantle cut plane.
    /// </summary>
    public bool TryApplyDismantleSlice(int slashId, Vector3 cutPoint, Vector3 cutNormal)
    {
        if (!CanBeSliced || _processedSlashIds.Contains(slashId))
            return false;

        _processedSlashIds.Add(slashId);
        Plane worldPlane = new Plane(cutNormal.normalized, cutPoint);
        _lastCutCenter = cutPoint;

        if (!_isDying)
        {
            // First slash: detach child meshes (static or baked skinned) into sliceable working pieces
            _isDying = true;
            _sliceWindowTimer = multiSliceWindowSeconds;
            ReportDeath();

            CollectSliceablePieces();
        }

        // Slice every current piece that intersects the cut plane
        var nextPieces = new List<GameObject>(_currentPieces.Count * 2);
        var nextNormals = new List<Vector3>(_currentPieces.Count * 2);

        for (int i = 0; i < _currentPieces.Count; i++)
        {
            GameObject piece = _currentPieces[i];
            Vector3 prevNorm = _pieceCutNormals[i];
            if (piece == null) continue;

            MeshFilter mf = piece.GetComponent<MeshFilter>();
            MeshRenderer mr = piece.GetComponent<MeshRenderer>();
            if (mf == null || mf.sharedMesh == null || mr == null)
            {
                nextPieces.Add(piece);
                nextNormals.Add(prevNorm);
                continue;
            }

            MeshSlicer.SliceResult sliced = MeshSlicer.Slice(mf.sharedMesh, piece.transform, worldPlane);
            if (!sliced.WasSliced)
            {
                // Piece lies completely on one side of the cut plane — keep it intact and nudge away from plane
                float side = worldPlane.GetDistanceToPoint(mr.bounds.center) >= 0f ? 1f : -1f;
                nextPieces.Add(piece);
                nextNormals.Add((prevNorm + worldPlane.normal * side).normalized);
                continue;
            }

            Material baseMat = mr.sharedMaterial;
            Material capMat = cutInteriorMaterial != null ? cutInteriorMaterial : baseMat;

            GameObject posGo = CreateSlicedPieceObject(piece, sliced.PositiveMesh, baseMat, capMat, "_Pos");
            GameObject negGo = CreateSlicedPieceObject(piece, sliced.NegativeMesh, baseMat, capMat, "_Neg");

            // Slight visual seam separation along the cut plane so the slice reads immediately
            float seam = 0.025f * _worldScale;
            posGo.transform.position += worldPlane.normal * seam;
            negGo.transform.position -= worldPlane.normal * seam;

            nextPieces.Add(posGo);
            nextNormals.Add((prevNorm + worldPlane.normal).normalized);

            nextPieces.Add(negGo);
            nextNormals.Add((prevNorm - worldPlane.normal).normalized);

            Destroy(piece);
        }

        _currentPieces.Clear();
        _pieceCutNormals.Clear();
        _currentPieces.AddRange(nextPieces);
        _pieceCutNormals.AddRange(nextNormals);
        return true;
    }

    private GameObject CreateSlicedPieceObject(GameObject original, Mesh mesh, Material baseMat, Material capMat, string suffix)
    {
        GameObject go = new GameObject(original.name + suffix);
        go.transform.position = original.transform.position;
        go.transform.rotation = original.transform.rotation;
        go.transform.localScale = original.transform.lossyScale;

        MeshFilter mf = go.AddComponent<MeshFilter>();
        mf.sharedMesh = mesh;

        MeshRenderer mr = go.AddComponent<MeshRenderer>();
        if (mesh.subMeshCount > 1)
        {
            Material[] mats = new Material[mesh.subMeshCount];
            mats[0] = baseMat;
            for (int m = 1; m < mats.Length; m++)
                mats[m] = capMat;
            mr.sharedMaterials = mats;
        }
        else
        {
            mr.sharedMaterial = baseMat;
        }

        return go;
    }

    private void ExplodeAllPiecesAndDestroyRoot()
    {
        ActiveEnemies.Remove(this);

        for (int i = 0; i < _currentPieces.Count; i++)
        {
            GameObject piece = _currentPieces[i];
            if (piece == null) continue;

            piece.transform.SetParent(null, true);

            Vector3 dir = _pieceCutNormals[i];
            if (dir.sqrMagnitude < 0.01f)
                dir = (piece.transform.position - _lastCutCenter).normalized;
            if (dir.sqrMagnitude < 0.01f)
                dir = UnityEngine.Random.onUnitSphere;

            // Outward burst + upward pop + slight random scatter
            Vector3 velocity = (dir + Vector3.up * 0.65f + UnityEngine.Random.insideUnitSphere * 0.35f).normalized
                               * (explosionSpeedMetersPerSec * _worldScale);
            Vector3 angVel = UnityEngine.Random.insideUnitSphere * 260f;

            KoGuyDebrisPiece debris = piece.AddComponent<KoGuyDebrisPiece>();
            debris.PrepareForExplosion(_groundY, _worldScale, despawnAfterLandSeconds);
            debris.Launch(velocity, angVel);
        }

        _currentPieces.Clear();
        Destroy(gameObject);
    }
}
