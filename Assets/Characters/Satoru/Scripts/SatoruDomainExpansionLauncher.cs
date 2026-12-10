using System;
using Unity.XR.CoreUtils;
using UnityEngine;
using JJK.Networking;

/// <summary>
/// Listens for SatoruGestureRecognizer.OnUnlimitedVoidCast and spawns Satoru's Unlimited Void
/// DomainExpansion prefab centered around CasterAnchor so the cast + idle animation kicks in
/// and any Ko-Guy caught inside DomainBarrier instantly freezes in place.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(65)]
public class SatoruDomainExpansionLauncher : MonoBehaviour
{
    [Header("References")]
    public SatoruGestureRecognizer gestureRecognizer;
    public PlayerVoiceEmitter voiceEmitter;
    public GameObject domainExpansionPrefab;
    public Transform xrOriginTransform;
    public Transform xrCamera;

    [Header("Voice Clips (3D Behind Headset)")]
    public AudioClip ryouikiTenkaiClip;
    public AudioClip muryokushoClip;

    /// <summary>Fired when Unlimited Void is actually cast.</summary>
    public event Action OnDomainCast;

    private GameObject _activeDomain;
    private PlayerStats _stats;

    private void Awake()
    {
        _stats = GetComponent<PlayerStats>();
        if (gestureRecognizer == null)
            gestureRecognizer = GetComponent<SatoruGestureRecognizer>();
        if (voiceEmitter == null)
            voiceEmitter = GetComponent<PlayerVoiceEmitter>();

        if (xrOriginTransform == null)
        {
            var xrOrigin = GetComponentInParent<XROrigin>();
            if (xrOrigin == null)
                xrOrigin = FindAnyObjectByType<XROrigin>();
            if (xrOrigin != null)
                xrOriginTransform = xrOrigin.transform;
        }

        if (xrCamera == null)
            xrCamera = gestureRecognizer != null && gestureRecognizer.xrCamera != null
                ? gestureRecognizer.xrCamera
                : (Camera.main != null ? Camera.main.transform : null);
    }

    private void OnEnable()
    {
        if (gestureRecognizer != null)
            gestureRecognizer.OnUnlimitedVoidCast += HandleUnlimitedVoidCast;
    }

    private void OnDisable()
    {
        if (gestureRecognizer != null)
            gestureRecognizer.OnUnlimitedVoidCast -= HandleUnlimitedVoidCast;
    }

    private void HandleUnlimitedVoidCast()
    {
        if (_activeDomain != null || domainExpansionPrefab == null)
            return;

        // Domain Clash lockout & stun/countdown freeze
        if (MultiplayerCombatEvents.IsAnyDomainActive || MultiplayerCombatEvents.IsInputFrozen)
            return;

        if (_stats == null || !_stats.HasDomainExpansion || !_stats.TrySpendFullCombo())
            return;

        if (xrCamera == null && gestureRecognizer != null)
            xrCamera = gestureRecognizer.xrCamera;

        if (voiceEmitter != null)
            voiceEmitter.PlayDomainSequence(ryouikiTenkaiClip, muryokushoClip);
        OnDomainCast?.Invoke();
        MultiplayerCombatEvents.RaiseLocalDomainStarted();

        // In Satoru's DomainExpansion prefab, Hemisphere/Circle are at (-800,0,0), CasterAnchor is at (-500,0,0),
        // and center is (0,0,0). Align prefab +X with Satoru's horizontal look direction so the black hole &
        // expanding white circle originate directly behind Satoru.
        Vector3 flatFwd = xrCamera != null ? xrCamera.forward : transform.forward;
        flatFwd.y = 0f;
        if (flatFwd.sqrMagnitude < 0.001f) flatFwd = Vector3.forward;
        flatFwd.Normalize();
        Quaternion domainRot = Quaternion.LookRotation(flatFwd, Vector3.up) * Quaternion.Euler(0f, -90f, 0f);

        float baseY = xrOriginTransform != null ? xrOriginTransform.position.y : transform.position.y;
        Vector3 casterPos = xrCamera != null
            ? new Vector3(xrCamera.position.x, baseY, xrCamera.position.z)
            : new Vector3(transform.position.x, baseY, transform.position.z);

        Transform prefabAnchor = domainExpansionPrefab.transform.Find("CasterAnchor");
        Vector3 anchorLocal = prefabAnchor != null ? prefabAnchor.localPosition : new Vector3(-500f, 0f, 0f);
        Vector3 spawnRootPos = casterPos - (domainRot * anchorLocal);

        GameObject domainGo = Instantiate(domainExpansionPrefab, spawnRootPos, domainRot);
        _activeDomain = domainGo;
        var ctrl = domainGo.GetComponent<SatoruDomainExpansionController>();
        if (ctrl == null)
            ctrl = domainGo.AddComponent<SatoruDomainExpansionController>();

        ctrl.BindPlayerOrigin(xrOriginTransform);
        ctrl.PlayFromStart();
        MultiplayerCombatEvents.RaiseLocalDomainSpawned(PlayableCharacter.Gojo, spawnRootPos, domainRot);
    }
}
