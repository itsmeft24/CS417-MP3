using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Recognizes Sukuna hand gestures from OpenXR controller inputs + skeleton bone geometry:
///  - Malevolent Shrine (Domain Expansion mudra, both hands): Grip pressed, trigger untouched,
///    face buttons & stick untouched, and knuckles + index fingertips + thumbs touching inward.
///  - Fist (per hand): Face button + Trigger + Grip all pressed.
///  - Dismantle (per hand): Grip pressed + Trigger unpressed + Face button pressed; listens for
///    wrist flicks (Up / Down / Left / Right).
/// Displays live state on a World Space Canvas anchored/offset from Sukuna's elbow.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(50)]
public class SukunaGestureRecognizer : MonoBehaviour
{
    public enum HandGestureState
    {
        None,
        MalevolentShrine,
        Dismantle,
        Fist
    }

    public enum FlickDirection
    {
        None,
        Up,
        Down,
        Left,
        Right
    }

    [Header("References")]
    public SukunaBodyTrackingDriver bodyDriver;
    public Transform xrCamera;
    [Tooltip("Optional pre-built World Space Canvas. If left empty, one is automatically created at runtime.")]
    public Canvas gestureCanvas;
    public Text gestureText;

    [Header("World Space Elbow Canvas")]
    [Tooltip("Show or hide the debug gesture HUD attached to Sukuna's elbow (hidden by default).")]
    public bool showElbowHud = false;
    [Tooltip("Anchor HUD to Left Elbow (true) or Right Elbow (false).")]
    public bool anchorToLeftElbow = true;
    [Tooltip("Offset from Sukuna's elbow in real-world meters (auto-scaled to match Sukuna's world scale).")]
    public Vector3 elbowOffsetMeters = new Vector3(-0.18f, 0.14f, 0.08f);
    [Tooltip("Canvas physical width/height in meters.")]
    public float canvasScaleMeters = 0.0007f;

    [Header("Malevolent Shrine (Mudra) Thresholds")]
    [Tooltip("Max distance (meters) between left & right middle/ring knuckles to count as touching.")]
    public float knuckleTouchDistanceMeters = 0.13f;
    [Tooltip("Max distance (meters) between left & right index fingertips to count as touching.")]
    public float indexTipTouchDistanceMeters = 0.13f;
    [Tooltip("Max distance (meters) between left & right thumbs to count as touching.")]
    public float thumbTouchDistanceMeters = 0.13f;
    [Tooltip("Minimum inward-facing alignment (-1..1) between left & right hands (higher = stricter inward angle).")]
    [Range(-1f, 1f)] public float minInwardAlignment = -0.1f;

    [Header("Dismantle Wrist Flick Detection")]
    [Tooltip("Angular speed threshold (rad/s) of the wrist forward vector to trigger a flick.")]
    public float flickSpeedThreshold = 3.2f;
    [Tooltip("Minimum seconds between consecutive flick detections per hand.")]
    public float flickCooldown = 0.25f;
    [Tooltip("Seconds to display a detected flick direction before returning to None.")]
    public float flickDisplayDuration = 0.75f;

    [Header("Live Output (Read-Only)")]
    public HandGestureState leftHandState = HandGestureState.None;
    public FlickDirection leftFlickState = FlickDirection.None;
    public HandGestureState rightHandState = HandGestureState.None;
    public FlickDirection rightFlickState = FlickDirection.None;

    /// <summary>
    /// Fired on the exact frame a wrist flick is detected while a hand is in the Dismantle state.
    /// Parameters: (bool isLeftHand, FlickDirection direction).
    /// </summary>
    public event Action<bool, FlickDirection> OnDismantleFlick;

    // Cached Sukuna skeleton transforms
    private Transform _lElbow, _rElbow;
    private Transform _lHand, _rHand;
    private Transform _lMiddleKnuckle, _rMiddleKnuckle;
    private Transform _lIndexTip, _rIndexTip;
    private Transform _lThumbTip, _rThumbTip;
    private float _worldScale = 1f;

    // OpenXR input actions per hand
    private struct HandInputs
    {
        public InputAction Trigger;
        public InputAction TriggerTouch;
        public InputAction Grip;
        public InputAction GripPress;
        public InputAction FacePress;
        public InputAction FaceOrStickTouch;
        public InputAction StickClick;

