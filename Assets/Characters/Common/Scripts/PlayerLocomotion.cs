using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Shared left-controller analog stick locomotion for any playable XR character (Sukuna, Satoru, etc.)
/// with horizontal wall-sliding collision detection against buildings, lamp posts, and street props.
/// </summary>
[DisallowMultipleComponent]
public class PlayerLocomotion : MonoBehaviour
{
    public static PlayerLocomotion Active { get; private set; }

    [Header("References")]
    public Transform xrOriginTransform;
    public Transform xrCamera;

    [Header("Movement Tuning (Real-World Meters, Auto-Scaled)")]
    public float moveSpeedMetersPerSec = 6.5f;
    [Range(0.05f, 0.4f)] public float stickDeadzone = 0.15f;
    public float playerCollisionRadiusMeters = 0.42f;
    public float collisionCheckHeightMeters = 1.0f;
    public LayerMask collisionLayers = ~0;

    private InputAction _leftStickAction;
    private float _worldScale = 100f;

    // External Limitless force state (remote opponent's Blue attraction / Red repulsion)
    private Vector3 _externalVelocity;
    private bool _receivedExternalForce;

    public Vector3 WorldCenter => xrCamera != null
        ? xrCamera.position - Vector3.up * (0.45f * _worldScale)
        : transform.position + Vector3.up * (1.0f * _worldScale);
    public float WorldHitRadius => 0.55f * _worldScale;

    protected virtual void Awake()
    {
        if (xrOriginTransform == null)
        {
            XROrigin origin = FindAnyObjectByType<XROrigin>();
            if (origin != null)
                xrOriginTransform = origin.transform;
        }

        var bodyDriver = GetComponent<PlayerBodyTrackingDriver>();
        if (xrCamera == null && bodyDriver != null && bodyDriver.xrCamera != null)
            xrCamera = bodyDriver.xrCamera;
        if (xrCamera == null && Camera.main != null)
            xrCamera = Camera.main.transform;

        if (xrOriginTransform != null)
            _worldScale = Mathf.Max(1f, Mathf.Abs(xrOriginTransform.lossyScale.x));

        _leftStickAction = new InputAction("LeftMoveStick", InputActionType.Value, "<XRController>{LeftHand}/thumbstick");
    }

    protected virtual void OnEnable()
    {
        Active = this;
        _leftStickAction?.Enable();
    }

    protected virtual void OnDisable()
    {
        _leftStickAction?.Disable();
        if (Active == this) Active = null;
    }

    protected virtual void OnDestroy()
    {
        _leftStickAction?.Dispose();
        if (Active == this) Active = null;
    }

    /// <summary>Pulls the local player horizontally toward an opponent's Limitless Blue outer shell.</summary>
    public void PullTowardOrbShell(Vector3 orbCenter, float shellRadius, float pullAccel, float dampRate, float dt)
    {
        if (xrOriginTransform == null || dt <= 0.00001f)
            return;

        _receivedExternalForce = true;
        Vector3 offset = WorldCenter - orbCenter;
        offset.y = 0f; // Keep XR floor height comfortable in VR
        float dist = offset.magnitude;
        Vector3 radialDir = dist > 0.001f ? (offset / dist) : Vector3.forward;

        float radialError = dist - shellRadius;
        float radialFactor = Mathf.Clamp(radialError / Mathf.Max(0.3f * _worldScale, shellRadius * 0.6f), -2.0f, 1.5f);
        Vector3 accel = -radialDir * (pullAccel * radialFactor);

        _externalVelocity += accel * dt;
        _externalVelocity.y = 0f;
        _externalVelocity *= Mathf.Exp(-dampRate * dt);
    }

    /// <summary>Pushes the local player horizontally away from an opponent's Limitless Red orb.</summary>
    public void ApplyExternalAcceleration(Vector3 accel, float dt)
    {
        if (xrOriginTransform == null || dt <= 0.00001f)
            return;

        _receivedExternalForce = true;
        accel.y = 0f; // Keep XR floor height comfortable in VR
        _externalVelocity += accel * dt;
    }

    protected virtual void Update()
    {
        if (xrOriginTransform == null || xrCamera == null || _leftStickAction == null)
            return;

        if (JJK.Networking.MultiplayerCombatEvents.IsMatchCountdownFrozen)
        {
            _externalVelocity = Vector3.zero;
            return;
        }

        float dt = Time.deltaTime;

        // Apply any external Limitless (Blue/Red) velocity with horizontal collision clamping
        if (_externalVelocity.sqrMagnitude > 0.0001f)
        {
            Vector3 extDelta = _externalVelocity * dt;
            extDelta.y = 0f;
            xrOriginTransform.position += ResolveHorizontalCollision(extDelta);

            if (!_receivedExternalForce)
                _externalVelocity *= Mathf.Exp(-5.5f * dt);
            if (_externalVelocity.sqrMagnitude < (0.05f * _worldScale) * (0.05f * _worldScale))
                _externalVelocity = Vector3.zero;
        }
        _receivedExternalForce = false;

        Vector2 stick = _leftStickAction.ReadValue<Vector2>();
        if (stick.magnitude < stickDeadzone)
            return;

        float mag = Mathf.InverseLerp(stickDeadzone, 1f, Mathf.Clamp01(stick.magnitude));
        Vector2 input = stick.normalized * mag;

        Vector3 flatRight = new Vector3(xrCamera.right.x, 0f, xrCamera.right.z);
        if (flatRight.sqrMagnitude < 0.0001f)
            return;
        flatRight.Normalize();
        Vector3 flatForward = Vector3.Cross(flatRight, Vector3.up).normalized;

        Vector3 desiredDir = flatForward * input.y + flatRight * input.x;
        float stepDist = moveSpeedMetersPerSec * _worldScale * Time.deltaTime;
        Vector3 delta = desiredDir * stepDist;

        xrOriginTransform.position += ResolveHorizontalCollision(delta);
    }

    private Vector3 ResolveHorizontalCollision(Vector3 delta)
    {
        float dist = delta.magnitude;
        if (dist < 0.0001f)
            return Vector3.zero;

        float radius = playerCollisionRadiusMeters * _worldScale;
        float skin = 0.06f * _worldScale;
        Vector3 checkOrigin = new Vector3(
            xrCamera.position.x,
            xrOriginTransform.position.y + collisionCheckHeightMeters * _worldScale,
            xrCamera.position.z
        );

        Vector3 dir = delta / dist;
        if (Physics.SphereCast(checkOrigin, radius, dir, out RaycastHit hit, dist + skin, collisionLayers, QueryTriggerInteraction.Ignore))
        {
            if (hit.collider != null && hit.collider.transform.root != transform.root)
            {
                Vector3 normal = hit.normal;
                normal.y = 0f;
                if (normal.sqrMagnitude > 0.0001f)
                {
                    normal.Normalize();
                    Vector3 slide = Vector3.ProjectOnPlane(delta, normal);
                    float slideDist = slide.magnitude;
                    if (slideDist > 0.0001f &&
                        !Physics.SphereCast(checkOrigin, radius, slide / slideDist, out _, slideDist + skin, collisionLayers, QueryTriggerInteraction.Ignore))
                    {
                        return slide;
                    }
                }
                return Vector3.zero;
            }
        }

        return delta;
    }
}
