using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR.Haptics;

/// <summary>
/// Laser pointers for runtime VR menus. Active only while a <see cref="VrUiSurface"/> is visible.
///  - Either Touch controller: aim and pull the trigger to click / drag; thumbstick left/right steps sliders.
///  - Editor / desktop: the mouse works too (left click), so menus can be tested without a headset.
/// Uses Time.unscaledDeltaTime so it keeps working while the game is paused.
/// </summary>
[DefaultExecutionOrder(100)]
public class VrUiPointer : MonoBehaviour
{
    [Header("References (auto-found if empty)")]
    public Transform xrCamera;

    [Header("Tuning (real-world meters, auto-scaled)")]
    public float maxRayMeters = 8f;
    public float laserWidthMeters = 0.004f;
    public float triggerPressThreshold = 0.55f;
    public float triggerReleaseThreshold = 0.35f;
    public float stickNudgeThreshold = 0.6f;
    public bool enableMouse = true;

    private class Source
    {
        public string Name;
        public bool IsMouse;
        public InputAction PointerPos, PointerRot, DevicePos, DeviceRot, Trigger, Stick;
        public LineRenderer Line;
        public Material LineMat;
        public VrUiWidget Hovered;
        public VrUiWidget Pressed;
        public bool Held;
        public float NudgeTimer;
        public bool NudgeRepeating;
    }

    private Source _left, _right, _mouse;
    private float _worldScale = 1f;
    private bool _wasActive;

    private void Awake()
    {
        _left = CreateHandSource("LeftHand");
        _right = CreateHandSource("RightHand");
        _mouse = new Source { Name = "Mouse", IsMouse = true };
    }

    private Source CreateHandSource(string hand)
    {
        var s = new Source
        {
            Name = hand,
            PointerPos = new InputAction(hand + "_UiPointerPos", InputActionType.Value, $"<XRController>{{{hand}}}/pointerPosition", expectedControlType: "Vector3"),
            PointerRot = new InputAction(hand + "_UiPointerRot", InputActionType.Value, $"<XRController>{{{hand}}}/pointerRotation", expectedControlType: "Quaternion"),
            DevicePos = new InputAction(hand + "_UiDevicePos", InputActionType.Value, $"<XRController>{{{hand}}}/devicePosition", expectedControlType: "Vector3"),
            DeviceRot = new InputAction(hand + "_UiDeviceRot", InputActionType.Value, $"<XRController>{{{hand}}}/deviceRotation", expectedControlType: "Quaternion"),
            Trigger = new InputAction(hand + "_UiTrigger", InputActionType.Value, $"<XRController>{{{hand}}}/trigger"),
            Stick = new InputAction(hand + "_UiStick", InputActionType.Value, $"<XRController>{{{hand}}}/thumbstick")
        };
        s.Line = CreateLine(hand);
        s.LineMat = s.Line.sharedMaterial;
        return s;
    }

    private LineRenderer CreateLine(string hand)
    {
        var go = new GameObject($"UiLaser_{hand}");
        go.transform.SetParent(transform, false);
        LineRenderer lr = go.AddComponent<LineRenderer>();
        lr.positionCount = 2;
        lr.useWorldSpace = true;
        lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        lr.receiveShadows = false;
        lr.numCapVertices = 4;

        Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
        if (shader == null) shader = Shader.Find("Sprites/Default");
        var mat = new Material(shader) { name = "M_UiLaser_Runtime" };
        lr.sharedMaterial = mat;
        lr.enabled = false;
        return lr;
    }

    private void OnEnable()
    {
        foreach (Source s in new[] { _left, _right })
        {
            s.PointerPos.Enable(); s.PointerRot.Enable(); s.DevicePos.Enable(); s.DeviceRot.Enable();
            s.Trigger.Enable(); s.Stick.Enable();
        }
    }

    private void OnDisable()
    {
        foreach (Source s in new[] { _left, _right })
        {
            s.PointerPos.Disable(); s.PointerRot.Disable(); s.DevicePos.Disable(); s.DeviceRot.Disable();
            s.Trigger.Disable(); s.Stick.Disable();
            s.Line.enabled = false;
        }
        ReleaseAll();
    }

