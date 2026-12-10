using UnityEngine;
using JJK.Networking;

/// <summary>
/// Sukuna's left-hand 3x3 grid ("waffle net") Dismantle projectile.
/// Renders 4 lines along the solved slash axis and 4 perpendicular lines (forming a 3x3 grid of cells)
/// that grow linearly as they fly outward, slicing intersecting Ko-Guys and Shibuya buildings
/// along every grid line that cuts through them.
/// </summary>
public class DismantleGridProjectile : MonoBehaviour
{
    private const int LinesPerAxis = 4; // 4x4 lines = 3x3 grid of cells
    private const int TotalLines = LinesPerAxis * 2;
    private const float VisualOverhangFactor = 0.54f; // Slight 8% overhang past outer intersections

    private static readonly float[] NormalizedOffsets =
    {
        -0.5f,
        -1f / 6f,
        1f / 6f,
        0.5f
    };

    private readonly LineRenderer[] _uLines = new LineRenderer[LinesPerAxis];
    private readonly LineRenderer[] _vLines = new LineRenderer[LinesPerAxis];
    private readonly int[] _uSlashIds = new int[LinesPerAxis];
    private readonly int[] _vSlashIds = new int[LinesPerAxis];
    private int _gridSlashId;

    // Pre-allocated scratch buffers for multi-plane building slicing (zero per-frame GC allocation)
    private readonly Vector3[] _hitCutPoints = new Vector3[TotalLines];
    private readonly Vector3[] _hitCutNormals = new Vector3[TotalLines];

    private Vector3 _travelDirection;
    private Vector3 _axisU;
    private Vector3 _axisV;
    private float _speed;
    private float _currentSize;
    private float _sizeGrowthPerSecond;
    private float _maxDistance;
    private float _distanceTraveled;
    private bool _initialized;
    private bool _isRemoteReplica;
    private bool _hitRemotePlayer;

    /// <summary>
    /// Configures and launches the 3x3 grid Dismantle projectile in world units (already scaled to scene scale).
    /// </summary>
    public void Initialize(
        Vector3 startPosition,
        Vector3 travelDirection,
        Vector3 slashAxis,
        float speed,
        float initialSize,
        float sizeGrowthPerSecond,
        float lineWidth,
        float maxDistance,
        Material sharedSlashMaterial,
        bool isRemoteReplica = false)
    {
        _isRemoteReplica = isRemoteReplica;
        _hitRemotePlayer = false;
        _gridSlashId = DismantleSlashProjectile.AllocateSlashId();
        for (int i = 0; i < LinesPerAxis; i++)
        {
            _uSlashIds[i] = DismantleSlashProjectile.AllocateSlashId();
            _vSlashIds[i] = DismantleSlashProjectile.AllocateSlashId();
        }

        transform.position = startPosition;
        _travelDirection = travelDirection.normalized;

        // Orthonormalize U (solved slash axis) and V (perpendicular in camera plane) against travelDirection
        Vector3 orthoU = slashAxis - Vector3.Dot(slashAxis, _travelDirection) * _travelDirection;
        _axisU = orthoU.sqrMagnitude > 0.0001f
            ? orthoU.normalized
            : Vector3.Cross(_travelDirection, Vector3.up).normalized;
        _axisV = Vector3.Cross(_travelDirection, _axisU).normalized;

        if (_axisV.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.LookRotation(_travelDirection, _axisV);

        _speed = speed;
        _currentSize = initialSize;
        _sizeGrowthPerSecond = sizeGrowthPerSecond;
        _maxDistance = maxDistance;
        _distanceTraveled = 0f;

        for (int i = 0; i < LinesPerAxis; i++)
        {
            _uLines[i] = CreateGridLineRenderer("GridLine_U" + i, lineWidth, sharedSlashMaterial);
            _vLines[i] = CreateGridLineRenderer("GridLine_V" + i, lineWidth, sharedSlashMaterial);
        }

        UpdateLineEndpoints();
        _initialized = true;
    }

    private LineRenderer CreateGridLineRenderer(string childName, float lineWidth, Material sharedSlashMaterial)
    {
        GameObject child = new GameObject(childName);
        child.transform.SetParent(transform, false);

        LineRenderer lr = child.AddComponent<LineRenderer>();
        lr.useWorldSpace = true;
        lr.positionCount = 2;
        lr.startWidth = lineWidth;
        lr.endWidth = lineWidth;
        lr.numCapVertices = 4;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        if (sharedSlashMaterial != null)
            lr.sharedMaterial = sharedSlashMaterial;

        return lr;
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
        _currentSize += _sizeGrowthPerSecond * dt;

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

        float halfSpan = _currentSize * VisualOverhangFactor;
        float hitR = remote.WorldHitRadius;
        Vector3 toRemote = remote.WorldCenter - prevPos;

        float alongTravel = Vector3.Dot(toRemote, _travelDirection);
        if (alongTravel < -hitR || alongTravel > step + hitR)
            return;
        if (Mathf.Abs(Vector3.Dot(toRemote, _axisU)) > halfSpan + hitR)
            return;
        if (Mathf.Abs(Vector3.Dot(toRemote, _axisV)) > halfSpan + hitR)
            return;

        _hitRemotePlayer = true;
        MultiplayerCombatEvents.RaiseLocalAttackHitRemotePlayer(
            RemoteTechniqueKind.Cleave,
            MultiplayerCombatEvents.CleaveDamageAmount);
    }

    private void CheckKoGuyHits(Vector3 prevPos, float step)
    {
        var enemies = KoGuyController.ActiveEnemies;
        if (enemies.Count == 0)
            return;

        float halfSpan = _currentSize * VisualOverhangFactor;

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

            float alongU = Vector3.Dot(toEnemy, _axisU);
            if (Mathf.Abs(alongU) > halfSpan + hitR)
                continue;

            float alongV = Vector3.Dot(toEnemy, _axisV);
            if (Mathf.Abs(alongV) > halfSpan + hitR)
                continue;

            Vector3 hitBase = prevPos + _travelDirection * Mathf.Clamp(alongTravel, 0f, step);

            // Slice Ko-Guy by every U-line whose plane intersects him (normal = _axisV)
            for (int l = 0; l < LinesPerAxis; l++)
            {
                float offsetV = NormalizedOffsets[l] * _currentSize;
                if (Mathf.Abs(alongV - offsetV) <= hitR)
                {
                    Vector3 cutPoint = hitBase + _axisV * offsetV;
                    enemy.TryApplyDismantleSlice(_uSlashIds[l], cutPoint, _axisV);
                }
            }

            // Slice Ko-Guy by every V-line whose plane intersects him (normal = _axisU)
            for (int l = 0; l < LinesPerAxis; l++)
            {
                float offsetU = NormalizedOffsets[l] * _currentSize;
                if (Mathf.Abs(alongU - offsetU) <= hitR)
                {
                    Vector3 cutPoint = hitBase + _axisU * offsetU;
                    enemy.TryApplyDismantleSlice(_vSlashIds[l], cutPoint, _axisU);
                }
            }
        }
    }

