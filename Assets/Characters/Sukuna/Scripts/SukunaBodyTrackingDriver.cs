using System;
using UnityEngine;
using UnityEngine.Android;

/// <summary>
/// Maps Meta Quest 3 Native Inside-Out Body Tracking (OVRBody / XR_FB_body_tracking)
/// shoulders, elbows, and wrists directly onto Sukuna's original skeleton in LateUpdate,
/// and hides non-arm/hand meshes by default for clean first-person VR rendering.
/// </summary>
[DisallowMultipleComponent]
public class SukunaBodyTrackingDriver : MonoBehaviour
{
    private const string BodyTrackingPermission = "com.oculus.permission.BODY_TRACKING";

    [Header("XR & Body Tracking References")]
    [Tooltip("OVRBody component providing Quest 3 Inside-Out Body Tracking joints. Auto-discovered if left empty.")]
    public OVRBody ovrBody;

    [Tooltip("Tracking space Transform (typically XR Origin's Camera Offset). Used to convert OVR tracking-space joints to world space.")]
    public Transform trackingSpace;

    [Tooltip("XR Main Camera Transform used to align Sukuna's body yaw and position under the player's head.")]
    public Transform xrCamera;

    [Tooltip("Optional SukunaRigController for bone lookup. Auto-discovered on this GameObject if left empty.")]
    public SukunaRigController rigController;

    [Header("First-Person Mesh Isolation")]
    [Tooltip("Hide all SkinnedMeshRenderers except Sukuna's isolated arms and hands so the XR camera never clips into his head/torso.")]
    public bool hideNonArmMeshes = true;

    [Tooltip("Substrings identifying meshes to KEEP visible when hideNonArmMeshes is enabled.")]
    public string[] visibleMeshKeywords = { "_Arms", "_Hands" };

    [Header("Body Alignment to XR Camera")]
    [Tooltip("Move and rotate Sukuna's root horizontally to stay anchored beneath the XR Camera.")]
    public bool followCameraXZAndYaw = true;

    [Tooltip("Vertical offset from the XR Camera down to Sukuna's root/feet (adjust if Sukuna's shoulders sit too high or low).")]
    public Vector3 headToRootOffset = new Vector3(0f, -1.62f, -0.08f);

    [Header("Arm Tracking Tuning")]
    [Range(0f, 1f)] public float collarWeight = 0.45f;
    [Range(0f, 1f)] public float armRotationSmoothing = 0.0f;
    [Tooltip("Optional Euler tweak applied to Left Hand wrist orientation (degrees).")]
    public Vector3 leftWristEulerOffset = Vector3.zero;
    [Tooltip("Optional Euler tweak applied to Right Hand wrist orientation (degrees).")]
    public Vector3 rightWristEulerOffset = Vector3.zero;

    [Header("Debug")]
    public bool drawTrackedJointGizmos = true;

    // Cached Sukuna skeleton bones
    private Transform _chest;
    private Transform _head;

    private Transform _lCollar, _lArm, _lElbow, _lHand, _lMiddle;
    private Transform _rCollar, _rArm, _rElbow, _rHand, _rMiddle;

    // Bind-pose cached directions/rotations in character-root space
    private Quaternion _lCollarBindLocal, _lArmBindLocal, _lElbowBindLocal, _lHandBindLocal;
    private Quaternion _rCollarBindLocal, _rArmBindLocal, _rElbowBindLocal, _rHandBindLocal;

    private Vector3 _lUpperBindDirLocal, _lLowerBindDirLocal, _lHandBindDirLocal;
    private Vector3 _rUpperBindDirLocal, _rLowerBindDirLocal, _rHandBindDirLocal;

    private Quaternion _lHandBindRelToRoot, _rHandBindRelToRoot;
    private bool _bindPoseCaptured;

    // Last tracked joint positions for Gizmo visualization
    private Vector3 _dbgLShoulder, _dbgLUpper, _dbgLElbow, _dbgLWrist;
    private Vector3 _dbgRShoulder, _dbgRUpper, _dbgRElbow, _dbgRWrist;
    private bool _hasValidFrame;

