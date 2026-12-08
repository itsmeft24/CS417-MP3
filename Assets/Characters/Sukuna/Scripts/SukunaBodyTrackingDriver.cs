using System;
using UnityEngine;
using UnityEngine.Android;
using UnityEngine.InputSystem;

/// <summary>
/// Maps Meta Quest 3 Native Inside-Out Body Tracking (OVRBody / XR_FB_body_tracking)
/// shoulders, elbows, and wrists directly onto Sukuna's original skeleton in LateUpdate,
/// with an automatic OpenXR Controller Two-Bone IK fallback, controller-driven finger curling
/// (Trigger / Grip / Thumb touch & press), and first-person mesh isolation.
/// </summary>
[DisallowMultipleComponent]
public class SukunaBodyTrackingDriver : MonoBehaviour
{
    private const string BodyTrackingPermission = "com.oculus.permission.BODY_TRACKING";

    [Header("XR & Body Tracking References")]
    [Tooltip("OVRBody component providing Quest 3 Inside-Out Body Tracking joints. Auto-discovered if left empty.")]
    public OVRBody ovrBody;

    [Tooltip("Tracking space Transform (XR Origin's Camera Offset). Converts tracking-space poses to world space (including 100x scene scale).")]
    public Transform trackingSpace;

    [Tooltip("XR Main Camera Transform used to align Sukuna's body yaw and position under the player's head.")]
    public Transform xrCamera;

    [Tooltip("Optional SukunaRigController for bone lookup. Auto-discovered on this GameObject if left empty.")]
    public SukunaRigController rigController;

    [Header("Tracking Mode & Controller Fallback")]
    [Tooltip("Automatically fall back to OpenXR Left/Right Hand Controllers with Two-Bone Arm IK whenever OVRBody has no valid frame.")]
    public bool enableControllerIkFallback = true;

    [Tooltip("Current active tracking source (read-only status).")]
    public string activeTrackingSource = "Initializing";

    [Header("First-Person Mesh Isolation")]
    [Tooltip("Hide all SkinnedMeshRenderers except Sukuna's isolated arms, hands, and skin so the XR camera never clips into his head/torso.")]
    public bool hideNonArmMeshes = true;

    [Tooltip("Substrings identifying meshes to KEEP visible when hideNonArmMeshes is enabled.")]
    public string[] visibleMeshKeywords = { "_Arms", "_Hands", "_Skin" };

    [Header("Body Alignment to XR Camera")]
    [Tooltip("Move and rotate Sukuna's root horizontally to stay anchored beneath the XR Camera.")]
    public bool followCameraXZAndYaw = true;

    [Tooltip("Automatically compute vertical eye-to-root offset from Sukuna's eye bones (L_eye/R_eye) at startup.")]
    public bool autoDetectHeadHeight = true;

    [Tooltip("Extra fine-tuning offset in real-world meters (Y > 0 lowers Sukuna's shoulders relative to your eyes; Z < 0 pushes shoulders further back).")]
    public Vector3 eyePositionFineTuneMeters = new Vector3(0f, 0.04f, -0.06f);

    [Tooltip("Offset from XR Camera to Sukuna's root (in world units). Auto-filled from Sukuna's eye height if autoDetectHeadHeight is enabled.")]
    public Vector3 headToRootOffset = new Vector3(0f, -1.66f, -0.14f);

    [Header("Arm & Wrist Tracking Tuning")]
    [Range(0f, 1f)] public float collarWeight = 0.45f;
    [Range(0f, 1f)] public float armRotationSmoothing = 0.0f;

    [Tooltip("Pitches both wrists away from the thumb-side (degrees) to compensate for Quest Touch controller ergonomic grip angle.")]
    [Range(-60f, 60f)] public float wristPitchAwayFromThumb = 25f;

    [Tooltip("Extra Euler tweak applied to Left Hand wrist orientation after automatic bind-pose alignment (degrees).")]
    public Vector3 leftWristEulerOffset = Vector3.zero;
    [Tooltip("Extra Euler tweak applied to Right Hand wrist orientation after automatic bind-pose alignment (degrees).")]
    public Vector3 rightWristEulerOffset = Vector3.zero;

    [Header("Finger Curling (Trigger / Grip / Thumb)")]
    public bool enableFingerCurling = true;
    [Range(0f, 1f)] public float touchedCurlAmount = 0.25f;
    [Range(1f, 30f)] public float fingerCurlSpeed = 14f;
    [Tooltip("Max curl angles (degrees) for Proximal (A), Intermediate (B), Distal (C) finger joints.")]
    public Vector3 fingerCurlAnglesDeg = new Vector3(65f, 85f, 65f);
    [Tooltip("Max curl angles (degrees) for Thumb A, B, C joints.")]
    public Vector3 thumbCurlAnglesDeg = new Vector3(30f, 40f, 45f);
    [Tooltip("Flip inward curl direction for the 4 non-thumb fingers if needed.")]
    public bool invertFingerCurl = false;

    [Header("Debug")]
    public bool drawTrackedJointGizmos = true;

    private struct FingerChain
    {
        public Transform A, B, C;
        public Quaternion BindA, BindB, BindC;
        public bool Valid => A != null;
    }

    // Cached Sukuna skeleton bones
    private Transform _chest;
    private Transform _head;
    private Transform _lEye, _rEye;
    private Transform _lCollar, _lArm, _lElbow, _lHand, _lMiddle, _lThumb;
    private Transform _rCollar, _rArm, _rElbow, _rHand, _rMiddle, _rThumb;

