using System;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// Shared base gesture recognizer for all playable characters (Sukuna, Satoru, etc.).
/// Provides OpenXR controller input polling, shared Fist detection (Face + Trigger + Grip),
/// and an optional debug World Space Elbow Canvas (hidden by default).
/// Character-specific recognizers (e.g. SukunaGestureRecognizer) inherit from this class
/// to add character-unique techniques (Dismantle, Malevolent Shrine, Limitless, etc.).
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(50)]
public class PlayerGestureRecognizer : MonoBehaviour
{
    [Header("References")]
    public PlayerBodyTrackingDriver bodyDriver;
    public Transform xrCamera;
    public Canvas gestureCanvas;
    public Text gestureText;

    [Header("World Space Elbow Canvas")]
    public bool showElbowHud = true;
    public bool anchorToLeftElbow = true;
    public Vector3 elbowOffsetMeters = new Vector3(-0.18f, 0.14f, 0.08f);
    public float canvasScaleMeters = 0.0007f;

    [Header("Shared Fist State (Read-Only)")]
    public bool isLeftFist;
    public bool isRightFist;

    public event Action<bool, bool> OnFistChanged;

    protected Transform _lElbow, _rElbow;
    protected Transform _lHand, _rHand;
    protected float _worldScale = 1f;
    protected PlayerStats Stats { get; private set; }

    private const float MinimumPunchSpeedMetersPerSecond = 0.8f;
    private const float MaximumPunchStepMeters = 0.75f;
    private bool _hasPreviousPunchPose;
    private Vector3 _previousPlayerPosition;
    private Vector3 _previousLeftHandPosition;
    private Vector3 _previousRightHandPosition;

    protected struct HandInputs
    {
        public InputAction Trigger;
        public InputAction TriggerTouch;
        public InputAction Grip;
        public InputAction GripPress;
        public InputAction FacePress;
        public InputAction FaceOrStickTouch;
        public InputAction StickTouch;
        public InputAction StickClick;

        public void SetEnabled(bool enable)
        {
            InputAction[] arr = { Trigger, TriggerTouch, Grip, GripPress, FacePress, FaceOrStickTouch, StickTouch, StickClick };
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
            StickTouch?.Dispose();
            StickClick?.Dispose();
        }
    }

    protected HandInputs _leftIn;
    protected HandInputs _rightIn;

    protected virtual void Awake()
    {
        Stats = GetComponent<PlayerStats>();
        if (bodyDriver == null)
            bodyDriver = GetComponent<PlayerBodyTrackingDriver>();

        if (xrCamera == null)
            xrCamera = bodyDriver != null && bodyDriver.xrCamera != null
                ? bodyDriver.xrCamera
                : (Camera.main != null ? Camera.main.transform : null);

        _leftIn = CreateHandInputs("LeftHand");
        _rightIn = CreateHandInputs("RightHand");

        ResolveSkeletonBones();
        EnsureWorldSpaceCanvas();
    }

    protected virtual void OnEnable()
    {
        _leftIn.SetEnabled(true);
        _rightIn.SetEnabled(true);
    }

    protected virtual void OnDisable()
    {
        _hasPreviousPunchPose = false;
        _leftIn.SetEnabled(false);
        _rightIn.SetEnabled(false);
        if (gestureCanvas != null)
            gestureCanvas.gameObject.SetActive(false);
    }

