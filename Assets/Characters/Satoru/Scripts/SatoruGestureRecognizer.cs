using System;
using UnityEngine;

/// <summary>
/// Gojo Satoru-specific gesture recognizer extending PlayerGestureRecognizer:
///  - Shares Fist detection, OpenXR input polling, and optional elbow HUD with all playable characters.
///  - Adds Limitless gestures: grip pressed with face buttons and thumbstick untouched + upward wrist flick:
///      * Right hand upward flick -> Cursed Technique Lapse: Blue
///      * Left hand upward flick  -> Cursed Technique Reversal: Red
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(50)]
public class SatoruGestureRecognizer : PlayerGestureRecognizer
{
    public enum HandGestureState
    {
        None,
        Fist,
        LimitlessReady,
        UnlimitedVoid
    }

    [Header("Limitless Upward Wrist Flick Detection")]
    [Tooltip("Minimum upward angular speed of the hand forward axis (rad/sec) to trigger Blue/Red.")]
    public float flickSpeedThreshold = 3.0f;
    public float flickCooldown = 0.35f;
    public float flickDisplayDuration = 0.75f;

    [Header("Unlimited Void (Domain Expansion) Thresholds")]
    [Tooltip("Maximum distance below eye/camera height (meters) that the right hand can be and still count as raised.")]
    public float unlimitedVoidMaxBelowEyeMeters = 0.28f;
    [Tooltip("Minimum upward alignment (dot with world Up) of the right index finger pointing up.")]
    [Range(-1f, 1f)] public float unlimitedVoidMinUpDot = 0.25f;

    [Header("Live Output (Read-Only)")]
    public HandGestureState leftHandState = HandGestureState.None;
    public HandGestureState rightHandState = HandGestureState.None;
    public string leftLastTechnique = "None";
    public string rightLastTechnique = "None";

    /// <summary>Fired when Satoru flicks his right wrist upward in LimitlessReady state.</summary>
    public event Action OnBlueFlick;

    /// <summary>Fired when Satoru flicks his left wrist upward in LimitlessReady state.</summary>
    public event Action OnRedFlick;

    /// <summary>Fired when Satoru performs the Unlimited Void Domain Expansion gesture with his right hand.</summary>
    public event Action OnUnlimitedVoidCast;

    private Transform _rIndexTip;
    private bool _wasUnlimitedVoid;
    private bool _warnedUnlimitedVoid;

    private struct UpFlickTracker
    {
        public Vector3 PrevForward;
        public bool HasPrev;
        public float CooldownTimer;
        public float DisplayTimer;
        public string LastLabel;

        public void Reset()
        {
            HasPrev = false;
            CooldownTimer = 0f;
            DisplayTimer = 0f;
            LastLabel = "None";
        }
    }

    private UpFlickTracker _leftFlick;
    private UpFlickTracker _rightFlick;

    protected override void ResolveSkeletonBones()
    {
        base.ResolveSkeletonBones();
        _rIndexTip = FindBone("R_indexfinger_C_end", "R_indexfinger_C");
    }

    protected override void EvaluateGestures()
    {
        bool lGrip = IsGripPressed(_leftIn);
        bool rGrip = IsGripPressed(_rightIn);
        bool lTrig = IsTriggerPressed(_leftIn);
        bool rTrig = IsTriggerPressed(_rightIn);
        bool rTrigTouched = IsTriggerTouched(_rightIn);
        bool lFace = IsFacePressed(_leftIn);
        bool rFace = IsFacePressed(_rightIn);
        bool lTouch = IsFaceOrStickTouched(_leftIn);
        bool rTouch = IsFaceOrStickTouched(_rightIn);
        bool rStickTouched = IsStickTouched(_rightIn);

        leftHandState = EvaluateHandState(lGrip, lTrig, lFace, lTouch, Stats != null && Stats.HasFirstTechnique);
        // Red's ready pose while Red is still locked: a flick from it triggers a mentor warning instead of a cast.
        bool leftLocked = Stats != null && !Stats.HasFirstTechnique &&
            EvaluateHandState(lGrip, lTrig, lFace, lTouch, true) == HandGestureState.LimitlessReady;

        // Unlimited Void: right hand raised up, grip pressed, trigger NOT touched, right stick touched (index finger pointing up)
        bool voidSign =
            rGrip &&
            !rTrig && !rTrigTouched &&
            rStickTouched &&
            CheckRightHandRaisedPointingUp();
        bool isUnlimitedVoid = Stats != null && Stats.CanCastDomain && voidSign;

        // Void sign made but the domain is locked or the Combo meter isn't full -> mentor warning (once per attempt).
        // A successful cast empties the Combo meter while the sign is still held, so it counts as handled
        // until the sign is released (prevents a bogus "combo not full" warning right after casting).
        if (isUnlimitedVoid)
        {
            _warnedUnlimitedVoid = true;
        }
        else if (voidSign && Stats != null)
        {
            if (!_warnedUnlimitedVoid)
            {
                _warnedUnlimitedVoid = true;
                TechniqueWarnings.ReportDomainBlocked(Stats, "Unlimited Void");
            }
        }
        else
        {
            _warnedUnlimitedVoid = false;
        }

        if (isUnlimitedVoid)
        {
            rightHandState = HandGestureState.UnlimitedVoid;
            rightLastTechnique = "Unlimited Void";
            _rightFlick.Reset();
            if (!_wasUnlimitedVoid)
            {
                _wasUnlimitedVoid = true;
                OnUnlimitedVoidCast?.Invoke();
            }
        }
        else
        {
            _wasUnlimitedVoid = false;
            rightHandState = EvaluateHandState(rGrip, rTrig, rFace, rTouch, Stats != null && Stats.HasSecondTechnique);
            bool rightLocked = Stats != null && !Stats.HasSecondTechnique &&
                EvaluateHandState(rGrip, rTrig, rFace, rTouch, true) == HandGestureState.LimitlessReady;
            rightLastTechnique = UpdateUpwardFlick(false, rightLocked ? HandGestureState.LimitlessReady : rightHandState,
                _rHand, new Vector3(1f, 0f, 0f), ref _rightFlick, rightLocked);
        }

        SetFistStates(leftHandState == HandGestureState.Fist, rightHandState == HandGestureState.Fist);

        // Left hand upward flick -> Red
        leftLastTechnique = UpdateUpwardFlick(true, leftLocked ? HandGestureState.LimitlessReady : leftHandState,
            _lHand, new Vector3(-1f, 0f, 0f), ref _leftFlick, leftLocked);
    }