    // Finger chains (Index, Middle, Ring, Little, Thumb)
    private FingerChain _lIndex, _lMiddleChain, _lRing, _lLittle, _lThumbChain;
    private FingerChain _rIndex, _rMiddleChain, _rRing, _rLittle, _rThumbChain;

    // Smoothed curl state (0..1)
    private float _lIndexCurl, _lGripCurl, _lThumbCurl;
    private float _rIndexCurl, _rGripCurl, _rThumbCurl;

    // Bind-pose cached data
    private Quaternion _lCollarBindLocal, _lArmBindLocal, _lElbowBindLocal, _lHandBindLocal;
    private Quaternion _rCollarBindLocal, _rArmBindLocal, _rElbowBindLocal, _rHandBindLocal;
    private Vector3 _lUpperBindDirLocal, _lLowerBindDirLocal;
    private Vector3 _rUpperBindDirLocal, _rLowerBindDirLocal;
    private Quaternion _lHandFromControllerRot = Quaternion.identity;
    private Quaternion _rHandFromControllerRot = Quaternion.identity;
    private float _lUpperLen, _lLowerLen;
    private float _rUpperLen, _rLowerLen;
    private float _worldScale = 1f;
    private bool _bindPoseCaptured;
    private string _lastLoggedSource = "";

    // OpenXR Controller pose & finger input actions
    private InputAction _leftPosAction, _leftRotAction;
    private InputAction _rightPosAction, _rightRotAction;

    private InputAction _lTriggerAction, _lTriggerTouchAction, _lGripAction, _lGripPressAction, _lThumbTouchAction, _lThumbPressAction;
    private InputAction _rTriggerAction, _rTriggerTouchAction, _rGripAction, _rGripPressAction, _rThumbTouchAction, _rThumbPressAction;

    // Last tracked joint positions for Gizmo visualization
    private Vector3 _dbgLShoulder, _dbgLUpper, _dbgLElbow, _dbgLWrist;
    private Vector3 _dbgRShoulder, _dbgRUpper, _dbgRElbow, _dbgRWrist;
    private bool _hasValidFrame;

    private void Awake()
    {
        if (rigController == null)
            rigController = GetComponent<SukunaRigController>();

        if (ovrBody == null)
            ovrBody = FindAnyObjectByType<OVRBody>();

        if (xrCamera == null && Camera.main != null)
            xrCamera = Camera.main.transform;

        if (trackingSpace == null && xrCamera != null)
            trackingSpace = xrCamera.parent != null ? xrCamera.parent : xrCamera;

        try
        {
            OVRBody.SetRequestedJointSet(OVRPlugin.BodyJointSet.UpperBody);
            OVRBody.Fidelity = OVRPlugin.BodyTrackingFidelity2.High;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[SukunaBodyTrackingDriver] Could not configure OVRBody joint set/fidelity: {ex.Message}");
        }

        SetupControllerInputActions();
        ResolveBonesAndCaptureBindPose();
        ApplyMeshVisibility();
    }

    private void OnEnable()
    {
        SetActionsEnabled(true);
    }

    private void OnDisable()
    {
        SetActionsEnabled(false);
    }

    private void OnDestroy()
    {
        _leftPosAction?.Dispose();
        _leftRotAction?.Dispose();
        _rightPosAction?.Dispose();
        _rightRotAction?.Dispose();

        _lTriggerAction?.Dispose();
        _lTriggerTouchAction?.Dispose();
        _lGripAction?.Dispose();
        _lGripPressAction?.Dispose();
        _lThumbTouchAction?.Dispose();
        _lThumbPressAction?.Dispose();

        _rTriggerAction?.Dispose();
        _rTriggerTouchAction?.Dispose();
        _rGripAction?.Dispose();
        _rGripPressAction?.Dispose();
        _rThumbTouchAction?.Dispose();
        _rThumbPressAction?.Dispose();
    }

    private void Start()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!Permission.HasUserAuthorizedPermission(BodyTrackingPermission))
        {
            Permission.RequestUserPermission(BodyTrackingPermission);
        }
