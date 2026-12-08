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
    private LineRenderer _lineRenderer;
    private Vector3 _travelDirection;
    private Vector3 _slashAxis;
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
        transform.position = startPosition;
        _travelDirection = travelDirection.normalized;
        // Ensure slashAxis is orthogonal to travelDirection
        Vector3 orthoAxis = slashAxis - Vector3.Dot(slashAxis, _travelDirection) * _travelDirection;
        _slashAxis = orthoAxis.sqrMagnitude > 0.0001f ? orthoAxis.normalized : Vector3.Cross(_travelDirection, Vector3.up).normalized;

        // Orient transform so future child particle systems align with travel (+Z) and slash axis (+X)
        Vector3 upAxis = Vector3.Cross(_travelDirection, _slashAxis).normalized;
        if (upAxis.sqrMagnitude > 0.0001f)
            transform.rotation = Quaternion.LookRotation(_travelDirection, upAxis);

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

        transform.position += _travelDirection * step;
        _distanceTraveled += step;
        _currentLength += _lengthGrowthPerSecond * dt;

        UpdateLineEndpoints();

        if (_distanceTraveled >= _maxDistance)
            Destroy(gameObject);
    }

    private void UpdateLineEndpoints()
    {
        Vector3 halfSpan = _slashAxis * (_currentLength * 0.5f);
        Vector3 center = transform.position;
        _lineRenderer.SetPosition(0, center - halfSpan);
        _lineRenderer.SetPosition(1, center + halfSpan);
    }
}
