using UnityEngine;
using JJK.Networking;

/// <summary>
/// Sukuna's single-slash Dismantle projectile.
/// Flies outward along a world-space travel direction while growing linearly in length
/// along its solved slash axis, rendering as a glowing red line and despawning at max distance.
/// Designed so a ParticleSystem / VFX prefab can be attached directly as a child later.
/// </summary>
[RequireComponent(typeof(LineRenderer))]
public class DismantleSlashProjectile : MonoBehaviour
{
    private static int _nextSlashId = 1;

    /// <summary>Allocates a globally unique slash ID shared across single and grid Dismantle projectiles.</summary>
    public static int AllocateSlashId() => _nextSlashId++;

    private LineRenderer _lineRenderer;
    private int _slashId;
    private Vector3 _travelDirection;
    private Vector3 _slashAxis;
    private Vector3 _cutNormal;
    private float _speed;
    private float _currentLength;
    private float _lengthGrowthPerSecond;
    private float _maxDistance;
    private float _distanceTraveled;
    private bool _initialized;
    private bool _isRemoteReplica;
    private bool _hitRemotePlayer;

    /// <summary>
    /// Configures and launches the slash projectile in world units (already scaled to scene scale).
    /// </summary>
    public void Initialize(
        Vector3 startPosition,
        Vector3 travelDirection,
        Vector3 slashAxis,
        float speed,
        float initialLength,
        float lengthGrowthPerSecond,
        float lineWidth,
        float maxDistance,
        Material sharedSlashMaterial,
        bool isRemoteReplica = false)
    {
        _isRemoteReplica = isRemoteReplica;
        _hitRemotePlayer = false;
        _slashId = _nextSlashId++;
        transform.position = startPosition;
        _travelDirection = travelDirection.normalized;
        // Ensure slashAxis is orthogonal to travelDirection
        Vector3 orthoAxis = slashAxis - Vector3.Dot(slashAxis, _travelDirection) * _travelDirection;
        _slashAxis = orthoAxis.sqrMagnitude > 0.0001f ? orthoAxis.normalized : Vector3.Cross(_travelDirection, Vector3.up).normalized;

        // Plane normal of the 2D sheet swept by this slash line
        _cutNormal = Vector3.Cross(_travelDirection, _slashAxis).normalized;
        if (_cutNormal.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.LookRotation(_travelDirection, _cutNormal);

        _speed = speed;
        _currentLength = initialLength;
        _lengthGrowthPerSecond = lengthGrowthPerSecond;
        _maxDistance = maxDistance;
        _distanceTraveled = 0f;

        _lineRenderer = GetComponent<LineRenderer>();
        _lineRenderer.useWorldSpace = true;
        _lineRenderer.positionCount = 2;
        _lineRenderer.startWidth = lineWidth;
        _lineRenderer.endWidth = lineWidth;
        _lineRenderer.numCapVertices = 4;
        _lineRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        _lineRenderer.receiveShadows = false;
        if (sharedSlashMaterial != null)
            _lineRenderer.sharedMaterial = sharedSlashMaterial;

        UpdateLineEndpoints();
        _initialized = true;
    }

    private void Update()
    {
        if (!_initialized)
            return;

        float dt = Time.deltaTime;
        float step = _speed * dt;
        Vector3 prevPos = transform.position;

        transform.position += _travelDirection * step;
        _distanceTraveled += step;
        _currentLength += _lengthGrowthPerSecond * dt;

        if (!_isRemoteReplica)
        {
            if (!MultiplayerCombatEvents.IsMultiplayerActive)
                CheckKoGuyHits(prevPos, step);
            else
                CheckRemotePlayerHit(prevPos, step);

            CheckBuildingHits(prevPos, step);
        }
        UpdateLineEndpoints();

        if (_distanceTraveled >= _maxDistance)
            Destroy(gameObject);
    }

    private void CheckRemotePlayerHit(Vector3 prevPos, float step)
    {
        if (_hitRemotePlayer)
            return;

        RemotePlayerAvatarController remote = RemotePlayerAvatarController.ActiveRemote;
        if (remote == null)
            return;

        float halfLen = _currentLength * 0.5f;
        float hitR = remote.WorldHitRadius;
        Vector3 toRemote = remote.WorldCenter - prevPos;

        float alongTravel = Vector3.Dot(toRemote, _travelDirection);
        if (alongTravel < -hitR || alongTravel > step + hitR)
            return;
        if (Mathf.Abs(Vector3.Dot(toRemote, _slashAxis)) > halfLen + hitR)
            return;
        if (Mathf.Abs(Vector3.Dot(toRemote, _cutNormal)) > hitR)
            return;

        _hitRemotePlayer = true;
        MultiplayerCombatEvents.RaiseLocalAttackHitRemotePlayer(RemoteTechniqueKind.Dismantle);
    }

    private void CheckBuildingHits(Vector3 prevPos, float step)
    {
        var buildings = ShibuyaSliceableBuilding.ActiveBuildings;
        if (buildings.Count == 0)
            return;

        float halfLen = _currentLength * 0.5f;

        for (int i = buildings.Count - 1; i >= 0; i--)
        {
            ShibuyaSliceableBuilding bldg = buildings[i];
            if (bldg == null)
                continue;

            Bounds b = bldg.WorldBounds;
            // Projected extents of the building AABB onto our 3 orthonormal slash axes
            Vector3 ext = b.extents;
            float rTravel = Mathf.Abs(_travelDirection.x) * ext.x + Mathf.Abs(_travelDirection.y) * ext.y + Mathf.Abs(_travelDirection.z) * ext.z;
            float rSlash  = Mathf.Abs(_slashAxis.x) * ext.x + Mathf.Abs(_slashAxis.y) * ext.y + Mathf.Abs(_slashAxis.z) * ext.z;
            float rNormal = Mathf.Abs(_cutNormal.x) * ext.x + Mathf.Abs(_cutNormal.y) * ext.y + Mathf.Abs(_cutNormal.z) * ext.z;

            Vector3 toCenter = b.center - prevPos;
            float alongTravel = Vector3.Dot(toCenter, _travelDirection);
            if (alongTravel < -rTravel || alongTravel > step + rTravel)
                continue;

            float alongSlash = Mathf.Abs(Vector3.Dot(toCenter, _slashAxis));
            if (alongSlash > halfLen + rSlash)
                continue;

            float offPlane = Mathf.Abs(Vector3.Dot(toCenter, _cutNormal));
            if (offPlane > rNormal * 0.92f)
                continue;

            Vector3 cutPoint = prevPos + _travelDirection * Mathf.Clamp(alongTravel, 0f, step);
            bldg.TryApplyDismantleSlice(_slashId, cutPoint, _cutNormal);
        }
    }

    private void CheckKoGuyHits(Vector3 prevPos, float step)
    {
        var enemies = KoGuyController.ActiveEnemies;
        if (enemies.Count == 0)
            return;

        float halfLen = _currentLength * 0.5f;

        // Iterate backwards safely in case an enemy removes itself
        for (int i = enemies.Count - 1; i >= 0; i--)
        {
            KoGuyController enemy = enemies[i];
            if (enemy == null || !enemy.CanBeSliced)
                continue;

            float hitR = enemy.WorldHitRadius;
            Vector3 toEnemy = enemy.WorldCenter - prevPos;

            float alongTravel = Vector3.Dot(toEnemy, _travelDirection);
            if (alongTravel < -hitR || alongTravel > step + hitR)
                continue;

            float alongSlash = Mathf.Abs(Vector3.Dot(toEnemy, _slashAxis));
            if (alongSlash > halfLen + hitR)
                continue;

            float offPlane = Mathf.Abs(Vector3.Dot(toEnemy, _cutNormal));
            if (offPlane > hitR)
                continue;

            Vector3 cutPoint = prevPos + _travelDirection * Mathf.Clamp(alongTravel, 0f, step);
            enemy.TryApplyDismantleSlice(_slashId, cutPoint, _cutNormal);
        }
    }

    private void UpdateLineEndpoints()
    {
        Vector3 halfSpan = _slashAxis * (_currentLength * 0.5f);
        Vector3 center = transform.position;
        _lineRenderer.SetPosition(0, center - halfSpan);
        _lineRenderer.SetPosition(1, center + halfSpan);
    }
}
