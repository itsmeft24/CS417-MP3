using UnityEngine;

/// <summary>
/// Tiny green cube projectile fired forward by Ko-Guy.
/// Flies straight forward and despawns upon making contact with Sukuna (or after max lifetime).
/// </summary>
public class KoGuyProjectile : MonoBehaviour
{
    private Vector3 _velocity;
    private Transform _sukunaTarget;
    private float _hitRadius;
    private float _lifetime;
    private float _elapsed;

    public void Initialize(Vector3 direction, float speed, Transform sukunaTarget, float hitRadius, float maxLifetime = 6f)
    {
        _velocity = direction.normalized * speed;
        _sukunaTarget = sukunaTarget;
        _hitRadius = hitRadius;
        _lifetime = maxLifetime;
        _elapsed = 0f;
    }

    private void Update()
    {
        float dt = Time.deltaTime;
        _elapsed += dt;
        if (_elapsed >= _lifetime)
        {
            Destroy(gameObject);
            return;
        }

        transform.position += _velocity * dt;

        // Check contact with Sukuna (or XR Main Camera)
        if (_sukunaTarget != null)
        {
            Vector3 targetPos = _sukunaTarget.position;
            if ((transform.position - targetPos).sqrMagnitude <= _hitRadius * _hitRadius)
            {
                Destroy(gameObject);
                return;
            }
        }

        if (Camera.main != null)
        {
            if ((transform.position - Camera.main.transform.position).sqrMagnitude <= _hitRadius * _hitRadius)
            {
                Destroy(gameObject);
                return;
            }
        }
    }

    private void OnTriggerEnter(Collider other)
    {
        if (other == null) return;
        if (other.transform.root.name.IndexOf("Sukuna", System.StringComparison.OrdinalIgnoreCase) >= 0)
            Destroy(gameObject);
    }
}
