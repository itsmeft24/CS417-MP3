using System;
using UnityEngine;

/// <summary>
/// Sukuna-specific gesture recognizer extending PlayerGestureRecognizer:
///  - Shares Fist detection, OpenXR input polling, and optional elbow HUD with all playable characters.
///  - Adds Sukuna-only techniques: Malevolent Shrine (Domain Expansion mudra) and Dismantle + wrist flicks.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(50)]
public class SukunaGestureRecognizer : PlayerGestureRecognizer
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

    [Header("Malevolent Shrine (Mudra) Thresholds")]
    public float knuckleTouchDistanceMeters = 0.13f;
    public float indexTipTouchDistanceMeters = 0.13f;
    public float thumbTouchDistanceMeters = 0.13f;
    [Range(-1f, 1f)] public float minInwardAlignment = -0.1f;

    [Header("Dismantle Wrist Flick Detection")]
    public float flickSpeedThreshold = 3.2f;
    public float flickCooldown = 0.25f;
    public float flickDisplayDuration = 0.75f;

    [Header("Live Output (Read-Only)")]
    public HandGestureState leftHandState = HandGestureState.None;
    public FlickDirection leftFlickState = FlickDirection.None;
    public HandGestureState rightHandState = HandGestureState.None;
    public FlickDirection rightFlickState = FlickDirection.None;

    public event Action<bool, FlickDirection> OnDismantleFlick;
    public event Action OnMalevolentShrineCast;

    private bool _wasMalevolentShrine;

    [Header("Mentor Warnings")]
    [Tooltip("Seconds a locked Dismantle/Cleave sign must be held before the mentor warns (avoids false alarms while forming a fist).")]
    public float lockedSignHoldSeconds = 0.4f;

    private struct LockedSign
    {
        public float Held;
        public bool Reported;
    }

    private LockedSign _leftLockedSign;
    private LockedSign _rightLockedSign;
    private bool _warnedShrine;

    private Transform _lMiddleKnuckle, _rMiddleKnuckle;
    private Transform _lIndexTip, _rIndexTip;
    private Transform _lThumbTip, _rThumbTip;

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

    protected override void ResolveSkeletonBones()
    {
        base.ResolveSkeletonBones();

        _lMiddleKnuckle = FindBone("L_middlefinger_A", "L_hand");
        _rMiddleKnuckle = FindBone("R_middlefinger_A", "R_hand");

        _lIndexTip = FindBone("L_indexfinger_C_end", "L_indexfinger_C");
        _rIndexTip = FindBone("R_indexfinger_C_end", "R_indexfinger_C");

        _lThumbTip = FindBone("L_thumbfinger_C_end", "L_thumbfinger_C");
        _rThumbTip = FindBone("R_thumbfinger_C_end", "R_thumbfinger_C");
    }

    protected override void EvaluateGestures()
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

        // 1. Malevolent Shrine (Sukuna-only Domain Expansion mudra — requires BOTH hands)
        bool mudraInputsOk =
            lGrip && rGrip &&
            !lTrigTouched && !lTrigPressed &&
            !rTrigTouched && !rTrigPressed &&
            !lFacePressed && !lFaceOrStickTouched &&
            !rFacePressed && !rFaceOrStickTouched;

        bool shrineSign = mudraInputsOk && CheckMalevolentShrineGeometry();
        if (Stats != null && Stats.CanCastDomain && shrineSign)
        {
            // Casting spends the whole Combo meter, so the sign is still held next frame with an empty meter.
            // Mark this attempt as handled so no "combo not full" warning fires until the sign is released.
            _warnedShrine = true;
            leftHandState = HandGestureState.MalevolentShrine;
            rightHandState = HandGestureState.MalevolentShrine;
            SetFistStates(false, false);
            _leftFlick.Reset();
            _rightFlick.Reset();
            leftFlickState = FlickDirection.None;
            rightFlickState = FlickDirection.None;

            if (!_wasMalevolentShrine)
            {
                _wasMalevolentShrine = true;
                OnMalevolentShrineCast?.Invoke();
            }
            return;
        }
        _wasMalevolentShrine = false;

        // Shrine sign made but the domain is locked or the Combo meter isn't full -> mentor warning (once per attempt)
        if (shrineSign && Stats != null)
        {
            if (!_warnedShrine)
            {
                _warnedShrine = true;
                TechniqueWarnings.ReportDomainBlocked(Stats, "Malevolent Shrine");
            }
        }
        else
        {
            _warnedShrine = false;
        }

        // 2. Per-hand states (shared Fist + Sukuna-only Dismantle)
        leftHandState = EvaluateSingleHandState(lGrip, lTrigPressed, lFacePressed, Stats != null && Stats.HasSecondTechnique);
        rightHandState = EvaluateSingleHandState(rGrip, rTrigPressed, rFacePressed, Stats != null && Stats.HasFirstTechnique);
        SetFistStates(leftHandState == HandGestureState.Fist, rightHandState == HandGestureState.Fist);

        // Dismantle/Cleave sign (grip + face button, trigger off) held without knowing the technique -> mentor warning
        UpdateLockedSign(ref _leftLockedSign,
            lGrip && !lTrigPressed && lFacePressed && Stats != null && !Stats.HasSecondTechnique,
            "Cleave", PlayerStats.SecondTechniqueExperience);
        UpdateLockedSign(ref _rightLockedSign,
            rGrip && !rTrigPressed && rFacePressed && Stats != null && !Stats.HasFirstTechnique,
            "Dismantle", PlayerStats.FirstTechniqueExperience);

        // 3. Sukuna-only Dismantle wrist flicks
        leftFlickState = UpdateHandFlick(true, leftHandState, _lHand, new Vector3(-1f, 0f, 0f), ref _leftFlick);
        rightFlickState = UpdateHandFlick(false, rightHandState, _rHand, new Vector3(1f, 0f, 0f), ref _rightFlick);
    }

    private void UpdateLockedSign(ref LockedSign sign, bool lockedSignHeld, string technique, int requiredExp)
    {
        if (!lockedSignHeld)
        {
            sign.Held = 0f;
            sign.Reported = false;
            return;
        }

        sign.Held += Time.deltaTime;
        if (!sign.Reported && sign.Held >= lockedSignHoldSeconds)
        {
            sign.Reported = true;
            TechniqueWarnings.ReportNotLearned(Stats, technique, requiredExp);
        }
    }

    private static HandGestureState EvaluateSingleHandState(bool gripPressed, bool triggerPressed, bool facePressed, bool techniqueUnlocked)
    {
        if (facePressed && triggerPressed && gripPressed)
            return HandGestureState.Fist;

        if (techniqueUnlocked && gripPressed && !triggerPressed && facePressed)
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

        if (knuckleDist > knuckleTouchDistanceMeters * _worldScale ||
            indexDist > indexTipTouchDistanceMeters * _worldScale ||
            thumbDist > thumbTouchDistanceMeters * _worldScale)
        {
            return false;
        }

        Vector3 lToR = (_rHand.position - _lHand.position).normalized;
        Vector3 lFingersDir = (_lIndexTip.position - _lHand.position).normalized;
        Vector3 rFingersDir = (_rIndexTip.position - _rHand.position).normalized;

        return Vector3.Dot(lFingersDir, lToR) >= minInwardAlignment &&
               Vector3.Dot(rFingersDir, -lToR) >= minInwardAlignment;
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

    protected override string FormatHudText()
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
}
