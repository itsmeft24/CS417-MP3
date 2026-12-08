using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR;

/// <summary>
/// Applies <see cref="GameSettings.HeightOffsetMeters"/> to the XR Origin's Camera Offset so the player's in-game
/// eye level (and Sukuna's body, which hangs from the camera) can be raised or lowered - e.g. for seated play
/// or to match the character's height. Runs early in Update so the body driver sees the new camera position.
/// </summary>
[DefaultExecutionOrder(-50)]
public class CharacterHeightAdjuster : MonoBehaviour
{
    [Tooltip("XR Origin's Camera Offset (auto-found if empty).")]
    public Transform cameraOffset;
    [Tooltip("How quickly the eye level glides to a new height (1/sec). Smooth changes are more comfortable in VR.")]
    public float smoothSpeed = 10f;

    private XROrigin _origin;
    private float _appliedOffset;
    private bool _initialized;

    public static CharacterHeightAdjuster Instance { get; private set; }

    /// <summary>XR Origin scale (Shibuya is built at 100x: 1 m = 100 units).</summary>
    public float WorldScale => _origin != null ? Mathf.Max(0.0001f, Mathf.Abs(_origin.transform.lossyScale.y)) : 1f;

    private void Awake()
    {
        Instance = this;
        Resolve();
    }

    private void OnDestroy()
    {
        if (Instance == this) Instance = null;
    }

    private void Resolve()
    {
        if (_origin == null)
            _origin = FindAnyObjectByType<XROrigin>();

        if (cameraOffset == null)
        {
            if (_origin != null && _origin.CameraFloorOffsetObject != null)
                cameraOffset = _origin.CameraFloorOffsetObject.transform;
            else if (Camera.main != null)
                cameraOffset = Camera.main.transform.parent;
        }
    }

    private float BaseHeight()
    {
        if (_origin != null && _origin.CurrentTrackingOriginMode == TrackingOriginModeFlags.Device)
            return _origin.CameraYOffset;
        return 0f;
    }

    private void Update()
    {
        if (cameraOffset == null)
        {
            Resolve();
            if (cameraOffset == null) return;
        }

        float target = GameSettings.HeightOffsetMeters;
        if (!_initialized)
        {
            _appliedOffset = target;
            _initialized = true;
        }
        else
        {
            float k = 1f - Mathf.Exp(-smoothSpeed * Time.unscaledDeltaTime);
            _appliedOffset = Mathf.Abs(_appliedOffset - target) < 0.0005f ? target : Mathf.Lerp(_appliedOffset, target, k);
        }

        // Camera Offset's localPosition is in tracking meters (its parent XR Origin carries the 100x scale).
        Vector3 lp = cameraOffset.localPosition;
        lp.y = BaseHeight() + _appliedOffset;
        cameraOffset.localPosition = lp;
    }

    /// <summary>Headset height above the floor as tracked (meters), without the offset. -1 if unknown.</summary>
    public float TrackedHeadHeightMeters
    {
        get
        {
            Camera cam = _origin != null ? _origin.Camera : Camera.main;
            if (cam == null) return -1f;
            return cam.transform.localPosition.y;
        }
    }

    /// <summary>Current in-game eye height (meters above the XR Origin floor), including the offset.</summary>
    public float EyeHeightMeters
    {
        get
        {
            Camera cam = _origin != null ? _origin.Camera : Camera.main;
            if (cam == null) return -1f;
            float originY = _origin != null ? _origin.transform.position.y : 0f;
            return (cam.transform.position.y - originY) / WorldScale;
        }
    }

    /// <summary>
    /// The active character's eye height in meters, read from the player's body driver (falls back to 1.66 m).
    /// </summary>
    public float CharacterEyeHeightMeters
    {
        get
        {
            var driver = FindAnyObjectByType<PlayerBodyTrackingDriver>();
            if (driver != null)
            {
                float eye = -driver.headToRootOffset.y / WorldScale;
                if (eye > 0.5f && eye < 3f) return eye;
            }
            return 1.66f;
        }
    }

    /// <summary>Offset that would put the player's eyes exactly at the character's eye level.</summary>
    public bool TryGetMatchCharacterOffset(out float offset)
    {
        offset = 0f;
        float tracked = TrackedHeadHeightMeters;
        if (tracked < 0.3f) return false; // headset not tracked yet
        offset = Mathf.Clamp(CharacterEyeHeightMeters - tracked, GameSettings.MinHeightOffsetMeters, GameSettings.MaxHeightOffsetMeters);
        return true;
    }
}
