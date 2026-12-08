using UnityEngine;

/// <summary>
/// Simulates a massive, heavy sliced building section (e.g. top half of Shibuya 109):
///  1. Brief tension pause as the cut seam slowly opens under sheer weight.
///  2. Heavy, deliberate shearing slide & slow low-RPM topple under gravity.
///  3. Heavy thud impact on the ground (no bouncy cartoon pop) — settles and stays permanently.
/// </summary>
public class HeavySlicedChunk : MonoBehaviour
{
    private Vector3 _slideDir;
    private Vector3 _velocity;
    private Vector3 _tiltAxis;
    private float _angularSpeedDeg;
    private float _targetAngularSpeedDeg;
    private float _gravity;
    private float _groundY;
    private float _worldScale;
    private float _tensionTimer;
    private float _elapsed;
    private bool _launched;
    private bool _landed;
    private MeshRenderer _mr;

    public bool HasLanded => _landed;

    public void InitializeHeavyFall(
        Vector3 cutNormal,
        float groundY,
        float worldScale,
        float tensionPauseSeconds = 0.22f)
    {
        _mr = GetComponent<MeshRenderer>();
        _groundY = groundY;
        _worldScale = Mathf.Max(1f, worldScale);
        // Slightly slower-feeling massive gravity perception (0.78g feels colossal at skyscraper scale!)
        _gravity = 7.8f * _worldScale;
        _tensionTimer = tensionPauseSeconds;
        _elapsed = 0f;
        _landed = false;

        // Compute natural downward-sloping slide direction along the cut plane
        Vector3 n = cutNormal.normalized;
        if (n.y < 0f) n = -n;
        Vector3 downSlope = Vector3.ProjectOnPlane(Vector3.down, n);
        if (downSlope.sqrMagnitude < 0.04f)
        {
            // Horizontal cut: pick a subtle random outward shear direction
            Vector2 r = Random.insideUnitCircle.normalized;
            downSlope = new Vector3(r.x, 0f, r.y);
        }
        _slideDir = downSlope.normalized;

        // Heavy low-RPM topple axis perpendicular to slide direction
        _tiltAxis = Vector3.Cross(Vector3.up, _slideDir);
        if (_tiltAxis.sqrMagnitude < 0.001f)
            _tiltAxis = Vector3.right;
        _tiltAxis.Normalize();

        // Start almost stationary (massive inertia!), then slowly build to a heavy ~16 deg/s tilt
        _velocity = _slideDir * (0.45f * _worldScale);
        _angularSpeedDeg = 0f;
        _targetAngularSpeedDeg = Random.Range(12f, 22f);
        _launched = true;
    }

    private void Update()
    {
        if (!_launched || _landed)
            return;

        float dt = Time.deltaTime;
        _elapsed += dt;

        // Phase 1: Brief anime tension pause — hairline creep along the cut plane
        if (_tensionTimer > 0f)
        {
            _tensionTimer -= dt;
            transform.position += _slideDir * (0.18f * _worldScale * dt);
            return;
        }

        // Phase 2: Heavy accelerating shear & fall with slow weighty topple
        _velocity.y -= _gravity * dt;
        // Slight horizontal air/friction drag so it drops heavily rather than flying far
        _velocity.x *= (1f - 0.15f * dt);
        _velocity.z *= (1f - 0.15f * dt);

        transform.position += _velocity * dt;

        _angularSpeedDeg = Mathf.MoveTowards(_angularSpeedDeg, _targetAngularSpeedDeg, 18f * dt);
        if (_mr != null)
            transform.RotateAround(_mr.bounds.center, _tiltAxis, _angularSpeedDeg * dt);
        else
            transform.Rotate(_tiltAxis, _angularSpeedDeg * dt, Space.World);

        // Phase 3: Check world-space lowest point against ground plane
        float lowestY = _mr != null ? _mr.bounds.min.y : transform.position.y;
        if (lowestY <= _groundY)
        {
            // Snap cleanly onto the ground with ZERO bouncy pop — massive heavy settle
            float penetration = _groundY - lowestY;
            transform.position += Vector3.up * penetration;
            _velocity = Vector3.zero;
            _angularSpeedDeg = 0f;
            _landed = true;

            // Refresh BoxCollider so the fallen building chunk remains a solid obstacle permanently
            BoxCollider col = GetComponent<BoxCollider>();
            MeshFilter mf = GetComponent<MeshFilter>();
            if (col != null && mf != null && mf.sharedMesh != null)
            {
                col.center = mf.sharedMesh.bounds.center;
                col.size = mf.sharedMesh.bounds.size;
            }
        }
    }
}