        public void SetEnabled(bool enable)
        {
            InputAction[] arr = { Trigger, TriggerTouch, Grip, GripPress, FacePress, FaceOrStickTouch, StickClick };
            foreach (var a in arr)
            {
                if (a == null) continue;
                if (enable) a.Enable();
                else a.Disable();
            }
        }

        public void Dispose()
        {
            Trigger?.Dispose();
            TriggerTouch?.Dispose();
            Grip?.Dispose();
            GripPress?.Dispose();
            FacePress?.Dispose();
            FaceOrStickTouch?.Dispose();
            StickClick?.Dispose();
        }
    }

    private HandInputs _leftIn;
    private HandInputs _rightIn;

    // Flick tracking state per hand
    private struct FlickTracker
    {
        public Vector3 PrevForward;
        public bool HasPrev;
        public float CooldownTimer;
        public float DisplayTimer;
        public FlickDirection CurrentFlick;

        public void Reset()
        {
            HasPrev = false;
            CooldownTimer = 0f;
            DisplayTimer = 0f;
            CurrentFlick = FlickDirection.None;
        }
    }

    private FlickTracker _leftFlick;
    private FlickTracker _rightFlick;

    private void Awake()
    {
        if (bodyDriver == null)
            bodyDriver = GetComponent<SukunaBodyTrackingDriver>();

        if (xrCamera == null)
            xrCamera = bodyDriver != null && bodyDriver.xrCamera != null
                ? bodyDriver.xrCamera
                : (Camera.main != null ? Camera.main.transform : null);

        _leftIn = CreateHandInputs("LeftHand");
        _rightIn = CreateHandInputs("RightHand");

        ResolveSkeletonBones();
        EnsureWorldSpaceCanvas();
    }

    private void OnEnable()
    {
        _leftIn.SetEnabled(true);
        _rightIn.SetEnabled(true);
    }

    private void OnDisable()
    {
        _leftIn.SetEnabled(false);
        _rightIn.SetEnabled(false);
    }

    private void OnDestroy()
    {
        _leftIn.Dispose();
        _rightIn.Dispose();
    }

    private static HandInputs CreateHandInputs(string handTag)
    {
        var hi = new HandInputs
        {
            Trigger = new InputAction($"{handTag}_Trigger", InputActionType.Value, $"<XRController>{{{handTag}}}/trigger"),
            TriggerTouch = new InputAction($"{handTag}_TriggerTouch", InputActionType.Value, $"<XRController>{{{handTag}}}/triggerTouched"),
            Grip = new InputAction($"{handTag}_Grip", InputActionType.Value, $"<XRController>{{{handTag}}}/grip"),
            GripPress = new InputAction($"{handTag}_GripPress", InputActionType.Value, $"<XRController>{{{handTag}}}/gripPressed"),
            FacePress = new InputAction($"{handTag}_FacePress", InputActionType.Value),
            FaceOrStickTouch = new InputAction($"{handTag}_FaceStickTouch", InputActionType.Value),
            StickClick = new InputAction($"{handTag}_StickClick", InputActionType.Value, $"<XRController>{{{handTag}}}/thumbstickClicked")
        };

        hi.FacePress.AddBinding($"<XRController>{{{handTag}}}/primaryButton");
        hi.FacePress.AddBinding($"<XRController>{{{handTag}}}/secondaryButton");

        hi.FaceOrStickTouch.AddBinding($"<XRController>{{{handTag}}}/primaryTouched");
        hi.FaceOrStickTouch.AddBinding($"<XRController>{{{handTag}}}/secondaryTouched");
        hi.FaceOrStickTouch.AddBinding($"<XRController>{{{handTag}}}/thumbstickTouched");

        return hi;
    }

