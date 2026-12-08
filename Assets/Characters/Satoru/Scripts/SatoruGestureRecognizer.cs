using System;
using UnityEngine;

/// <summary>
/// Satoru Gojo-specific gesture recognizer extending PlayerGestureRecognizer:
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
        LimitlessReady
    }

    [Header("Limitless Upward Wrist Flick Detection")]
    [Tooltip("Minimum upward angular speed of the hand forward axis (rad/sec) to trigger Blue/Red.")]
    public float flickSpeedThreshold = 3.0f;
    public float flickCooldown = 0.35f;
    public float flickDisplayDuration = 0.75f;

    [Header("Live Output (Read-Only)")]
    public HandGestureState leftHandState = HandGestureState.None;
    public HandGestureState rightHandState = HandGestureState.None;
    public string leftLastTechnique = "None";
    public string rightLastTechnique = "None";

    /// <summary>Fired when Satoru flicks his right wrist upward in LimitlessReady state.</summary>
    public event Action OnBlueFlick;

    /// <summary>Fired when Satoru flicks his left wrist upward in LimitlessReady state.</summary>
    public event Action OnRedFlick;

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

    protected override void EvaluateGestures()
    {
        bool lGrip = IsGripPressed(_leftIn);
        bool rGrip = IsGripPressed(_rightIn);
        bool lTrig = IsTriggerPressed(_leftIn);
        bool rTrig = IsTriggerPressed(_rightIn);
        bool lFace = IsFacePressed(_leftIn);
        bool rFace = IsFacePressed(_rightIn);
        bool lTouch = IsFaceOrStickTouched(_leftIn);
        bool rTouch = IsFaceOrStickTouched(_rightIn);

        leftHandState = EvaluateHandState(lGrip, lTrig, lFace, lTouch);
        rightHandState = EvaluateHandState(rGrip, rTrig, rFace, rTouch);

        SetFistStates(leftHandState == HandGestureState.Fist, rightHandState == HandGestureState.Fist);

        // Left hand upward flick -> Red; Right hand upward flick -> Blue
        leftLastTechnique = UpdateUpwardFlick(true, leftHandState, _lHand, new Vector3(-1f, 0f, 0f), ref _leftFlick);
        rightLastTechnique = UpdateUpwardFlick(false, rightHandState, _rHand, new Vector3(1f, 0f, 0f), ref _rightFlick);
    }

    private static HandGestureState EvaluateHandState(bool gripPressed, bool triggerPressed, bool facePressed, bool faceOrStickTouched)
    {
        if (facePressed && triggerPressed && gripPressed)
            return HandGestureState.Fist;

        // Grip pressed, buttons and thumbstick not touched
        if (gripPressed && !facePressed && !faceOrStickTouched)
            return HandGestureState.LimitlessReady;

        return HandGestureState.None;
    }

    private string UpdateUpwardFlick(
        bool isLeftHand,
        HandGestureState state,
        Transform handBone,
        Vector3 localFingerForwardAxis,
        ref UpFlickTracker tracker)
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

                if (isLeftHand)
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
            $"Left Hand State: {leftHandState}, Triggered: {leftLastTechnique}\n" +
            $"Right Hand State: {rightHandState}, Triggered: {rightLastTechnique}";
    }
}