    private void CheckBuildingHits(Vector3 prevPos, float step)
    {
        var buildings = ShibuyaSliceableBuilding.ActiveBuildings;
        if (buildings.Count == 0)
            return;

        float halfSpan = _currentSize * VisualOverhangFactor;

        for (int i = buildings.Count - 1; i >= 0; i--)
        {
            ShibuyaSliceableBuilding bldg = buildings[i];
            if (bldg == null)
                continue;

            Bounds b = bldg.WorldBounds;
            Vector3 ext = b.extents;

            float rTravel = Mathf.Abs(_travelDirection.x) * ext.x + Mathf.Abs(_travelDirection.y) * ext.y + Mathf.Abs(_travelDirection.z) * ext.z;
            float rU      = Mathf.Abs(_axisU.x) * ext.x + Mathf.Abs(_axisU.y) * ext.y + Mathf.Abs(_axisU.z) * ext.z;
            float rV      = Mathf.Abs(_axisV.x) * ext.x + Mathf.Abs(_axisV.y) * ext.y + Mathf.Abs(_axisV.z) * ext.z;

            Vector3 toCenter = b.center - prevPos;
            float alongTravel = Vector3.Dot(toCenter, _travelDirection);
            if (alongTravel < -rTravel || alongTravel > step + rTravel)
                continue;

            float alongU = Vector3.Dot(toCenter, _axisU);
            if (Mathf.Abs(alongU) > halfSpan + rU)
                continue;

            float alongV = Vector3.Dot(toCenter, _axisV);
            if (Mathf.Abs(alongV) > halfSpan + rV)
                continue;

            Vector3 hitBase = prevPos + _travelDirection * Mathf.Clamp(alongTravel, 0f, step);
            int planeCount = 0;

            // Collect all U-lines intersecting the building (normal = _axisV)
            for (int l = 0; l < LinesPerAxis; l++)
            {
                float offsetV = NormalizedOffsets[l] * _currentSize;
                if (Mathf.Abs(alongV - offsetV) <= rV * 0.92f)
                {
                    _hitCutPoints[planeCount] = hitBase + _axisV * offsetV;
                    _hitCutNormals[planeCount] = _axisV;
                    planeCount++;
                }
            }

            // Collect all V-lines intersecting the building (normal = _axisU)
            for (int l = 0; l < LinesPerAxis; l++)
            {
                float offsetU = NormalizedOffsets[l] * _currentSize;
                if (Mathf.Abs(alongU - offsetU) <= rU * 0.92f)
                {
                    _hitCutPoints[planeCount] = hitBase + _axisU * offsetU;
                    _hitCutNormals[planeCount] = _axisU;
                    planeCount++;
                }
            }

            if (planeCount > 0)
                bldg.TryApplyDismantleMultiSlice(_gridSlashId, _hitCutPoints, _hitCutNormals, planeCount);
        }
    }

    private void UpdateLineEndpoints()
    {
        Vector3 center = transform.position;
        float halfVisualSpan = _currentSize * VisualOverhangFactor;
        Vector3 halfU = _axisU * halfVisualSpan;
        Vector3 halfV = _axisV * halfVisualSpan;

        for (int i = 0; i < LinesPerAxis; i++)
        {
            float offset = NormalizedOffsets[i] * _currentSize;

            Vector3 uLineCenter = center + _axisV * offset;
            _uLines[i].SetPosition(0, uLineCenter - halfU);
            _uLines[i].SetPosition(1, uLineCenter + halfU);

            Vector3 vLineCenter = center + _axisU * offset;
            _vLines[i].SetPosition(0, vLineCenter - halfV);
            _vLines[i].SetPosition(1, vLineCenter + halfV);
        }
    }
}