    private Transform FindBone(string exactName, string fallbackName = null)
    {
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (string.Equals(t.name, exactName, StringComparison.OrdinalIgnoreCase))
                return t;
        }
        if (!string.IsNullOrEmpty(fallbackName))
        {
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
            {
                if (string.Equals(t.name, fallbackName, StringComparison.OrdinalIgnoreCase))
                    return t;
            }
        }
        return null;
    }

    private void ResolveSkeletonBones()
    {
        _lElbow = FindBone("L_elbow");
        _rElbow = FindBone("R_elbow");
        _lHand = FindBone("L_hand");
        _rHand = FindBone("R_hand");

        _lMiddleKnuckle = FindBone("L_middlefinger_A", "L_hand");
        _rMiddleKnuckle = FindBone("R_middlefinger_A", "R_hand");

        _lIndexTip = FindBone("L_indexfinger_C_end", "L_indexfinger_C");
        _rIndexTip = FindBone("R_indexfinger_C_end", "R_indexfinger_C");

        _lThumbTip = FindBone("L_thumbfinger_C_end", "L_thumbfinger_C");
        _rThumbTip = FindBone("R_thumbfinger_C_end", "R_thumbfinger_C");

        // Auto-detect Sukuna's world scale (100x in Shibuya or 1x standard)
        Transform head = FindBone("head");
        if (head != null)
        {
            float headHeight = head.position.y - transform.position.y;
            if (headHeight > 20f)
                _worldScale = headHeight / 1.56f;
            else
                _worldScale = 1f;
        }
    }

    private void EnsureWorldSpaceCanvas()
    {
        if (gestureCanvas != null && gestureText != null)
            return;

        GameObject canvasGo = new GameObject("Sukuna_GestureHUD");
        gestureCanvas = canvasGo.AddComponent<Canvas>();
        gestureCanvas.renderMode = RenderMode.WorldSpace;
        gestureCanvas.worldCamera = xrCamera != null ? xrCamera.GetComponent<Camera>() : Camera.main;

        RectTransform canvasRect = canvasGo.GetComponent<RectTransform>();
        canvasRect.sizeDelta = new Vector2(760f, 150f);
        float s = canvasScaleMeters * _worldScale;
        canvasRect.localScale = new Vector3(s, s, s);

        // Background panel
        GameObject panelGo = new GameObject("Panel");
        panelGo.transform.SetParent(canvasGo.transform, false);
        Image bg = panelGo.AddComponent<Image>();
        bg.color = new Color(0.05f, 0.05f, 0.08f, 0.80f);
        RectTransform panelRect = panelGo.GetComponent<RectTransform>();
        panelRect.anchorMin = Vector2.zero;
        panelRect.anchorMax = Vector2.one;
        panelRect.offsetMin = Vector2.zero;
        panelRect.offsetMax = Vector2.zero;

        // Output Text
        GameObject textGo = new GameObject("GestureText");
        textGo.transform.SetParent(panelGo.transform, false);
        gestureText = textGo.AddComponent<Text>();
        Font builtinFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (builtinFont == null)
            builtinFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
        gestureText.font = builtinFont;
        gestureText.fontSize = 26;
        gestureText.color = Color.white;
        gestureText.alignment = TextAnchor.MiddleLeft;
        gestureText.horizontalOverflow = HorizontalWrapMode.Overflow;
        gestureText.verticalOverflow = VerticalWrapMode.Overflow;
        gestureText.text = FormatHudText();

        RectTransform textRect = textGo.GetComponent<RectTransform>();
        textRect.anchorMin = Vector2.zero;
        textRect.anchorMax = Vector2.one;
        textRect.offsetMin = new Vector2(20f, 12f);
        textRect.offsetMax = new Vector2(-20f, -12f);

        gestureCanvas.gameObject.SetActive(showElbowHud);
    }

    // Run in LateUpdate after SukunaBodyTrackingDriver updates bone transforms
    private void LateUpdate()
    {
        if (xrCamera == null && bodyDriver != null && bodyDriver.xrCamera != null)
            xrCamera = bodyDriver.xrCamera;

        EvaluateGestures();

        if (gestureCanvas != null && gestureCanvas.gameObject.activeSelf != showElbowHud)
            gestureCanvas.gameObject.SetActive(showElbowHud);

        if (showElbowHud)
        {
            UpdateElbowCanvasTransform();
            if (gestureText != null)
                gestureText.text = FormatHudText();
        }
    }

    private void EvaluateGestures()
    {
        bool lGrip = IsGripPressed(_leftIn);
        bool rGrip = IsGripPressed(_rightIn);

        bool lTrigPressed = IsTriggerPressed(_leftIn);
        bool rTrigPressed = IsTriggerPressed(_rightIn);

        bool lTrigTouched = IsTriggerTouched(_leftIn);
        bool rTrigTouched = IsTriggerTouched(_rightIn);

        bool lFacePressed = IsFacePressed(_leftIn);
        bool rFacePressed = IsFacePressed(_rightIn);

        bool lFaceOrStickTouched = IsFaceOrStickTouched(_leftIn);
        bool rFaceOrStickTouched = IsFaceOrStickTouched(_rightIn);

        // 1. Check Malevolent Shrine (Domain Expansion mudra — requires BOTH hands)
        bool mudraInputsOk =
            lGrip && rGrip &&
            !lTrigTouched && !lTrigPressed &&
            !rTrigTouched && !rTrigPressed &&
            !lFacePressed && !lFaceOrStickTouched &&
            !rFacePressed && !rFaceOrStickTouched;

        if (mudraInputsOk && CheckMalevolentShrineGeometry())
        {
            leftHandState = HandGestureState.MalevolentShrine;
            rightHandState = HandGestureState.MalevolentShrine;
            _leftFlick.Reset();
            _rightFlick.Reset();
            leftFlickState = FlickDirection.None;
            rightFlickState = FlickDirection.None;
            return;
        }

        // 2. Evaluate each hand independently (mismatched states allowed)
        leftHandState = EvaluateSingleHandState(lGrip, lTrigPressed, lFacePressed);
        rightHandState = EvaluateSingleHandState(rGrip, rTrigPressed, rFacePressed);

        // 3. Update wrist flick detection only when a hand is in Dismantle
        leftFlickState = UpdateHandFlick(true, leftHandState, _lHand, new Vector3(-1f, 0f, 0f), ref _leftFlick);
        rightFlickState = UpdateHandFlick(false, rightHandState, _rHand, new Vector3(1f, 0f, 0f), ref _rightFlick);
    }

    private static HandGestureState EvaluateSingleHandState(bool gripPressed, bool triggerPressed, bool facePressed)
    {
        // Fist: face button + trigger + grip all pressed
        if (facePressed && triggerPressed && gripPressed)
            return HandGestureState.Fist;

        // Dismantle: grip pressed, trigger unpressed, face button pressed
        if (gripPressed && !triggerPressed && facePressed)
            return HandGestureState.Dismantle;

        return HandGestureState.None;
    }

    private bool CheckMalevolentShrineGeometry()
    {
        if (_lMiddleKnuckle == null || _rMiddleKnuckle == null ||
            _lIndexTip == null || _rIndexTip == null ||
            _lThumbTip == null || _rThumbTip == null ||
            _lHand == null || _rHand == null)
        {
            return false;
        }

        float knuckleDist = Vector3.Distance(_lMiddleKnuckle.position, _rMiddleKnuckle.position);
        float indexDist = Vector3.Distance(_lIndexTip.position, _rIndexTip.position);
        float thumbDist = Vector3.Distance(_lThumbTip.position, _rThumbTip.position);

        bool knucklesTouch = knuckleDist <= knuckleTouchDistanceMeters * _worldScale;
        bool indexTouch = indexDist <= indexTipTouchDistanceMeters * _worldScale;
        bool thumbsTouch = thumbDist <= thumbTouchDistanceMeters * _worldScale;

        if (!knucklesTouch || !indexTouch || !thumbsTouch)
            return false;

        // Verify hands are angled inward toward each other:
        // Left hand back-of-hand / knuckle normal (+Y in L_hand) and Right hand (+Y in R_hand)
        // or vector from L_hand -> R_hand aligned with inward palm/knuckle vectors.
        Vector3 lToR = (_rHand.position - _lHand.position).normalized;
        Vector3 lFingersDir = (_lIndexTip.position - _lHand.position).normalized;
        Vector3 rFingersDir = (_rIndexTip.position - _rHand.position).normalized;

        // Fingers angled inward/together (both pointing somewhat toward the center plane)
        float lInward = Vector3.Dot(lFingersDir, lToR);
        float rInward = Vector3.Dot(rFingersDir, -lToR);

        return lInward >= minInwardAlignment && rInward >= minInwardAlignment;
    }

    private FlickDirection UpdateHandFlick(
        bool isLeftHand,
        HandGestureState state,
        Transform handBone,
        Vector3 localFingerForwardAxis,
        ref FlickTracker tracker)
    {
        if (state != HandGestureState.Dismantle || handBone == null)
        {
            tracker.Reset();
            return FlickDirection.None;
        }

        float dt = Time.deltaTime;
        if (dt <= 0.00001f)
            return tracker.CurrentFlick;

        if (tracker.CooldownTimer > 0f)
            tracker.CooldownTimer -= dt;

        if (tracker.DisplayTimer > 0f)
        {
            tracker.DisplayTimer -= dt;
            if (tracker.DisplayTimer <= 0f)
                tracker.CurrentFlick = FlickDirection.None;
        }

        Vector3 curFwd = handBone.TransformDirection(localFingerForwardAxis).normalized;

        if (tracker.HasPrev && tracker.CooldownTimer <= 0f)
        {
            Vector3 angularDelta = (curFwd - tracker.PrevForward) / dt;

            Vector3 refUp = xrCamera != null ? xrCamera.up : Vector3.up;
            Vector3 refRight = xrCamera != null ? xrCamera.right : Vector3.right;

            float upSpeed = Vector3.Dot(angularDelta, refUp);
            float rightSpeed = Vector3.Dot(angularDelta, refRight);
            float absUp = Mathf.Abs(upSpeed);
            float absRight = Mathf.Abs(rightSpeed);

            if (Mathf.Max(absUp, absRight) >= flickSpeedThreshold)
            {
                if (absUp >= absRight)
                    tracker.CurrentFlick = upSpeed > 0f ? FlickDirection.Up : FlickDirection.Down;
                else
                    tracker.CurrentFlick = rightSpeed > 0f ? FlickDirection.Right : FlickDirection.Left;

                tracker.CooldownTimer = flickCooldown;
                tracker.DisplayTimer = flickDisplayDuration;
                OnDismantleFlick?.Invoke(isLeftHand, tracker.CurrentFlick);
            }
        }

        tracker.PrevForward = curFwd;
        tracker.HasPrev = true;
        return tracker.CurrentFlick;
    }

    private void UpdateElbowCanvasTransform()
    {
        if (gestureCanvas == null)
            return;

        Transform elbow = anchorToLeftElbow ? _lElbow : _rElbow;
        if (elbow == null)
            elbow = transform;

        Vector3 worldOffset = transform.rotation * (elbowOffsetMeters * _worldScale);
        gestureCanvas.transform.position = elbow.position + worldOffset;

        if (xrCamera != null)
        {
            Vector3 toCam = gestureCanvas.transform.position - xrCamera.position;
            if (toCam.sqrMagnitude > 0.0001f)
                gestureCanvas.transform.rotation = Quaternion.LookRotation(toCam.normalized, Vector3.up);
        }
    }

    private string FormatHudText()
    {
        return
            $"Left Hand State: {FormatState(leftHandState)}, Flick State: {leftFlickState}\n" +
            $"Right Hand State: {FormatState(rightHandState)}, Flick State: {rightFlickState}";
    }

    private static string FormatState(HandGestureState state)
    {
        switch (state)
        {
            case HandGestureState.MalevolentShrine: return "Malevolent Shrine";
            case HandGestureState.Dismantle: return "Dismantle";
            case HandGestureState.Fist: return "Fist";
            default: return "None";
        }
    }

    private static bool IsGripPressed(HandInputs hi)
    {
        float g = hi.Grip != null ? hi.Grip.ReadValue<float>() : 0f;
        bool gp = hi.GripPress != null && hi.GripPress.ReadValue<float>() > 0.5f;
        return gp || g > 0.5f;
    }

    private static bool IsTriggerPressed(HandInputs hi)
    {
        float t = hi.Trigger != null ? hi.Trigger.ReadValue<float>() : 0f;
        return t > 0.5f;
    }

    private static bool IsTriggerTouched(HandInputs hi)
    {
        float t = hi.Trigger != null ? hi.Trigger.ReadValue<float>() : 0f;
        bool tt = hi.TriggerTouch != null && hi.TriggerTouch.ReadValue<float>() > 0.5f;
        return tt || t > 0.05f;
    }

    private static bool IsFacePressed(HandInputs hi)
    {
        return hi.FacePress != null && hi.FacePress.ReadValue<float>() > 0.5f;
    }

    private static bool IsFaceOrStickTouched(HandInputs hi)
    {
        bool touch = hi.FaceOrStickTouch != null && hi.FaceOrStickTouch.ReadValue<float>() > 0.5f;
        bool stickClick = hi.StickClick != null && hi.StickClick.ReadValue<float>() > 0.5f;
        return touch || stickClick;
    }
}
