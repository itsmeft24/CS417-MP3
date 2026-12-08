using UnityEngine;

/// <summary>
/// Controls a sliced debris chunk of Ko-Guy after being cut by Dismantle.
/// Explodes outward, falls under scene-scaled gravity, lands cleanly on the ground plane,
/// and despawns 1 second after landing.
/// </summary>
public class KoGuyDebrisPiece : MonoBehaviour
{
    private Vector3 _velocity;
    private Vector3 _angularVelocityDeg;
    private float _gravity;
    private float _groundY;
    private float _halfExtentY;
    private float _despawnDelayAfterLand;
    private bool _launched;
    private bool _landed;
    private float _landedTimer;
    private float _totalTimer;

    public void PrepareForExplosion(float groundY, float worldScale, float despawnDelayAfterLand = 1.0f)
    {
        _groundY = groundY;
        _gravity = 9.81f * worldScale;
        _despawnDelayAfterLand = despawnDelayAfterLand;

        MeshRenderer mr = GetComponent<MeshRenderer>();
        _halfExtentY = mr != null ? Mathf.Max(5f, mr.bounds.extents.y * 0.65f) : (0.25f * worldScale);
    }

    public void Launch(Vector3 initialVelocity, Vector3 angularVelocityDeg)
    {
        _velocity = initialVelocity;
        _angularVelocityDeg = angularVelocityDeg;
        _launched = true;
    }

    private void Update()
    {
        if (!_launched)
            return;

        float dt = Time.deltaTime;
        _totalTimer += dt;

        // Safety cap so debris never lingers forever
        if (_totalTimer > 5f)
        {
            Destroy(gameObject);
            return;
        }

        if (!_landed)
        {
            _velocity.y -= _gravity * dt;
            transform.position += _velocity * dt;
            transform.Rotate(_angularVelocityDeg * dt, Space.World);

            float floorLimit = _groundY + _halfExtentY;
            if (transform.position.y <= floorLimit)
            {
                Vector3 pos = transform.position;
                pos.y = floorLimit;
                transform.position = pos;

                // Small bounce if hitting fast, otherwise settle on ground
                if (Mathf.Abs(_velocity.y) > _gravity * 0.18f)
                {
                    _velocity.y = -_velocity.y * 0.25f;
                    _velocity.x *= 0.55f;
                    _velocity.z *= 0.55f;
                    _angularVelocityDeg *= 0.45f;
                }
                else
                {
                    _velocity = Vector3.zero;
                    _angularVelocityDeg = Vector3.zero;
                    _landed = true;
                    _landedTimer = 0f;
                }
            }
        }
        else
        {
            _landedTimer += dt;
            if (_landedTimer >= _despawnDelayAfterLand)
                Destroy(gameObject);
        }
    }
}
