using System;
using System.Collections;
using UnityEngine;

/// <summary>
/// Plays character technique and Domain Expansion voice clips in 3D space from slightly behind
/// the player's logical VR headset (xrCamera), scaled cleanly to Shibuya's 100x world scale.
/// </summary>
[DisallowMultipleComponent]
public class PlayerVoiceEmitter : MonoBehaviour
{
    [Header("References")]
    public Transform xrCamera;

    [Header("3D Placement Behind Headset (Real-World Meters, Auto-Scaled)")]
    [Tooltip("Distance behind the logical headset camera where the 3D AudioSource sits (meters).")]
    public float behindHeadOffsetMeters = 0.28f;
    [Range(0f, 1f)] public float volume = 1.0f;

    private AudioSource _voiceSource;
    private Transform _sourceTransform;
    private float _worldScale = 1f;
    private Coroutine _domainSequenceRoutine;

    private void Awake()
    {
        ResolveCameraAndScale();
        EnsureAudioSource();
    }

    private void ResolveCameraAndScale()
    {
        if (xrCamera == null)
        {
            var bodyDriver = GetComponent<PlayerBodyTrackingDriver>();
            if (bodyDriver != null && bodyDriver.xrCamera != null)
                xrCamera = bodyDriver.xrCamera;
        }
        if (xrCamera == null && Camera.main != null)
            xrCamera = Camera.main.transform;

        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (string.Equals(t.name, "head", StringComparison.OrdinalIgnoreCase))
            {
                float headHeight = t.position.y - transform.position.y;
                _worldScale = headHeight > 20f ? (headHeight / 1.56f) : 1f;
                break;
            }
        }
    }

    private void EnsureAudioSource()
    {
        if (_voiceSource != null)
            return;

        GameObject go = new GameObject($"{gameObject.name}_VoiceEmitter3D");
        go.transform.SetParent(transform, false);
        _sourceTransform = go.transform;

        _voiceSource = go.AddComponent<AudioSource>();
        _voiceSource.playOnAwake = false;
        _voiceSource.loop = false;
        _voiceSource.spatialBlend = 1.0f; // Full 3D spatial audio
        _voiceSource.rolloffMode = AudioRolloffMode.Logarithmic;
        _voiceSource.minDistance = 0.5f * _worldScale;
        _voiceSource.maxDistance = 30f * _worldScale;
        _voiceSource.dopplerLevel = 0f;
        _voiceSource.volume = volume;
    }

    private void LateUpdate()
    {
        if (_sourceTransform == null)
            return;

        if (xrCamera == null && Camera.main != null)
            xrCamera = Camera.main.transform;

        if (xrCamera != null)
        {
            _sourceTransform.position = xrCamera.position - xrCamera.forward * (behindHeadOffsetMeters * _worldScale);
            _sourceTransform.rotation = xrCamera.rotation;
        }
    }

    /// <summary>Plays a single technique voice line (Kai, Hachi, Ao, Aka, etc.) from behind the headset.</summary>
    public void PlayTechniqueLine(AudioClip clip)
    {
        if (clip == null)
            return;

        EnsureAudioSource();
        UpdateSourcePositionImmediate();
        _voiceSource.volume = volume;
        _voiceSource.PlayOneShot(clip, volume);
    }

    /// <summary>
    /// Plays "Ryouiki Tenkai" followed immediately by the character's Domain name
    /// (Fukuma Mizushi / Muryokusho) from behind the headset.
    /// </summary>
    public void PlayDomainSequence(AudioClip ryouikiTenkaiClip, AudioClip domainNameClip, float gapSeconds = 0.08f)
    {
        EnsureAudioSource();
        UpdateSourcePositionImmediate();

        if (_domainSequenceRoutine != null)
            StopCoroutine(_domainSequenceRoutine);

        _domainSequenceRoutine = StartCoroutine(PlayDomainSequenceRoutine(ryouikiTenkaiClip, domainNameClip, gapSeconds));
    }

    private IEnumerator PlayDomainSequenceRoutine(AudioClip first, AudioClip second, float gapSeconds)
    {
        if (first != null)
        {
            _voiceSource.Stop();
            _voiceSource.clip = first;
            _voiceSource.volume = volume;
            _voiceSource.Play();
            yield return new WaitForSeconds(first.length + Mathf.Max(0f, gapSeconds));
        }

        if (second != null)
        {
            UpdateSourcePositionImmediate();
            _voiceSource.Stop();
            _voiceSource.clip = second;
            _voiceSource.volume = volume;
            _voiceSource.Play();
        }

        _domainSequenceRoutine = null;
    }

    private void UpdateSourcePositionImmediate()
    {
        if (_sourceTransform == null)
            return;

        if (xrCamera == null && Camera.main != null)
            xrCamera = Camera.main.transform;

        if (xrCamera != null)
            _sourceTransform.position = xrCamera.position - xrCamera.forward * (behindHeadOffsetMeters * _worldScale);
    }
}