    private void Awake()
    {
        if (rigController == null)
            rigController = GetComponent<SukunaRigController>();

        if (ovrBody == null)
            ovrBody = FindFirstObjectByType<OVRBody>();

        if (xrCamera == null && Camera.main != null)
            xrCamera = Camera.main.transform;

        if (trackingSpace == null && xrCamera != null)
            trackingSpace = xrCamera.parent != null ? xrCamera.parent : xrCamera;

        // Request Quest 3 High-Fidelity Inside-Out Upper Body Tracking
        try
        {
            OVRBody.SetRequestedJointSet(OVRPlugin.BodyJointSet.UpperBody);
            OVRBody.Fidelity = OVRPlugin.BodyTrackingFidelity2.High;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[SukunaBodyTrackingDriver] Could not configure OVRBody joint set/fidelity (expected outside Quest runtime): {ex.Message}");
        }

        ResolveBonesAndCaptureBindPose();
        ApplyMeshVisibility();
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

    /// <summary>
    /// Shows only the arm/hand meshes when hideNonArmMeshes is true; shows all meshes when false.
    /// </summary>
    public void ApplyMeshVisibility()
    {
        SkinnedMeshRenderer[] renderers = GetComponentsInChildren<SkinnedMeshRenderer>(true);
        foreach (SkinnedMeshRenderer smr in renderers)
        {
            if (smr == null) continue;

            if (!hideNonArmMeshes)
            {
                smr.enabled = true;
                continue;
            }

            bool keepVisible = false;
            if (visibleMeshKeywords != null)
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

    private void ResolveBonesAndCaptureBindPose()
    {
        _chest = FindBone("chest", HumanBodyBones.UpperChest);
        _head = FindBone("head", HumanBodyBones.Head);

        _lCollar = FindBone("L_collar", HumanBodyBones.LeftShoulder);
        _lArm = FindBone("L_arm", HumanBodyBones.LeftUpperArm);
        _lElbow = FindBone("L_elbow", HumanBodyBones.LeftLowerArm);
        _lHand = FindBone("L_hand", HumanBodyBones.LeftHand);
        _lMiddle = FindBone("L_middlefinger_A", HumanBodyBones.LeftMiddleProximal);

        _rCollar = FindBone("R_collar", HumanBodyBones.RightShoulder);
        _rArm = FindBone("R_arm", HumanBodyBones.RightUpperArm);
        _rElbow = FindBone("R_elbow", HumanBodyBones.RightLowerArm);
        _rHand = FindBone("R_hand", HumanBodyBones.RightHand);
        _rMiddle = FindBone("R_middlefinger_A", HumanBodyBones.RightMiddleProximal);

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

        // Capture bind-pose bone axis directions in each bone's own local space
        _lUpperBindDirLocal = _lArm.InverseTransformDirection((_lElbow.position - _lArm.position).normalized).normalized;
        _lLowerBindDirLocal = _lElbow.InverseTransformDirection((_lHand.position - _lElbow.position).normalized).normalized;
        _lHandBindDirLocal = _lMiddle != null
            ? _lHand.InverseTransformDirection((_lMiddle.position - _lHand.position).normalized).normalized
            : _lLowerBindDirLocal;

        _rUpperBindDirLocal = _rArm.InverseTransformDirection((_rElbow.position - _rArm.position).normalized).normalized;
        _rLowerBindDirLocal = _rElbow.InverseTransformDirection((_rHand.position - _rElbow.position).normalized).normalized;
        _rHandBindDirLocal = _rMiddle != null
            ? _rHand.InverseTransformDirection((_rMiddle.position - _rHand.position).normalized).normalized
            : _rLowerBindDirLocal;

        _lHandBindRelToRoot = Quaternion.Inverse(transform.rotation) * _lHand.rotation;
        _rHandBindRelToRoot = Quaternion.Inverse(transform.rotation) * _rHand.rotation;

        _bindPoseCaptured = true;
    }

    private void LateUpdate()
    {
        if (!_bindPoseCaptured)
            return;

        // 1. Align Sukuna's body horizontally beneath the XR Camera
        if (followCameraXZAndYaw && xrCamera != null)
        {
            Vector3 camFwd = xrCamera.forward;
            camFwd.y = 0f;
            if (camFwd.sqrMagnitude > 0.0001f)
            {
                Quaternion targetYaw = Quaternion.LookRotation(camFwd.normalized, Vector3.up);
                transform.rotation = targetYaw;
                transform.position = xrCamera.position + targetYaw * headToRootOffset;
            }
        }

        // 2. Read Meta Quest 3 Inside-Out Body Tracking joints
        if (ovrBody == null || !ovrBody.BodyState.HasValue)
        {
            _hasValidFrame = false;
            return;
        }

        OVRPlugin.BodyState state = ovrBody.BodyState.Value;
        if (state.JointLocations == null || state.JointLocations.Length == 0)
        {
            _hasValidFrame = false;
            return;
        }

        bool isFullBody = ovrBody.ProvidedSkeletonType == OVRPlugin.BodyJointSet.FullBody;

        OVRPlugin.BodyJointId idLShoulder = isFullBody ? OVRPlugin.BodyJointId.FullBody_LeftShoulder : OVRPlugin.BodyJointId.Body_LeftShoulder;
        OVRPlugin.BodyJointId idLUpper    = isFullBody ? OVRPlugin.BodyJointId.FullBody_LeftArmUpper : OVRPlugin.BodyJointId.Body_LeftArmUpper;
        OVRPlugin.BodyJointId idLLower    = isFullBody ? OVRPlugin.BodyJointId.FullBody_LeftArmLower : OVRPlugin.BodyJointId.Body_LeftArmLower;
        OVRPlugin.BodyJointId idLWrist    = isFullBody ? OVRPlugin.BodyJointId.FullBody_LeftHandWrist : OVRPlugin.BodyJointId.Body_LeftHandWrist;

        OVRPlugin.BodyJointId idRShoulder = isFullBody ? OVRPlugin.BodyJointId.FullBody_RightShoulder : OVRPlugin.BodyJointId.Body_RightShoulder;
        OVRPlugin.BodyJointId idRUpper    = isFullBody ? OVRPlugin.BodyJointId.FullBody_RightArmUpper : OVRPlugin.BodyJointId.Body_RightArmUpper;
        OVRPlugin.BodyJointId idRLower    = isFullBody ? OVRPlugin.BodyJointId.FullBody_RightArmLower : OVRPlugin.BodyJointId.Body_RightArmLower;
        OVRPlugin.BodyJointId idRWrist    = isFullBody ? OVRPlugin.BodyJointId.FullBody_RightHandWrist : OVRPlugin.BodyJointId.Body_RightHandWrist;

        // Left Arm (Shoulder -> UpperArm -> Elbow -> Wrist)
        bool hasL = TryGetJointWorld(state, idLUpper, out _dbgLUpper, out Quaternion lUpperRot)
                 && TryGetJointWorld(state, idLLower, out _dbgLElbow, out Quaternion lLowerRot)
                 && TryGetJointWorld(state, idLWrist, out _dbgLWrist, out Quaternion lWristRot);

        if (hasL)
        {
            bool hasLCollar = TryGetJointWorld(state, idLShoulder, out _dbgLShoulder, out _);
            MapArmChain(
                _lCollar, _lArm, _lElbow, _lHand,
                _lCollarBindLocal, _lArmBindLocal, _lElbowBindLocal,
                _lUpperBindDirLocal, _lLowerBindDirLocal,
                hasLCollar, _dbgLShoulder, _dbgLUpper, _dbgLElbow, _dbgLWrist,
                lWristRot, _lHandBindRelToRoot, leftWristEulerOffset
            );
        }

        // Right Arm (Shoulder -> UpperArm -> Elbow -> Wrist)
        bool hasR = TryGetJointWorld(state, idRUpper, out _dbgRUpper, out Quaternion rUpperRot)
                 && TryGetJointWorld(state, idRLower, out _dbgRElbow, out Quaternion rLowerRot)
                 && TryGetJointWorld(state, idRWrist, out _dbgRWrist, out Quaternion rWristRot);

        if (hasR)
        {
            bool hasRCollar = TryGetJointWorld(state, idRShoulder, out _dbgRShoulder, out _);
            MapArmChain(
                _rCollar, _rArm, _rElbow, _rHand,
                _rCollarBindLocal, _rArmBindLocal, _rElbowBindLocal,
                _rUpperBindDirLocal, _rLowerBindDirLocal,
                hasRCollar, _dbgRShoulder, _dbgRUpper, _dbgRElbow, _dbgRWrist,
                rWristRot, _rHandBindRelToRoot, rightWristEulerOffset
            );
        }

        _hasValidFrame = hasL || hasR;
    }

    private void MapArmChain(
        Transform collar, Transform upperArm, Transform elbow, Transform hand,
        Quaternion collarBindLocal, Quaternion upperBindLocal, Quaternion elbowBindLocal,
        Vector3 upperBindDirLocal, Vector3 lowerBindDirLocal,
        bool hasCollarJoint, Vector3 trackedCollarPos, Vector3 trackedUpperPos, Vector3 trackedElbowPos, Vector3 trackedWristPos,
        Quaternion trackedWristWorldRot, Quaternion handBindRelToRoot, Vector3 wristEulerOffset)
    {
        float blend = armRotationSmoothing > 0.001f
            ? 1f - Mathf.Exp(-Time.deltaTime / Mathf.Max(0.001f, armRotationSmoothing))
            : 1f;

        // 1. Collar / Clavicle (subtle shoulder shrug/reach)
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

        // 2. Upper Arm (Shoulder -> Elbow direction)
        Vector3 targetUpperDir = (trackedElbowPos - trackedUpperPos).normalized;
        if (targetUpperDir.sqrMagnitude > 0.001f)
        {
            Quaternion prevRot = upperArm.rotation;
            upperArm.localRotation = upperBindLocal;
            Vector3 curUpperDir = upperArm.TransformDirection(upperBindDirLocal).normalized;
            Quaternion targetWorld = Quaternion.FromToRotation(curUpperDir, targetUpperDir) * upperArm.rotation;
            upperArm.rotation = Quaternion.Slerp(prevRot, targetWorld, blend);
        }

        // 3. Lower Arm / Elbow (Elbow -> Wrist direction)
        Vector3 targetLowerDir = (trackedWristPos - trackedElbowPos).normalized;
        if (targetLowerDir.sqrMagnitude > 0.001f)
        {
            Quaternion prevRot = elbow.rotation;
            elbow.localRotation = elbowBindLocal;
            Vector3 curLowerDir = elbow.TransformDirection(lowerBindDirLocal).normalized;
            Quaternion targetWorld = Quaternion.FromToRotation(curLowerDir, targetLowerDir) * elbow.rotation;
            elbow.rotation = Quaternion.Slerp(prevRot, targetWorld, blend);
        }

        // 4. Wrist / Hand orientation
        if (hand != null)
        {
            Quaternion targetHandWorld = trackedWristWorldRot * Quaternion.Euler(wristEulerOffset);
            hand.rotation = Quaternion.Slerp(hand.rotation, targetHandWorld, blend);
        }
    }

    private bool TryGetJointWorld(
        OVRPlugin.BodyState state,
        OVRPlugin.BodyJointId jointId,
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

        // Convert OVR right-handed (Z-flipped) pose into Unity left-handed tracking space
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

        Gizmos.color = Color.cyan;
        Gizmos.DrawSphere(_dbgLUpper, 0.03f);
        Gizmos.DrawSphere(_dbgLElbow, 0.03f);
        Gizmos.DrawSphere(_dbgLWrist, 0.03f);
        Gizmos.DrawLine(_dbgLUpper, _dbgLElbow);
        Gizmos.DrawLine(_dbgLElbow, _dbgLWrist);

        Gizmos.color = Color.magenta;
        Gizmos.DrawSphere(_dbgRUpper, 0.03f);
        Gizmos.DrawSphere(_dbgRElbow, 0.03f);
        Gizmos.DrawSphere(_dbgRWrist, 0.03f);
        Gizmos.DrawLine(_dbgRUpper, _dbgRElbow);
        Gizmos.DrawLine(_dbgRElbow, _dbgRWrist);
    }
}
