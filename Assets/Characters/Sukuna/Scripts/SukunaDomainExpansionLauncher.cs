using System;
using Unity.XR.CoreUtils;
using UnityEngine;
using JJK.Networking;

/// <summary>
/// Listens for SukunaGestureRecognizer.OnMalevolentShrineCast and spawns Sukuna's DomainExpansion prefab
/// below the ground so it rises, snaps Sukuna to CasterAnchor, tints the skybox dark red, and unleashes
/// a relentless barrage of Dismantle & Cleave slashes.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(65)]
public class SukunaDomainExpansionLauncher : MonoBehaviour
{
    [Header("References")]
    public SukunaGestureRecognizer gestureRecognizer;
    public PlayerVoiceEmitter voiceEmitter;
    public GameObject domainExpansionPrefab;
    public Transform xrOriginTransform;
    public Transform xrCamera;

    [Header("Voice Clips (3D Behind Headset)")]
    public AudioClip ryouikiTenkaiClip;
    public AudioClip fukumaMizushiClip;

    [Header("Placement")]
    public float groundY = 0f;

    /// <summary>Fired when Malevolent Shrine is actually cast.</summary>
    public event Action OnDomainCast;

    private float _worldScale = 100f;
    private GameObject _activeDomain;
    private PlayerStats _stats;

    private void Awake()
    {
        _stats = GetComponent<PlayerStats>();
        if (gestureRecognizer == null)
            gestureRecognizer = GetComponent<SukunaGestureRecognizer>();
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

        DetectWorldScale();
    }

    private void OnEnable()
    {
        if (gestureRecognizer != null)
            gestureRecognizer.OnMalevolentShrineCast += HandleMalevolentShrineCast;
    }

    private void OnDisable()
    {
        if (gestureRecognizer != null)
            gestureRecognizer.OnMalevolentShrineCast -= HandleMalevolentShrineCast;
    }

    private void DetectWorldScale()
    {
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (string.Equals(t.name, "head", StringComparison.OrdinalIgnoreCase))
            {
                float headHeight = t.position.y - transform.position.y;
                _worldScale = headHeight > 20f ? (headHeight / 1.56f) : 1f;
                return;
            }
        }
    }

    private void HandleMalevolentShrineCast()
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
            voiceEmitter.PlayDomainSequence(ryouikiTenkaiClip, fukumaMizushiClip);
        OnDomainCast?.Invoke();
        MultiplayerCombatEvents.RaiseLocalDomainStarted();

        // Align shrine forward (+Z) with Sukuna's horizontal look direction
        Vector3 flatFwd = xrCamera != null ? xrCamera.forward : transform.forward;
        flatFwd.y = 0f;
        if (flatFwd.sqrMagnitude < 0.001f) flatFwd = Vector3.forward;
        flatFwd.Normalize();
        Quaternion domainRot = Quaternion.LookRotation(flatFwd, Vector3.up);

        // Compute resting root position so CasterAnchor XZ lands directly at Sukuna's current XZ and root Y = groundY
        Vector3 playerXZ = xrCamera != null
            ? new Vector3(xrCamera.position.x, groundY, xrCamera.position.z)
            : new Vector3(transform.position.x, groundY, transform.position.z);

        Transform prefabAnchor = domainExpansionPrefab.transform.Find("CasterAnchor");
        Vector3 anchorLocalXZ = prefabAnchor != null
            ? new Vector3(prefabAnchor.localPosition.x, 0f, prefabAnchor.localPosition.z)
            : Vector3.zero;
        Vector3 targetRootPos = playerXZ - (domainRot * anchorLocalXZ);
        targetRootPos.y = groundY;

        GameObject domainGo = Instantiate(domainExpansionPrefab, targetRootPos, domainRot);
        _activeDomain = domainGo;
        var ctrl = domainGo.GetComponent<SukunaDomainExpansionController>();
        if (ctrl == null)
            ctrl = domainGo.AddComponent<SukunaDomainExpansionController>();

        ctrl.BeginDomain(targetRootPos, domainRot, groundY, _worldScale, xrOriginTransform, xrCamera);
        MultiplayerCombatEvents.RaiseLocalDomainSpawned(PlayableCharacter.Sukuna, targetRootPos, domainRot);
    }
}
