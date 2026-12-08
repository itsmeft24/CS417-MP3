using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Smooth left-controller analog stick locomotion for XR Origin (Sukuna) with horizontal wall-sliding
/// collision detection against buildings, lamp posts, and street props.
/// Auto-scales to Shibuya's 100x world scale.
/// </summary>
[DisallowMultipleComponent]
public class SukunaLocomotion : MonoBehaviour
{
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

    private void Awake()
    {
        if (xrOriginTransform == null)
        {
            XROrigin origin = FindAnyObjectByType<XROrigin>();
            if (origin != null)
                xrOriginTransform = origin.transform;
        }

        var bodyDriver = GetComponent<SukunaBodyTrackingDriver>();
        if (xrCamera == null && bodyDriver != null && bodyDriver.xrCamera != null)
            xrCamera = bodyDriver.xrCamera;
        if (xrCamera == null && Camera.main != null)
            xrCamera = Camera.main.transform;

        if (xrOriginTransform != null)
            _worldScale = Mathf.Max(1f, Mathf.Abs(xrOriginTransform.lossyScale.x));

        _leftStickAction = new InputAction("LeftMoveStick", InputActionType.Value, "<XRController>{LeftHand}/thumbstick");
    }

    private void OnEnable()
    {
        _leftStickAction?.Enable();
    }

    private void OnDisable()
    {
        _leftStickAction?.Disable();
    }

    private void OnDestroy()
    {
        _leftStickAction?.Dispose();
    }

    private void Update()
    {
        if (xrOriginTransform == null || xrCamera == null || _leftStickAction == null)
            return;

        Vector2 stick = _leftStickAction.ReadValue<Vector2>();
        if (stick.magnitude < stickDeadzone)
            return;

        // Remap beyond deadzone for smooth low-speed control
        float mag = Mathf.InverseLerp(stickDeadzone, 1f, Mathf.Clamp01(stick.magnitude));
        Vector2 input = stick.normalized * mag;

        // Gimbal-lock-free horizontal camera basis
        Vector3 flatRight = new Vector3(xrCamera.right.x, 0f, xrCamera.right.z);
        if (flatRight.sqrMagnitude < 0.0001f)
            return;
        flatRight.Normalize();
        Vector3 flatForward = Vector3.Cross(flatRight, Vector3.up).normalized;

        Vector3 desiredDir = flatForward * input.y + flatRight * input.x;
        float stepDist = moveSpeedMetersPerSec * _worldScale * Time.deltaTime;
        Vector3 delta = desiredDir * stepDist;

        Vector3 resolvedDelta = ResolveHorizontalCollision(delta);
        xrOriginTransform.position += resolvedDelta;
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
                // Slide smoothly along the wall normal on XZ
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
