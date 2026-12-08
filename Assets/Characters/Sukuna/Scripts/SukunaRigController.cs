using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Dual-mode animation controller for Sukuna (CP_020_10).
/// Supports:
///  1. Animation Assets via Unity's Humanoid Animator (SukunaController.controller / AnimationClips).
///  2. Code-driven procedural animation on any of the 55 Humanoid bones or 319 original-game skeleton bones
///     (e.g. facial bones like jaw_A / L_eyebrow_A, cloth DyT_* bones, weapon sockets L_weapon / R_weapon),
///     either standalone or layered on top of playing AnimationClips in LateUpdate.
/// </summary>
[DisallowMultipleComponent]
public class SukunaRigController : MonoBehaviour
{
    [Header("Animator (Animation Assets)")]
    public Animator animator;

    [Header("Optional Head Look-At IK")]
    public Transform lookAtTarget;
    [Range(0f, 1f)] public float lookAtWeight = 0f;
    [Range(0f, 1f)] public float lookAtBodyWeight = 0.25f;
    [Range(0f, 1f)] public float lookAtHeadWeight = 0.85f;
    [Range(0f, 1f)] public float lookAtEyesWeight = 0.5f;

    private struct BoneRotationOverride
    {
        public Quaternion LocalRotation;
        public float Weight;
    }

    private readonly Dictionary<string, Transform> _bonesByName = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BoneRotationOverride> _rotationOverrides = new Dictionary<string, BoneRotationOverride>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Vector3> _additiveEulers = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
    private bool _bonesIndexed;

    private void Awake()
    {
        if (animator == null)
            animator = GetComponent<Animator>();

        IndexBones();
    }

    private void OnValidate()
    {
        if (animator == null)
            animator = GetComponent<Animator>();
    }

    /// <summary>
    /// Indexes all child bone Transforms by name for O(1) runtime lookup.
    /// </summary>
    public void IndexBones()
    {
        _bonesByName.Clear();
        foreach (Transform t in GetComponentsInChildren<Transform>(true))
        {
            if (!_bonesByName.ContainsKey(t.name))
                _bonesByName[t.name] = t;
        }
        _bonesIndexed = true;
    }

    /// <summary>
    /// Returns a Humanoid bone Transform (e.g. HumanBodyBones.Head, HumanBodyBones.RightHand).
    /// </summary>
    public Transform GetBone(HumanBodyBones humanBone)
    {
        if (animator == null || !animator.isHuman)
            return null;
        return animator.GetBoneTransform(humanBone);
    }

    /// <summary>
    /// Returns any original-game skeleton bone by exact name (e.g. "hip", "chest", "jaw_A", "R_weapon", "DyT_B_hood_A1").
    /// </summary>
    public Transform GetBone(string boneName)
    {
        if (!_bonesIndexed)
            IndexBones();

        if (string.IsNullOrEmpty(boneName))
            return null;

        _bonesByName.TryGetValue(boneName, out Transform bone);
        return bone;
    }

    /// <summary>
    /// Plays a state on the Animator Controller with optional crossfade.
    /// </summary>
    public void PlayState(string stateName, float crossFadeDuration = 0.15f, int layer = 0)
    {
        if (animator == null || string.IsNullOrEmpty(stateName))
            return;

        if (crossFadeDuration > 0f)
            animator.CrossFadeInFixedTime(stateName, crossFadeDuration, layer);
        else
            animator.Play(stateName, layer, 0f);
    }

    /// <summary>
    /// Overrides a bone's local rotation in LateUpdate (blended by weight 0..1 on top of the Animator).
    /// </summary>
    public void SetBoneLocalRotationOverride(string boneName, Quaternion localRotation, float weight = 1f)
    {
        if (string.IsNullOrEmpty(boneName))
            return;

        _rotationOverrides[boneName] = new BoneRotationOverride
        {
            LocalRotation = localRotation,
            Weight = Mathf.Clamp01(weight)
        };
    }

    public void SetBoneLocalRotationOverride(HumanBodyBones humanBone, Quaternion localRotation, float weight = 1f)
    {
        Transform bone = GetBone(humanBone);
        if (bone != null)
            SetBoneLocalRotationOverride(bone.name, localRotation, weight);
    }

    /// <summary>
    /// Applies an additive local Euler offset in LateUpdate on top of whatever AnimationClip is playing.
    /// </summary>
    public void SetBoneAdditiveEuler(string boneName, Vector3 additiveEulerAngles)
    {
        if (string.IsNullOrEmpty(boneName))
            return;
        _additiveEulers[boneName] = additiveEulerAngles;
    }

    public void SetBoneAdditiveEuler(HumanBodyBones humanBone, Vector3 additiveEulerAngles)
    {
        Transform bone = GetBone(humanBone);
        if (bone != null)
            SetBoneAdditiveEuler(bone.name, additiveEulerAngles);
    }

    /// <summary>
    /// Clears all code-driven bone overrides and additive offsets.
    /// </summary>
    public void ClearBoneOverrides()
    {
        _rotationOverrides.Clear();
        _additiveEulers.Clear();
    }

    private void LateUpdate()
    {
        if (_rotationOverrides.Count > 0)
        {
            foreach (var kvp in _rotationOverrides)
            {
                Transform bone = GetBone(kvp.Key);
                if (bone == null) continue;
                bone.localRotation = Quaternion.Slerp(bone.localRotation, kvp.Value.LocalRotation, kvp.Value.Weight);
            }
        }

        if (_additiveEulers.Count > 0)
        {
            foreach (var kvp in _additiveEulers)
            {
                Transform bone = GetBone(kvp.Key);
                if (bone == null) continue;
                bone.localRotation = bone.localRotation * Quaternion.Euler(kvp.Value);
            }
        }
    }

    private void OnAnimatorIK(int layerIndex)
    {
        if (animator == null || !animator.isHuman)
            return;

        if (lookAtTarget != null && lookAtWeight > 0.001f)
        {
            animator.SetLookAtWeight(lookAtWeight, lookAtBodyWeight, lookAtHeadWeight, lookAtEyesWeight, 0.5f);
            animator.SetLookAtPosition(lookAtTarget.position);
        }
        else
        {
            animator.SetLookAtWeight(0f);
        }
    }
}