    private void OnDestroy()
    {
        foreach (Source s in new[] { _left, _right })
        {
            s.PointerPos.Dispose(); s.PointerRot.Dispose(); s.DevicePos.Dispose(); s.DeviceRot.Dispose();
            s.Trigger.Dispose(); s.Stick.Dispose();
            if (s.LineMat != null) Destroy(s.LineMat);
        }
    }

    private void ResolveCamera()
    {
        if (xrCamera == null)
        {
            var origin = FindAnyObjectByType<Unity.XR.CoreUtils.XROrigin>();
            if (origin != null && origin.Camera != null)
                xrCamera = origin.Camera.transform;
            else if (Camera.main != null)
                xrCamera = Camera.main.transform;
        }

        if (xrCamera != null && xrCamera.parent != null)
            _worldScale = Mathf.Max(0.0001f, Mathf.Abs(xrCamera.parent.lossyScale.x));
    }

    private void Update()
    {
        bool active = VrUiSurface.Active.Count > 0;
        if (!active)
        {
            if (_wasActive)
            {
                _left.Line.enabled = false;
                _right.Line.enabled = false;
                ReleaseAll();
            }
            _wasActive = false;
            return;
        }

        _wasActive = true;
        ResolveCamera();

        ProcessHand(_left);
        ProcessHand(_right);
        if (enableMouse)
            ProcessMouse();
    }

    private void ProcessHand(Source s)
    {
        Transform space = xrCamera != null ? xrCamera.parent : null;
        bool hasPointer = s.PointerPos.controls.Count > 0 && s.PointerRot.controls.Count > 0;
        bool hasDevice = s.DevicePos.controls.Count > 0 && s.DeviceRot.controls.Count > 0;

        if (space == null || (!hasPointer && !hasDevice))
        {
            s.Line.enabled = false;
            SetHovered(s, null);
            return;
        }

        Vector3 localPos = hasPointer ? s.PointerPos.ReadValue<Vector3>() : s.DevicePos.ReadValue<Vector3>();
        Quaternion localRot = hasPointer ? s.PointerRot.ReadValue<Quaternion>() : s.DeviceRot.ReadValue<Quaternion>();
        bool zeroRot = localRot.x == 0f && localRot.y == 0f && localRot.z == 0f && localRot.w == 0f;
        if (localPos.sqrMagnitude < 1e-8f || zeroRot)
        {
            // Not tracked yet.
            s.Line.enabled = false;
            SetHovered(s, null);
            return;
        }

        Ray ray = new Ray(space.TransformPoint(localPos), space.rotation * localRot * Vector3.forward);
        float trigger = s.Trigger.ReadValue<float>();
        bool down = s.Held ? trigger > triggerReleaseThreshold : trigger > triggerPressThreshold;
        Vector2 stick = s.Stick.controls.Count > 0 ? s.Stick.ReadValue<Vector2>() : Vector2.zero;

        InputDevice device = s.Trigger.controls.Count > 0 ? s.Trigger.controls[0].device : null;
        Process(s, ray, down, stick.x, device);
    }

    private void ProcessMouse()
    {
        Mouse mouse = Mouse.current;
        Camera cam = xrCamera != null ? xrCamera.GetComponent<Camera>() : Camera.main;
        if (mouse == null || cam == null)
            return;

        Vector2 mp = mouse.position.ReadValue();
        if (mp.x < 0 || mp.y < 0 || mp.x > Screen.width || mp.y > Screen.height)
        {
            SetHovered(_mouse, null);
            return;
        }

        Ray ray = cam.ScreenPointToRay(mp);
        float scroll = mouse.scroll.ReadValue().y;
        Process(_mouse, ray, mouse.leftButton.isPressed, Mathf.Clamp(scroll, -1f, 1f), null);
    }

