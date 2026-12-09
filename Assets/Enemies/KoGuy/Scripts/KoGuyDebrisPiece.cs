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
    private float _despawnDelayAfterLand;
    private bool _launched;
    private bool _landed;
    private float _landedTimer;
    private float _totalTimer;
    private MeshRenderer _mr;

    public void PrepareForExplosion(float groundY, float worldScale, float despawnDelayAfterLand = 1.0f)
    {
        _groundY = groundY;
        _gravity = 9.81f * worldScale;
        _despawnDelayAfterLand = despawnDelayAfterLand;
        _mr = GetComponent<MeshRenderer>();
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

            // Rotate around the chunk's actual visual center (baked skinned meshes have their pivot at the feet)
            Vector3 rotAxis = _angularVelocityDeg.sqrMagnitude > 0.001f ? _angularVelocityDeg.normalized : Vector3.right;
            float rotAngle = _angularVelocityDeg.magnitude * dt;
            if (_mr != null)
                transform.RotateAround(_mr.bounds.center, rotAxis, rotAngle);
            else
                transform.Rotate(_angularVelocityDeg * dt, Space.World);

            float lowestY = _mr != null ? _mr.bounds.min.y : transform.position.y;
            if (lowestY <= _groundY)
            {
                transform.position += Vector3.up * (_groundY - lowestY);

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