    protected virtual void OnDestroy()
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
            StickTouch = new InputAction($"{handTag}_StickTouch", InputActionType.Value, $"<XRController>{{{handTag}}}/thumbstickTouched"),
            StickClick = new InputAction($"{handTag}_StickClick", InputActionType.Value, $"<XRController>{{{handTag}}}/thumbstickClicked")
        };

        hi.FacePress.AddBinding($"<XRController>{{{handTag}}}/primaryButton");
        hi.FacePress.AddBinding($"<XRController>{{{handTag}}}/secondaryButton");

        hi.FaceOrStickTouch.AddBinding($"<XRController>{{{handTag}}}/primaryTouched");
        hi.FaceOrStickTouch.AddBinding($"<XRController>{{{handTag}}}/secondaryTouched");
        hi.FaceOrStickTouch.AddBinding($"<XRController>{{{handTag}}}/thumbstickTouched");

        return hi;
    }

    protected Transform FindBone(string exactName, string fallbackName = null)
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

    protected virtual void ResolveSkeletonBones()
    {
        _lElbow = FindBone("L_elbow");
        _rElbow = FindBone("R_elbow");
        _lHand = FindBone("L_hand");
        _rHand = FindBone("R_hand");

        Transform head = FindBone("head");
        if (head != null)
        {
            float headHeight = head.position.y - transform.position.y;
            _worldScale = headHeight > 20f ? (headHeight / 1.56f) : 1f;
        }
    }

    private void EnsureWorldSpaceCanvas()
    {
        if (gestureCanvas != null && gestureText != null)
            return;

        GameObject canvasGo = new GameObject($"{gameObject.name}_GestureHUD");
        gestureCanvas = canvasGo.AddComponent<Canvas>();
        gestureCanvas.renderMode = RenderMode.WorldSpace;
        gestureCanvas.worldCamera = xrCamera != null ? xrCamera.GetComponent<Camera>() : Camera.main;

        RectTransform canvasRect = canvasGo.GetComponent<RectTransform>();
        canvasRect.sizeDelta = new Vector2(760f, 150f);
        float s = canvasScaleMeters * _worldScale;
        canvasRect.localScale = new Vector3(s, s, s);

        GameObject panelGo = new GameObject("Panel");
        panelGo.transform.SetParent(canvasGo.transform, false);
        Image bg = panelGo.AddComponent<Image>();
        bg.color = new Color(0.05f, 0.05f, 0.08f, 0.80f);
        RectTransform panelRect = panelGo.GetComponent<RectTransform>();
        panelRect.anchorMin = Vector2.zero;
        panelRect.anchorMax = Vector2.one;
        panelRect.offsetMin = Vector2.zero;
        panelRect.offsetMax = Vector2.zero;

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

    protected virtual void LateUpdate()
    {
        if (xrCamera == null && bodyDriver != null && bodyDriver.xrCamera != null)
            xrCamera = bodyDriver.xrCamera;

        EvaluateGestures();
        CheckFistHits();

        if (gestureCanvas != null && gestureCanvas.gameObject.activeSelf != showElbowHud)
            gestureCanvas.gameObject.SetActive(showElbowHud);

        if (showElbowHud)
        {
            UpdateElbowCanvasTransform();
            if (gestureText != null)
                gestureText.text = FormatHudText();
        }
    }

    private float _leftPunchCooldownUntil;
    private float _rightPunchCooldownUntil;
    private const float PvpPunchCooldownSeconds = 0.35f;

    private void CheckFistHits()
    {
        if (JJK.Networking.MultiplayerCombatEvents.IsInputFrozen)
            return;

        Vector3 playerPosition = transform.position;
        Vector3 leftHandPosition = _lHand != null ? _lHand.position : playerPosition;
        Vector3 rightHandPosition = _rHand != null ? _rHand.position : playerPosition;

        if (_hasPreviousPunchPose)
        {
            Vector3 playerMovement = playerPosition - _previousPlayerPosition;
            if (isLeftFist && _lHand != null)
                CheckPunch(_previousLeftHandPosition, leftHandPosition, playerMovement, isLeftHand: true);
            if (isRightFist && _rHand != null)
                CheckPunch(_previousRightHandPosition, rightHandPosition, playerMovement, isLeftHand: false);
        }

        _previousPlayerPosition = playerPosition;
        _previousLeftHandPosition = leftHandPosition;
        _previousRightHandPosition = rightHandPosition;
        _hasPreviousPunchPose = true;
    }

    private void CheckPunch(Vector3 previousHand, Vector3 currentHand, Vector3 playerMovement, bool isLeftHand)
    {
        // Account for the avatar's movement before testing for a swing.
        Vector3 start = previousHand + playerMovement;
        Vector3 swing = currentHand - start;
        float distanceSquared = swing.sqrMagnitude;
        float minimumStep = MinimumPunchSpeedMetersPerSecond * _worldScale * Time.deltaTime;
        float maximumStep = MaximumPunchStepMeters * _worldScale;
        if (distanceSquared <= minimumStep * minimumStep || distanceSquared > maximumStep * maximumStep)
            return;

        // PvP: check punch against remote opponent (deals 5 damage + builds combo)
        if (JJK.Networking.MultiplayerCombatEvents.IsMultiplayerActive)
        {
            float now = Time.time;
            float cooldownUntil = isLeftHand ? _leftPunchCooldownUntil : _rightPunchCooldownUntil;
            var remote = JJK.Networking.RemotePlayerAvatarController.ActiveRemote;
            if (remote != null && now >= cooldownUntil)
            {
                Vector3 center = remote.WorldCenter;
                float alongSwing = Mathf.Clamp01(Vector3.Dot(center - start, swing) / distanceSquared);
                Vector3 contact = start + swing * alongSwing;
                float radius = remote.WorldHitRadius + 0.28f * _worldScale;
                if ((center - contact).sqrMagnitude <= radius * radius)
                {
                    if (isLeftHand) _leftPunchCooldownUntil = now + PvpPunchCooldownSeconds;
                    else _rightPunchCooldownUntil = now + PvpPunchCooldownSeconds;

                    JJK.Networking.MultiplayerCombatEvents.RaiseLocalAttackHitRemotePlayer(
                        JJK.Networking.RemoteTechniqueKind.None,
                        JJK.Networking.MultiplayerCombatEvents.AttackDamageAmount);
                }
            }
            return;
        }

        var enemies = KoGuyController.ActiveEnemies;
        for (int i = enemies.Count - 1; i >= 0; i--)
        {
            KoGuyController enemy = enemies[i];
            if (enemy == null || !enemy.IsAlive)
                continue;

            Vector3 center = enemy.WorldCenter;
            float alongSwing = Mathf.Clamp01(Vector3.Dot(center - start, swing) / distanceSquared);
            Vector3 contact = start + swing * alongSwing;
            float radius = enemy.WorldHitRadius;
            if ((center - contact).sqrMagnitude <= radius * radius)
                enemy.ShatterFromImpact(contact);
        }
    }

    /// <summary>
    /// Base implementation evaluates shared Fist detection (Face + Trigger + Grip) for each hand.
    /// </summary>
    protected virtual void EvaluateGestures()
    {
        bool newLeftFist = IsFistGesture(_leftIn);
        bool newRightFist = IsFistGesture(_rightIn);
        SetFistStates(newLeftFist, newRightFist);
    }

    protected void SetFistStates(bool leftFist, bool rightFist)
    {
        if (leftFist != isLeftFist)
        {
            isLeftFist = leftFist;
            OnFistChanged?.Invoke(true, isLeftFist);
        }
        if (rightFist != isRightFist)
        {
            isRightFist = rightFist;
            OnFistChanged?.Invoke(false, isRightFist);
        }
    }

    protected virtual string FormatHudText()
    {
        return
            $"Left Hand State: {(isLeftFist ? "Fist" : "None")}\n" +
            $"Right Hand State: {(isRightFist ? "Fist" : "None")}";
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

    protected static bool IsFistGesture(HandInputs hi)
    {
        return IsFacePressed(hi) && IsTriggerPressed(hi) && IsGripPressed(hi);
    }

    protected static bool IsGripPressed(HandInputs hi)
    {
        float g = hi.Grip != null ? hi.Grip.ReadValue<float>() : 0f;
        bool gp = hi.GripPress != null && hi.GripPress.ReadValue<float>() > 0.5f;
        return gp || g > 0.5f;
    }

    protected static bool IsTriggerPressed(HandInputs hi)
    {
        float t = hi.Trigger != null ? hi.Trigger.ReadValue<float>() : 0f;
        return t > 0.5f;
    }

    protected static bool IsTriggerTouched(HandInputs hi)
    {
        float t = hi.Trigger != null ? hi.Trigger.ReadValue<float>() : 0f;
        bool tt = hi.TriggerTouch != null && hi.TriggerTouch.ReadValue<float>() > 0.5f;
        return tt || t > 0.05f;
    }

    protected static bool IsFacePressed(HandInputs hi)
    {
        return hi.FacePress != null && hi.FacePress.ReadValue<float>() > 0.5f;
    }

    protected static bool IsFaceOrStickTouched(HandInputs hi)
    {
        bool touch = hi.FaceOrStickTouch != null && hi.FaceOrStickTouch.ReadValue<float>() > 0.5f;
        bool stickClick = hi.StickClick != null && hi.StickClick.ReadValue<float>() > 0.5f;
        return touch || stickClick;
    }

    protected static bool IsStickTouched(HandInputs hi)
    {
        bool touch = hi.StickTouch != null && hi.StickTouch.ReadValue<float>() > 0.5f;
        bool click = hi.StickClick != null && hi.StickClick.ReadValue<float>() > 0.5f;
        return touch || click;
    }
}