    private void Process(Source s, Ray ray, bool triggerDown, float stickX, InputDevice hapticDevice)
    {
        float maxDist = maxRayMeters * _worldScale;
        float surfaceDist = maxDist;
        bool hitSurface = false;

        foreach (VrUiSurface surf in VrUiSurface.Active)
        {
            if (surf == null) continue;
            if (VrUiRaycast.TryHitRect(surf.Rect, ray, out float d, out _) && d < surfaceDist)
            {
                surfaceDist = d;
                hitSurface = true;
            }
        }

        // Find the most specific widget (smallest area) on/near the nearest surface.
        VrUiWidget target = null;
        float bestArea = float.MaxValue;
        float tolerance = 0.02f * _worldScale;
        if (hitSurface)
        {
            foreach (VrUiWidget w in VrUiWidget.Active)
            {
                if (w == null || !w.interactable || !w.isActiveAndEnabled) continue;
                if (!VrUiRaycast.TryHitRect(w.Rect, ray, out float d, out _)) continue;
                if (d > surfaceDist + tolerance) continue;
                Rect r = w.Rect.rect;
                float area = r.width * r.height;
                if (area < bestArea)
                {
                    bestArea = area;
                    target = w;
                }
            }
        }

        if (target != s.Hovered && target != null && !s.IsMouse)
            Pulse(hapticDevice, 0.15f, 0.02f);
        SetHovered(s, target);

        // Press / drag / release
        if (triggerDown && !s.Held)
        {
            s.Held = true;
            s.Pressed = target;
            if (target != null && VrUiRaycast.TryPlanePoint(target.Rect, ray, out _, out Vector3 p))
                target.PointerDown(p);
        }
        else if (triggerDown && s.Held)
        {
            if (s.Pressed != null && VrUiRaycast.TryPlanePoint(s.Pressed.Rect, ray, out _, out Vector3 p))
                s.Pressed.PointerDrag(p);
        }
        else if (!triggerDown && s.Held)
        {
            s.Held = false;
            if (s.Pressed != null)
            {
                bool inside = s.Pressed == target;
                s.Pressed.PointerUp(inside);
                if (inside && !s.IsMouse)
                    Pulse(hapticDevice, 0.45f, 0.05f);
            }
            s.Pressed = null;
        }

        // Thumbstick (or mouse wheel) stepping for sliders
        if (s.Hovered != null && Mathf.Abs(stickX) >= (s.IsMouse ? 0.01f : stickNudgeThreshold))
        {
            s.NudgeTimer -= Time.unscaledDeltaTime;
            if (s.NudgeTimer <= 0f || s.IsMouse)
            {
                s.Hovered.Nudge(stickX > 0f ? 1 : -1);
                if (!s.IsMouse) Pulse(hapticDevice, 0.1f, 0.015f);
                s.NudgeTimer = s.NudgeRepeating ? 0.12f : 0.4f;
                s.NudgeRepeating = true;
            }
        }
        else
        {
            s.NudgeTimer = 0f;
            s.NudgeRepeating = false;
        }

        // Laser visual
        if (s.Line != null)
        {
            float len = hitSurface ? surfaceDist : maxDist * 0.35f;
            s.Line.enabled = true;
            s.Line.SetPosition(0, ray.origin);
            s.Line.SetPosition(1, ray.GetPoint(len));
            float w = laserWidthMeters * _worldScale;
            s.Line.startWidth = w;
            s.Line.endWidth = w * 0.5f;

            Color c = s.Hovered != null ? UiTheme.Current.Accent : new Color(1f, 1f, 1f, 0.8f);
            if (s.LineMat != null)
            {
                if (s.LineMat.HasProperty("_BaseColor")) s.LineMat.SetColor("_BaseColor", c);
                if (s.LineMat.HasProperty("_Color")) s.LineMat.SetColor("_Color", c);
            }
            s.Line.startColor = c;
            s.Line.endColor = c;
        }
    }

    private static void SetHovered(Source s, VrUiWidget target)
    {
        if (s.Hovered == target)
            return;
        if (s.Hovered != null)
            s.Hovered.PointerExit();
        s.Hovered = target;
        if (target != null)
            target.PointerEnter();
    }

    private void ReleaseAll()
    {
        foreach (Source s in new[] { _left, _right, _mouse })
        {
            if (s == null) continue;
            if (s.Pressed != null) s.Pressed.PointerUp(false);
            s.Pressed = null;
            s.Held = false;
            SetHovered(s, null);
        }
    }

    private static void Pulse(InputDevice device, float amplitude, float duration)
    {
        if (device == null) return;
        var cmd = SendHapticImpulseCommand.Create(0, amplitude, duration);
        device.ExecuteCommand(ref cmd);
    }
}
