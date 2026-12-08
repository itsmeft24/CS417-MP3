using UnityEngine;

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
        Material sharedSlashMaterial)
    {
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

        CheckKoGuyHits(prevPos, step);
        UpdateLineEndpoints();

        if (_distanceTraveled >= _maxDistance)
            Destroy(gameObject);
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