    private bool CheckRightHandRaisedPointingUp()
    {
        if (_rHand == null || xrCamera == null)
            return false;

        // Right hand must be raised up near/above shoulder-to-eye level
        float minY = xrCamera.position.y - unlimitedVoidMaxBelowEyeMeters * _worldScale;
        if (_rHand.position.y < minY)
            return false;

        // Check index finger pointing roughly upward
        Vector3 fingerDir = _rIndexTip != null
            ? (_rIndexTip.position - _rHand.position).normalized
            : _rHand.TransformDirection(Vector3.right).normalized;

        return Vector3.Dot(fingerDir, Vector3.up) >= unlimitedVoidMinUpDot;
    }

    private static HandGestureState EvaluateHandState(bool gripPressed, bool triggerPressed, bool facePressed, bool faceOrStickTouched, bool techniqueUnlocked)
    {
        if (facePressed && triggerPressed && gripPressed)
            return HandGestureState.Fist;

        // Grip pressed, buttons and thumbstick not touched
        if (techniqueUnlocked && gripPressed && !facePressed && !faceOrStickTouched)
            return HandGestureState.LimitlessReady;

        return HandGestureState.None;
    }

    private string UpdateUpwardFlick(
        bool isLeftHand,
        HandGestureState state,
        Transform handBone,
        Vector3 localFingerForwardAxis,
        ref UpFlickTracker tracker,
        bool locked = false)
    {
        if (state != HandGestureState.LimitlessReady || handBone == null)
        {
            tracker.Reset();
            return "None";
        }

        float dt = Time.deltaTime;
        if (dt <= 0.00001f)
            return string.IsNullOrEmpty(tracker.LastLabel) ? "None" : tracker.LastLabel;

        if (tracker.CooldownTimer > 0f)
            tracker.CooldownTimer -= dt;

        if (tracker.DisplayTimer > 0f)
        {
            tracker.DisplayTimer -= dt;
            if (tracker.DisplayTimer <= 0f)
                tracker.LastLabel = "None";
        }

        Vector3 curFwd = handBone.TransformDirection(localFingerForwardAxis).normalized;

        if (tracker.HasPrev && tracker.CooldownTimer <= 0f)
        {
            Vector3 angularDelta = (curFwd - tracker.PrevForward) / dt;
            Vector3 refUp = xrCamera != null ? xrCamera.up : Vector3.up;
            Vector3 refRight = xrCamera != null ? xrCamera.right : Vector3.right;

            float upSpeed = Vector3.Dot(angularDelta, refUp);
            float absRight = Mathf.Abs(Vector3.Dot(angularDelta, refRight));

            // Strictly upward wrist flick
            if (upSpeed >= flickSpeedThreshold && upSpeed >= absRight)
            {
                tracker.CooldownTimer = flickCooldown;
                tracker.DisplayTimer = flickDisplayDuration;

                if (locked)
                {
                    // Flicked a technique that isn't unlocked yet -> mentor explains instead of casting.
                    tracker.LastLabel = "Locked";
                    TechniqueWarnings.ReportNotLearned(Stats, isLeftHand ? "Red" : "Blue",
                        isLeftHand ? PlayerStats.FirstTechniqueExperience : PlayerStats.SecondTechniqueExperience);
                }
                else if (isLeftHand)
                {
                    tracker.LastLabel = "Red";
                    OnRedFlick?.Invoke();
                }
                else
                {
                    tracker.LastLabel = "Blue";
                    OnBlueFlick?.Invoke();
                }
            }
        }

        tracker.PrevForward = curFwd;
        tracker.HasPrev = true;
        return string.IsNullOrEmpty(tracker.LastLabel) ? "None" : tracker.LastLabel;
    }

    protected override string FormatHudText()
    {
        return
            $"Left Hand State: {leftHandState}, Flick State: {leftLastTechnique}\n" +
            $"Right Hand State: {rightHandState}, Flick State: {rightLastTechnique}";
    }
}