#endif
    }

    private void OnValidate()
    {
        ApplyMeshVisibility();
    }

    private void SetupControllerInputActions()
    {
        _leftPosAction = new InputAction("LeftHandPos", InputActionType.Value, "<XRController>{LeftHand}/devicePosition");
        _leftRotAction = new InputAction("LeftHandRot", InputActionType.Value, "<XRController>{LeftHand}/deviceRotation");
        _rightPosAction = new InputAction("RightHandPos", InputActionType.Value, "<XRController>{RightHand}/devicePosition");
        _rightRotAction = new InputAction("RightHandRot", InputActionType.Value, "<XRController>{RightHand}/deviceRotation");

        // Left finger inputs (Trigger / Grip / Thumb capacitive touch)
        _lTriggerAction = new InputAction("LTrigger", InputActionType.Value, "<XRController>{LeftHand}/trigger");
        _lTriggerTouchAction = new InputAction("LTriggerTouch", InputActionType.Value, "<XRController>{LeftHand}/triggerTouched");
        _lGripAction = new InputAction("LGrip", InputActionType.Value, "<XRController>{LeftHand}/grip");
        _lGripPressAction = new InputAction("LGripPress", InputActionType.Value, "<XRController>{LeftHand}/gripPressed");
        _lThumbTouchAction = new InputAction("LThumbTouch", InputActionType.Value);
        _lThumbTouchAction.AddBinding("<XRController>{LeftHand}/thumbstickTouched");
        _lThumbTouchAction.AddBinding("<XRController>{LeftHand}/primaryTouched");
        _lThumbTouchAction.AddBinding("<XRController>{LeftHand}/secondaryTouched");
        _lThumbPressAction = new InputAction("LThumbPress", InputActionType.Value);
        _lThumbPressAction.AddBinding("<XRController>{LeftHand}/thumbstickClicked");
        _lThumbPressAction.AddBinding("<XRController>{LeftHand}/primaryButton");
        _lThumbPressAction.AddBinding("<XRController>{LeftHand}/secondaryButton");

        // Right finger inputs (Trigger / Grip / Thumb capacitive touch & press)
        _rTriggerAction = new InputAction("RTrigger", InputActionType.Value, "<XRController>{RightHand}/trigger");
        _rTriggerTouchAction = new InputAction("RTriggerTouch", InputActionType.Value, "<XRController>{RightHand}/triggerTouched");
        _rGripAction = new InputAction("RGrip", InputActionType.Value, "<XRController>{RightHand}/grip");
        _rGripPressAction = new InputAction("RGripPress", InputActionType.Value, "<XRController>{RightHand}/gripPressed");
        _rThumbTouchAction = new InputAction("RThumbTouch", InputActionType.Value);
        _rThumbTouchAction.AddBinding("<XRController>{RightHand}/thumbstickTouched");
        _rThumbTouchAction.AddBinding("<XRController>{RightHand}/primaryTouched");
        _rThumbTouchAction.AddBinding("<XRController>{RightHand}/secondaryTouched");
        _rThumbPressAction = new InputAction("RThumbPress", InputActionType.Value);
        _rThumbPressAction.AddBinding("<XRController>{RightHand}/thumbstickClicked");
        _rThumbPressAction.AddBinding("<XRController>{RightHand}/primaryButton");
        _rThumbPressAction.AddBinding("<XRController>{RightHand}/secondaryButton");
    }

    private void SetActionsEnabled(bool enable)
    {
        InputAction[] all =
        {
            _leftPosAction, _leftRotAction, _rightPosAction, _rightRotAction,
            _lTriggerAction, _lTriggerTouchAction, _lGripAction, _lGripPressAction, _lThumbTouchAction, _lThumbPressAction,
            _rTriggerAction, _rTriggerTouchAction, _rGripAction, _rGripPressAction, _rThumbTouchAction, _rThumbPressAction
        };
        foreach (InputAction a in all)
        {
            if (a == null) continue;
            if (enable) a.Enable();
            else a.Disable();
        }
    }

    public void ApplyMeshVisibility()
    {
        SkinnedMeshRenderer[] renderers = GetComponentsInChildren<SkinnedMeshRenderer>(true);
        foreach (SkinnedMeshRenderer smr in renderers)
        {
            if (smr == null) continue;

            bool keepVisible = !hideNonArmMeshes;
            if (hideNonArmMeshes && visibleMeshKeywords != null)
            {
                foreach (string kw in visibleMeshKeywords)
                {
                    if (!string.IsNullOrEmpty(kw) &&
                        smr.gameObject.name.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        keepVisible = true;
                        break;
                    }
                }
            }

            smr.enabled = keepVisible;
            // Prevent frustum-culling flicker when arms are driven procedurally outside bind-pose AABB
            if (keepVisible)
                smr.updateWhenOffscreen = true;
        }
    }

    private Transform FindBone(string boneName, HumanBodyBones fallbackHuman)
    {
        if (rigController != null)
        {
            Transform t = rigController.GetBone(boneName);
            if (t != null) return t;
            t = rigController.GetBone(fallbackHuman);
            if (t != null) return t;
        }

        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (string.Equals(t.name, boneName, StringComparison.OrdinalIgnoreCase))
                return t;
        }
        return null;
    }

    private FingerChain BuildFingerChain(string prefix, HumanBodyBones hbA, HumanBodyBones hbB, HumanBodyBones hbC)
    {
        var chain = new FingerChain
        {
            A = FindBone(prefix + "_A", hbA),
            B = FindBone(prefix + "_B", hbB),
            C = FindBone(prefix + "_C", hbC)
        };
        if (chain.A != null) chain.BindA = chain.A.localRotation;
        if (chain.B != null) chain.BindB = chain.B.localRotation;
        if (chain.C != null) chain.BindC = chain.C.localRotation;
        return chain;
    }

    private void ResolveBonesAndCaptureBindPose()
    {
        _chest = FindBone("chest", HumanBodyBones.UpperChest);
        _head = FindBone("head", HumanBodyBones.Head);
        _lEye = FindBone("L_eye", HumanBodyBones.LeftEye);
        _rEye = FindBone("R_eye", HumanBodyBones.RightEye);

        _lCollar = FindBone("L_collar", HumanBodyBones.LeftShoulder);
        _lArm = FindBone("L_arm", HumanBodyBones.LeftUpperArm);
        _lElbow = FindBone("L_elbow", HumanBodyBones.LeftLowerArm);
        _lHand = FindBone("L_hand", HumanBodyBones.LeftHand);
        _lMiddle = FindBone("L_middlefinger_A", HumanBodyBones.LeftMiddleProximal);
        _lThumb = FindBone("L_thumbfinger_A", HumanBodyBones.LeftThumbProximal);

        _rCollar = FindBone("R_collar", HumanBodyBones.RightShoulder);
        _rArm = FindBone("R_arm", HumanBodyBones.RightUpperArm);
        _rElbow = FindBone("R_elbow", HumanBodyBones.RightLowerArm);
        _rHand = FindBone("R_hand", HumanBodyBones.RightHand);
        _rMiddle = FindBone("R_middlefinger_A", HumanBodyBones.RightMiddleProximal);
        _rThumb = FindBone("R_thumbfinger_A", HumanBodyBones.RightThumbProximal);

        // Build all 10 finger chains (30 finger bones total)
        _lIndex = BuildFingerChain("L_indexfinger", HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal);
        _lMiddleChain = BuildFingerChain("L_middlefinger", HumanBodyBones.LeftMiddleProximal, HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal);
        _lRing = BuildFingerChain("L_ringfinger", HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftRingDistal);
        _lLittle = BuildFingerChain("L_littlefinger", HumanBodyBones.LeftLittleProximal, HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal);
        _lThumbChain = BuildFingerChain("L_thumbfinger", HumanBodyBones.LeftThumbProximal, HumanBodyBones.LeftThumbIntermediate, HumanBodyBones.LeftThumbDistal);

        _rIndex = BuildFingerChain("R_indexfinger", HumanBodyBones.RightIndexProximal, HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightIndexDistal);
        _rMiddleChain = BuildFingerChain("R_middlefinger", HumanBodyBones.RightMiddleProximal, HumanBodyBones.RightMiddleIntermediate, HumanBodyBones.RightMiddleDistal);
        _rRing = BuildFingerChain("R_ringfinger", HumanBodyBones.RightRingProximal, HumanBodyBones.RightRingIntermediate, HumanBodyBones.RightRingDistal);
        _rLittle = BuildFingerChain("R_littlefinger", HumanBodyBones.RightLittleProximal, HumanBodyBones.RightLittleIntermediate, HumanBodyBones.RightLittleDistal);
        _rThumbChain = BuildFingerChain("R_thumbfinger", HumanBodyBones.RightThumbProximal, HumanBodyBones.RightThumbIntermediate, HumanBodyBones.RightThumbDistal);

        if (_lArm == null || _lElbow == null || _lHand == null ||
            _rArm == null || _rElbow == null || _rHand == null)
        {
            Debug.LogError("[SukunaBodyTrackingDriver] Failed to resolve one or more arm bones (L/R_arm, L/R_elbow, L/R_hand).");
            _bindPoseCaptured = false;
            return;
        }

        if (_lCollar != null) _lCollarBindLocal = _lCollar.localRotation;
        _lArmBindLocal = _lArm.localRotation;
        _lElbowBindLocal = _lElbow.localRotation;
        _lHandBindLocal = _lHand.localRotation;

        if (_rCollar != null) _rCollarBindLocal = _rCollar.localRotation;
        _rArmBindLocal = _rArm.localRotation;
        _rElbowBindLocal = _rElbow.localRotation;
        _rHandBindLocal = _rHand.localRotation;

        _lUpperLen = Vector3.Distance(_lArm.position, _lElbow.position);
        _lLowerLen = Vector3.Distance(_lElbow.position, _lHand.position);
        _rUpperLen = Vector3.Distance(_rArm.position, _rElbow.position);
        _rLowerLen = Vector3.Distance(_rElbow.position, _rHand.position);

        _lUpperBindDirLocal = _lArm.InverseTransformDirection((_lElbow.position - _lArm.position).normalized).normalized;
        _lLowerBindDirLocal = _lElbow.InverseTransformDirection((_lHand.position - _lElbow.position).normalized).normalized;
        _rUpperBindDirLocal = _rArm.InverseTransformDirection((_rElbow.position - _rArm.position).normalized).normalized;
        _rLowerBindDirLocal = _rElbow.InverseTransformDirection((_rHand.position - _rElbow.position).normalized).normalized;

        // Compute exact bind-pose wrist alignment from controller/XR standard frame (+Z fingers, +Y thumb/up)
        // to Sukuna's local hand bone axes (L_hand fingers=-X, R_hand fingers=+X, thumb=+Z).
        _lHandFromControllerRot = ComputeHandAlignmentOffset(_lHand, _lMiddle, _lThumb, new Vector3(-1f, 0f, 0f), new Vector3(0f, 0f, 1f));
        _rHandFromControllerRot = ComputeHandAlignmentOffset(_rHand, _rMiddle, _rThumb, new Vector3(1f, 0f, 0f), new Vector3(0f, 0f, 1f));

        // Auto-detect Sukuna's true eye height (using L_eye/R_eye midpoint so camera sits at his eyes, not his neck/chin)
        if (autoDetectHeadHeight)
        {
            Vector3 eyePos;
            if (_lEye != null && _rEye != null)
                eyePos = (_lEye.position + _rEye.position) * 0.5f;
            else if (_head != null)
                eyePos = _head.position + Vector3.up * (_lUpperLen * 0.45f);
            else
                eyePos = transform.position + Vector3.up * 1.66f;

            float eyeHeight = eyePos.y - transform.position.y;
            if (eyeHeight > 0.1f)
            {
                _worldScale = eyeHeight / 1.66f;
                Vector3 eyeLocalFromRoot = transform.InverseTransformPoint(eyePos);
                headToRootOffset = new Vector3(
                    -eyeLocalFromRoot.x + eyePositionFineTuneMeters.x * _worldScale,
                    -eyeLocalFromRoot.y - eyePositionFineTuneMeters.y * _worldScale,
                    -eyeLocalFromRoot.z + eyePositionFineTuneMeters.z * _worldScale
                );
            }
        }

        _bindPoseCaptured = true;
    }

    private static Quaternion ComputeHandAlignmentOffset(
        Transform hand, Transform middleFinger, Transform thumb,
        Vector3 fallbackLocalFingers, Vector3 fallbackLocalThumb)
    {
        Vector3 localFingers = middleFinger != null
            ? hand.InverseTransformDirection((middleFinger.position - hand.position).normalized)
            : fallbackLocalFingers;
        if (localFingers.sqrMagnitude < 0.001f) localFingers = fallbackLocalFingers;
        localFingers.Normalize();

        Vector3 localThumb = thumb != null
            ? hand.InverseTransformDirection((thumb.position - hand.position).normalized)
            : fallbackLocalThumb;
        Vector3 localUp = localThumb - Vector3.Dot(localThumb, localFingers) * localFingers;
        if (localUp.sqrMagnitude < 0.001f) localUp = fallbackLocalThumb;
        localUp.Normalize();

        return Quaternion.Inverse(Quaternion.LookRotation(localFingers, localUp));
    }

    private void LateUpdate()
    {
        if (!_bindPoseCaptured)
            return;

        // 1. Gimbal-lock-free body alignment beneath XR Camera
        if (followCameraXZAndYaw && xrCamera != null)
        {
            Vector3 flatRight = new Vector3(xrCamera.right.x, 0f, xrCamera.right.z);
            if (flatRight.sqrMagnitude > 0.0001f)
            {
                flatRight.Normalize();
                Vector3 flatFwd = Vector3.Cross(flatRight, Vector3.up).normalized;
                Quaternion targetYaw = Quaternion.LookRotation(flatFwd, Vector3.up);
                transform.rotation = targetYaw;
                transform.position = xrCamera.position + targetYaw * headToRootOffset;
            }
        }

        // 2. Primary: Meta Quest 3 Native Inside-Out Body Tracking (OVRBody)
        if (TryApplyOvrBodyTracking())
        {
            SetActiveSource("Quest 3 OVRBody (IOBT)");
            _hasValidFrame = true;
        }
        // 3. Fallback: OpenXR Left & Right Hand Controllers + Two-Bone Arm IK
        else if (enableControllerIkFallback && TryApplyControllerIkFallback())
        {
            SetActiveSource("OpenXR Controllers (2-Bone IK Fallback)");
            _hasValidFrame = true;
        }
        else
        {
            SetActiveSource("No Active Tracking Data");
            _hasValidFrame = false;
        }

        // 4. Controller-driven finger curling (Trigger / Grip / Thumb touch & press)
        if (enableFingerCurling)
            UpdateFingerCurling();
    }

    private void SetActiveSource(string source)
    {
        activeTrackingSource = source;
        if (!string.Equals(_lastLoggedSource, source, StringComparison.Ordinal))
        {
            _lastLoggedSource = source;
            Debug.Log($"[SukunaBodyTrackingDriver] Active tracking source -> {source}");
        }
    }

    private void UpdateFingerCurling()
    {
        float dt = Time.deltaTime;
        float lerpT = 1f - Mathf.Exp(-fingerCurlSpeed * dt);
        float sign = invertFingerCurl ? -1f : 1f;
        Vector3 lAxis = new Vector3(0f, 0f, sign);
        Vector3 rAxis = new Vector3(0f, 0f, -sign);

        // Left Hand
        float lTrig = _lTriggerAction != null ? _lTriggerAction.ReadValue<float>() : 0f;
        bool lTrigTouch = _lTriggerTouchAction != null && _lTriggerTouchAction.ReadValue<float>() > 0.5f;
        float lGrip = _lGripAction != null ? _lGripAction.ReadValue<float>() : 0f;
        bool lGripPress = _lGripPressAction != null && _lGripPressAction.ReadValue<float>() > 0.5f;
        bool lThumbTouch = _lThumbTouchAction != null && _lThumbTouchAction.ReadValue<float>() > 0.5f;
        bool lThumbPress = _lThumbPressAction != null && _lThumbPressAction.ReadValue<float>() > 0.5f;

        float lIndexTarget = ComputeButtonCurl(lTrig, lTrigTouch, false);
        float lGripTarget = ComputeButtonCurl(lGrip, lGrip > 0.02f, lGripPress);
        float lThumbTarget = lThumbPress ? 1f : (lThumbTouch ? touchedCurlAmount * 1.4f : 0f);

        _lIndexCurl = Mathf.Lerp(_lIndexCurl, lIndexTarget, lerpT);
        _lGripCurl = Mathf.Lerp(_lGripCurl, lGripTarget, lerpT);
        _lThumbCurl = Mathf.Lerp(_lThumbCurl, lThumbTarget, lerpT);

        ApplyFingerChainCurl(_lIndex, _lIndexCurl, lAxis, fingerCurlAnglesDeg);
        ApplyFingerChainCurl(_lMiddleChain, _lGripCurl, lAxis, fingerCurlAnglesDeg);
        ApplyFingerChainCurl(_lRing, _lGripCurl, lAxis, fingerCurlAnglesDeg);
        ApplyFingerChainCurl(_lLittle, _lGripCurl, lAxis, fingerCurlAnglesDeg);
        ApplyFingerChainCurl(_lThumbChain, _lThumbCurl, new Vector3(0f, -1f, 0f), thumbCurlAnglesDeg);

        // Right Hand
        float rTrig = _rTriggerAction != null ? _rTriggerAction.ReadValue<float>() : 0f;
        bool rTrigTouch = _rTriggerTouchAction != null && _rTriggerTouchAction.ReadValue<float>() > 0.5f;
        float rGrip = _rGripAction != null ? _rGripAction.ReadValue<float>() : 0f;
        bool rGripPress = _rGripPressAction != null && _rGripPressAction.ReadValue<float>() > 0.5f;
        bool rThumbTouch = _rThumbTouchAction != null && _rThumbTouchAction.ReadValue<float>() > 0.5f;
        bool rThumbPress = _rThumbPressAction != null && _rThumbPressAction.ReadValue<float>() > 0.5f;

        float rIndexTarget = ComputeButtonCurl(rTrig, rTrigTouch, false);
        float rGripTarget = ComputeButtonCurl(rGrip, rGrip > 0.02f, rGripPress);
        float rThumbTarget = rThumbPress ? 1f : (rThumbTouch ? touchedCurlAmount * 1.4f : 0f);

        _rIndexCurl = Mathf.Lerp(_rIndexCurl, rIndexTarget, lerpT);
        _rGripCurl = Mathf.Lerp(_rGripCurl, rGripTarget, lerpT);
        _rThumbCurl = Mathf.Lerp(_rThumbCurl, rThumbTarget, lerpT);

        ApplyFingerChainCurl(_rIndex, _rIndexCurl, rAxis, fingerCurlAnglesDeg);
        ApplyFingerChainCurl(_rMiddleChain, _rGripCurl, rAxis, fingerCurlAnglesDeg);
        ApplyFingerChainCurl(_rRing, _rGripCurl, rAxis, fingerCurlAnglesDeg);
        ApplyFingerChainCurl(_rLittle, _rGripCurl, rAxis, fingerCurlAnglesDeg);
        ApplyFingerChainCurl(_rThumbChain, _rThumbCurl, new Vector3(0f, 1f, 0f), thumbCurlAnglesDeg);
    }

    private float ComputeButtonCurl(float analogValue, bool isTouched, bool isPressed)
    {
        if (isPressed || analogValue > 0.05f)
            return Mathf.Lerp(touchedCurlAmount, 1f, Mathf.Clamp01(analogValue));
        if (isTouched)
            return touchedCurlAmount;
        return 0f;
    }

    private static void ApplyFingerChainCurl(FingerChain chain, float curl01, Vector3 localAxis, Vector3 maxAnglesDeg)
    {
        if (!chain.Valid)
            return;

        Vector3 axis = localAxis.sqrMagnitude > 0.001f ? localAxis.normalized : Vector3.forward;
        if (chain.A != null)
            chain.A.localRotation = chain.BindA * Quaternion.AngleAxis(maxAnglesDeg.x * curl01, axis);
        if (chain.B != null)
            chain.B.localRotation = chain.BindB * Quaternion.AngleAxis(maxAnglesDeg.y * curl01, axis);
        if (chain.C != null)
            chain.C.localRotation = chain.BindC * Quaternion.AngleAxis(maxAnglesDeg.z * curl01, axis);
    }

    private bool TryApplyOvrBodyTracking()
    {
        if (ovrBody == null || !ovrBody.BodyState.HasValue)
            return false;

        OVRPlugin.BodyState state = ovrBody.BodyState.Value;
        if (state.JointLocations == null || state.JointLocations.Length == 0)
            return false;

        bool isFullBody = ovrBody.ProvidedSkeletonType == OVRPlugin.BodyJointSet.FullBody;

        OVRPlugin.BoneId idLShoulder = isFullBody ? OVRPlugin.BoneId.FullBody_LeftShoulder : OVRPlugin.BoneId.Body_LeftShoulder;
        OVRPlugin.BoneId idLUpper    = isFullBody ? OVRPlugin.BoneId.FullBody_LeftArmUpper : OVRPlugin.BoneId.Body_LeftArmUpper;
        OVRPlugin.BoneId idLLower    = isFullBody ? OVRPlugin.BoneId.FullBody_LeftArmLower : OVRPlugin.BoneId.Body_LeftArmLower;
        OVRPlugin.BoneId idLWrist    = isFullBody ? OVRPlugin.BoneId.FullBody_LeftHandWrist : OVRPlugin.BoneId.Body_LeftHandWrist;

        OVRPlugin.BoneId idRShoulder = isFullBody ? OVRPlugin.BoneId.FullBody_RightShoulder : OVRPlugin.BoneId.Body_RightShoulder;
        OVRPlugin.BoneId idRUpper    = isFullBody ? OVRPlugin.BoneId.FullBody_RightArmUpper : OVRPlugin.BoneId.Body_RightArmUpper;
        OVRPlugin.BoneId idRLower    = isFullBody ? OVRPlugin.BoneId.FullBody_RightArmLower : OVRPlugin.BoneId.Body_RightArmLower;
        OVRPlugin.BoneId idRWrist    = isFullBody ? OVRPlugin.BoneId.FullBody_RightHandWrist : OVRPlugin.BoneId.Body_RightHandWrist;

        Quaternion lWristRot = Quaternion.identity;
        bool hasL = TryGetJointWorld(state, idLUpper, out _dbgLUpper, out _)
                 && TryGetJointWorld(state, idLLower, out _dbgLElbow, out _)
                 && TryGetJointWorld(state, idLWrist, out _dbgLWrist, out lWristRot);

        if (hasL)
        {
            bool hasLCollar = TryGetJointWorld(state, idLShoulder, out _dbgLShoulder, out _);
            MapArmChain(
                _lCollar, _lArm, _lElbow, _lHand,
                _lCollarBindLocal, _lArmBindLocal, _lElbowBindLocal,
                _lUpperBindDirLocal, _lLowerBindDirLocal,
                hasLCollar, _dbgLShoulder, _dbgLUpper, _dbgLElbow, _dbgLWrist,
                lWristRot, _lHandFromControllerRot, leftWristEulerOffset
            );
        }

        Quaternion rWristRot = Quaternion.identity;
        bool hasR = TryGetJointWorld(state, idRUpper, out _dbgRUpper, out _)
                 && TryGetJointWorld(state, idRLower, out _dbgRElbow, out _)
                 && TryGetJointWorld(state, idRWrist, out _dbgRWrist, out rWristRot);

        if (hasR)
        {
            bool hasRCollar = TryGetJointWorld(state, idRShoulder, out _dbgRShoulder, out _);
            MapArmChain(
                _rCollar, _rArm, _rElbow, _rHand,
                _rCollarBindLocal, _rArmBindLocal, _rElbowBindLocal,
                _rUpperBindDirLocal, _rLowerBindDirLocal,
                hasRCollar, _dbgRShoulder, _dbgRUpper, _dbgRElbow, _dbgRWrist,
                rWristRot, _rHandFromControllerRot, rightWristEulerOffset
            );
        }

        return hasL || hasR;
    }

    private bool TryApplyControllerIkFallback()
    {
        bool anyMoved = false;

        Vector3 lLocalPos = _leftPosAction != null ? _leftPosAction.ReadValue<Vector3>() : Vector3.zero;
        Quaternion lLocalRot = _leftRotAction != null ? _leftRotAction.ReadValue<Quaternion>() : Quaternion.identity;
        if (lLocalPos.sqrMagnitude > 0.00001f)
        {
            Vector3 lTargetPos = trackingSpace != null ? trackingSpace.TransformPoint(lLocalPos) : lLocalPos;
            Quaternion lTargetRot = trackingSpace != null ? trackingSpace.rotation * lLocalRot : lLocalRot;
            Vector3 lPoleHint = _lArm.position - transform.right * (0.5f * _worldScale) - transform.up * (0.6f * _worldScale) - transform.forward * (0.4f * _worldScale);

            _dbgLUpper = _lArm.position;
            _dbgLWrist = lTargetPos;
            _dbgLElbow = SolveTwoBoneElbowPosition(_lArm.position, lTargetPos, lPoleHint, _lUpperLen, _lLowerLen);

            MapArmChain(
                null, _lArm, _lElbow, _lHand,
                _lCollarBindLocal, _lArmBindLocal, _lElbowBindLocal,
                _lUpperBindDirLocal, _lLowerBindDirLocal,
                false, Vector3.zero, _dbgLUpper, _dbgLElbow, _dbgLWrist,
                lTargetRot, _lHandFromControllerRot, leftWristEulerOffset
            );
            anyMoved = true;
        }

        Vector3 rLocalPos = _rightPosAction != null ? _rightPosAction.ReadValue<Vector3>() : Vector3.zero;
        Quaternion rLocalRot = _rightRotAction != null ? _rightRotAction.ReadValue<Quaternion>() : Quaternion.identity;
        if (rLocalPos.sqrMagnitude > 0.00001f)
        {
            Vector3 rTargetPos = trackingSpace != null ? trackingSpace.TransformPoint(rLocalPos) : rLocalPos;
            Quaternion rTargetRot = trackingSpace != null ? trackingSpace.rotation * rLocalRot : rLocalRot;
            Vector3 rPoleHint = _rArm.position + transform.right * (0.5f * _worldScale) - transform.up * (0.6f * _worldScale) - transform.forward * (0.4f * _worldScale);

            _dbgRUpper = _rArm.position;
            _dbgRWrist = rTargetPos;
            _dbgRElbow = SolveTwoBoneElbowPosition(_rArm.position, rTargetPos, rPoleHint, _rUpperLen, _rLowerLen);

            MapArmChain(
                null, _rArm, _rElbow, _rHand,
                _rCollarBindLocal, _rArmBindLocal, _rElbowBindLocal,
                _rUpperBindDirLocal, _rLowerBindDirLocal,
                false, Vector3.zero, _dbgRUpper, _dbgRElbow, _dbgRWrist,
                rTargetRot, _rHandFromControllerRot, rightWristEulerOffset
            );
            anyMoved = true;
        }

        return anyMoved;
    }

    private static Vector3 SolveTwoBoneElbowPosition(
        Vector3 shoulderPos, Vector3 wristTargetPos, Vector3 poleHintPos,
        float upperLen, float lowerLen)
    {
        Vector3 toTarget = wristTargetPos - shoulderPos;
        float dist = toTarget.magnitude;
        float maxReach = Mathf.Max(0.0001f, (upperLen + lowerLen) * 0.999f);
        float minReach = Mathf.Abs(upperLen - lowerLen) + 0.001f;
        float clampedDist = Mathf.Clamp(dist, minReach, maxReach);

        Vector3 dir = dist > 0.0001f ? toTarget / dist : Vector3.down;

        float cosAngle = (upperLen * upperLen + clampedDist * clampedDist - lowerLen * lowerLen) / (2f * upperLen * clampedDist);
        cosAngle = Mathf.Clamp(cosAngle, -1f, 1f);
        float sinAngle = Mathf.Sqrt(Mathf.Max(0f, 1f - cosAngle * cosAngle));

        Vector3 poleDir = poleHintPos - shoulderPos;
        Vector3 bendAxis = poleDir - Vector3.Dot(poleDir, dir) * dir;
        if (bendAxis.sqrMagnitude < 0.00001f)
            bendAxis = Vector3.Cross(dir, Vector3.up);
        bendAxis.Normalize();

        return shoulderPos + dir * (upperLen * cosAngle) + bendAxis * (upperLen * sinAngle);
    }

    private void MapArmChain(
        Transform collar, Transform upperArm, Transform elbow, Transform hand,
        Quaternion collarBindLocal, Quaternion upperBindLocal, Quaternion elbowBindLocal,
        Vector3 upperBindDirLocal, Vector3 lowerBindDirLocal,
        bool hasCollarJoint, Vector3 trackedCollarPos, Vector3 trackedUpperPos, Vector3 trackedElbowPos, Vector3 trackedWristPos,
        Quaternion trackedWristWorldRot, Quaternion handAlignmentOffset, Vector3 wristEulerOffset)
    {
        float blend = armRotationSmoothing > 0.001f
            ? 1f - Mathf.Exp(-Time.deltaTime / Mathf.Max(0.001f, armRotationSmoothing))
            : 1f;

        if (collar != null && hasCollarJoint && collarWeight > 0.001f)
        {
            collar.localRotation = collarBindLocal;
            Vector3 currentCollarDir = (upperArm.position - collar.position).normalized;
            Vector3 targetCollarDir = (trackedUpperPos - trackedCollarPos).normalized;
            if (currentCollarDir.sqrMagnitude > 0.001f && targetCollarDir.sqrMagnitude > 0.001f)
            {
                Quaternion delta = Quaternion.FromToRotation(currentCollarDir, targetCollarDir);
                Quaternion targetWorld = Quaternion.Slerp(collar.rotation, delta * collar.rotation, collarWeight);
                collar.rotation = Quaternion.Slerp(collar.rotation, targetWorld, blend);
            }
        }

        Vector3 targetUpperDir = (trackedElbowPos - trackedUpperPos).normalized;
        if (targetUpperDir.sqrMagnitude > 0.001f)
        {
            Quaternion prevRot = upperArm.rotation;
            upperArm.localRotation = upperBindLocal;
            Vector3 curUpperDir = upperArm.TransformDirection(upperBindDirLocal).normalized;
            Quaternion targetWorld = Quaternion.FromToRotation(curUpperDir, targetUpperDir) * upperArm.rotation;
            upperArm.rotation = Quaternion.Slerp(prevRot, targetWorld, blend);
        }

        Vector3 targetLowerDir = (trackedWristPos - trackedElbowPos).normalized;
        if (targetLowerDir.sqrMagnitude > 0.001f)
        {
            Quaternion prevRot = elbow.rotation;
            elbow.localRotation = elbowBindLocal;
            Vector3 curLowerDir = elbow.TransformDirection(lowerBindDirLocal).normalized;
            Quaternion targetWorld = Quaternion.FromToRotation(curLowerDir, targetLowerDir) * elbow.rotation;
            elbow.rotation = Quaternion.Slerp(prevRot, targetWorld, blend);
        }

        if (hand != null)
        {
            // Pitch fingers away from the thumb-side (+X in standard controller frame) before mapping into Sukuna's hand bone axes
            Quaternion pitchCorrection = Quaternion.Euler(wristPitchAwayFromThumb, 0f, 0f);
            Quaternion targetHandWorld = trackedWristWorldRot * pitchCorrection * handAlignmentOffset * Quaternion.Euler(wristEulerOffset);
            hand.rotation = Quaternion.Slerp(hand.rotation, targetHandWorld, blend);
        }
    }

    private bool TryGetJointWorld(
        OVRPlugin.BodyState state,
        OVRPlugin.BoneId jointId,
        out Vector3 worldPos,
        out Quaternion worldRot)
    {
        int idx = (int)jointId;
        if (idx < 0 || idx >= state.JointLocations.Length)
        {
            worldPos = Vector3.zero;
            worldRot = Quaternion.identity;
            return false;
        }

        OVRPlugin.BodyJointLocation loc = state.JointLocations[idx];
        bool posValid = (loc.LocationFlags & OVRPlugin.SpaceLocationFlags.PositionValid) != 0;
        bool oriValid = (loc.LocationFlags & OVRPlugin.SpaceLocationFlags.OrientationValid) != 0;
        if (!posValid)
        {
            worldPos = Vector3.zero;
            worldRot = Quaternion.identity;
            return false;
        }

        OVRPlugin.Vector3f p = loc.Pose.Position;
        OVRPlugin.Quatf q = loc.Pose.Orientation;
        Vector3 localPos = new Vector3(p.x, p.y, -p.z);
        Quaternion localRot = oriValid ? new Quaternion(-q.x, -q.y, q.z, q.w) : Quaternion.identity;

        if (trackingSpace != null)
        {
            worldPos = trackingSpace.TransformPoint(localPos);
            worldRot = trackingSpace.rotation * localRot;
        }
        else
        {
            worldPos = localPos;
            worldRot = localRot;
        }
        return true;
    }

    private void OnDrawGizmosSelected()
    {
        if (!drawTrackedJointGizmos || !_hasValidFrame)
            return;

        float r = 0.03f * _worldScale;
        Gizmos.color = Color.cyan;
        Gizmos.DrawSphere(_dbgLUpper, r);
        Gizmos.DrawSphere(_dbgLElbow, r);
        Gizmos.DrawSphere(_dbgLWrist, r);
        Gizmos.DrawLine(_dbgLUpper, _dbgLElbow);
        Gizmos.DrawLine(_dbgLElbow, _dbgLWrist);

        Gizmos.color = Color.magenta;
        Gizmos.DrawSphere(_dbgRUpper, r);
        Gizmos.DrawSphere(_dbgRElbow, r);
        Gizmos.DrawSphere(_dbgRWrist, r);
        Gizmos.DrawLine(_dbgRUpper, _dbgRElbow);
        Gizmos.DrawLine(_dbgRElbow, _dbgRWrist);
    }
}
