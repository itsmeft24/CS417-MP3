using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace JJK.Networking
{
    /// <summary>
    /// Drives a remote player's full-body avatar on the local client:
    ///  - Base locomotion: smoothly blends Idle and Walk cycles based on network walking state.
    ///  - Root yaw: tracks the remote player's HMD yaw.
    ///  - Upper body & hands: overrides shoulders, elbows, wrists, and all 30 finger joints in LateUpdate
    ///    using synchronized network poses (ignoring arm/hand motion from Idle/Walk).
    ///  - Facial layer: Default + periodic random Blink while idling; Attack when executing techniques;
    ///    random 50/50 Damage or Surprised when taking damage.
    ///  - Domain Expansion override: plays SuperCursedEnergy_01 -> 02 -> 03 uninhibited by synchronized
    ///    poses until the sequence finishes. For Sukuna (maskSecondDomainClipToUpperBody = true),
    ///    clip 02 preserves clip 01's overall body pose and only applies clip 02's shoulder + arm + finger poses.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(Animator))]
    public class RemotePlayerAvatarController : MonoBehaviour
    {
        public enum FacialState
        {
            Default = 0,
            Blink = 1,
            Attack = 2,
            Damage = 3,
            Surprised = 4
        }

        private enum DomainPhase
        {
            None,
            Clip01,
            Clip02,
            Clip03
        }

        [Header("Character Identity")]
        public PlayableCharacter character = PlayableCharacter.Sukuna;

        [Header("Locomotion Clips")]
        public AnimationClip idleClip;
        public AnimationClip walkClip;

        [Header("Facial Clips")]
        public AnimationClip facialDefaultClip;
        public AnimationClip facialBlinkClip;
        public AnimationClip facialAttackClip;
        public AnimationClip facialDamageClip;
        public AnimationClip facialSurprisedClip;

        [Header("Domain Expansion Sequence (SuperCursedEnergy 01 -> 02 -> 03)")]
        public AnimationClip domainClip01;
        public AnimationClip domainClip02;
        public AnimationClip domainClip03;
        [Tooltip("Enable for Sukuna: keeps clip 01's overall pose during clip 02 and only plays clip 02's shoulder + arm + finger poses.")]
        public bool maskSecondDomainClipToUpperBody = true;

        [Header("Blending & Network Smoothing")]
        public float locomotionBlendSpeed = 10f;
        public float positionLerpSpeed = 18f;
        public float yawLerpSpeed = 18f;
        public float bonePoseLerpSpeed = 24f;

        [Header("Facial Timing")]
        public float minBlinkInterval = 2.5f;
        public float maxBlinkInterval = 6.0f;
        public float attackFacialDuration = 0.9f;
        public float damageFacialDuration = 0.85f;

        public bool IsPlayingDomainSequence => _domainPhase != DomainPhase.None;

        /// <summary>Currently active remote opponent in 1v1 multiplayer (for attacker-authoritative hit checks).</summary>
        public static RemotePlayerAvatarController ActiveRemote { get; private set; }

        public Vector3 WorldCenter => transform.position + Vector3.up * (1.0f * _worldScale);
        public float WorldHitRadius => 0.75f * _worldScale;

        private float _worldScale = 100f;
        private Animator _animator;
        private PlayableGraph _graph;
        private AnimationLayerMixerPlayable _rootLayerMixer;

        // Layer 0: Base locomotion (Idle / Walk)
        private AnimationMixerPlayable _locomotionMixer;
        private AnimationClipPlayable _idlePlayable;
        private AnimationClipPlayable _walkPlayable;

        // Layer 1: Facial expressions
        private AnimationMixerPlayable _facialMixer;
        private readonly AnimationClipPlayable[] _facialPlayables = new AnimationClipPlayable[5];
        private AvatarMask _facialMask;

        // Layer 2: Domain full-body override (Clip 01, Clip 02 full-body, Clip 03)
        private AnimationMixerPlayable _domainBodyMixer;
        private AnimationClipPlayable _domain01Playable;
        private AnimationClipPlayable _domain02FullPlayable;
        private AnimationClipPlayable _domain03Playable;

        // Layer 3: Sukuna Domain Clip 02 upper-body-only (shoulders + arms + fingers)
        private AnimationClipPlayable _domain02UpperPlayable;
        private AvatarMask _upperBodyArmsMask;

        // Synchronized upper-body bone transforms & network targets
        private readonly Transform[] _syncedBones = new Transform[SyncedBoneLayout.BoneCount];
        private readonly Quaternion[] _targetBoneRots = new Quaternion[SyncedBoneLayout.BoneCount];
        private readonly Quaternion[] _currentBoneRots = new Quaternion[SyncedBoneLayout.BoneCount];
        private bool _hasPoseSnapshot;

        private Vector3 _targetPosition;
        private float _targetYawDeg;
        private bool _targetIsWalking;
        private float _walkBlend;

        // Facial state tracking
        private FacialState _facialState = FacialState.Default;
        private float _facialTimer;
        private float _nextBlinkTimer;

        // Domain sequence state
        private DomainPhase _domainPhase = DomainPhase.None;
        private float _domainPhaseTimer;

        private void Awake()
        {
            _animator = GetComponent<Animator>();
            _animator.applyRootMotion = false;
            _animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;

            EnableAllFullBodyMeshes();
            ResolveSyncedBones();

            _targetPosition = transform.position;
            _targetYawDeg = transform.eulerAngles.y;
            _nextBlinkTimer = UnityEngine.Random.Range(minBlinkInterval, maxBlinkInterval);

            BuildPlayableGraph();
        }

        private void OnEnable()
        {
            ActiveRemote = this;
        }

        private void OnDisable()
        {
            if (ActiveRemote == this) ActiveRemote = null;
        }

        private void OnDestroy()
        {
            if (ActiveRemote == this) ActiveRemote = null;
            if (_graph.IsValid())
                _graph.Destroy();
            if (_facialMask != null)
                Destroy(_facialMask);
            if (_upperBodyArmsMask != null)
                Destroy(_upperBodyArmsMask);
        }

        /// <summary>
        /// Ensures remote players render their entire character body (unlike the local first-person view).
        /// </summary>
        public void EnableAllFullBodyMeshes()
        {
            foreach (SkinnedMeshRenderer smr in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == null) continue;
                smr.enabled = true;
                smr.updateWhenOffscreen = true;
            }
        }

        private void ResolveSyncedBones()
        {
            var lookup = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
            foreach (Transform t in GetComponentsInChildren<Transform>(true))
            {
                if (!lookup.ContainsKey(t.name))
                    lookup[t.name] = t;
            }

            for (int i = 0; i < SyncedBoneLayout.BoneCount; i++)
            {
                if (lookup.TryGetValue(SyncedBoneLayout.BoneNames[i], out Transform bone))
                {
                    _syncedBones[i] = bone;
                    _targetBoneRots[i] = bone.localRotation;
                    _currentBoneRots[i] = bone.localRotation;
                }
            }
        }

        private void BuildPlayableGraph()
        {
            if (_graph.IsValid())
                _graph.Destroy();

            _graph = PlayableGraph.Create($"{gameObject.name}_RemoteAvatarGraph");
            _graph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);

            // 4 Layers:
            //   0 = Base Locomotion (Idle / Walk)
            //   1 = Facial Expressions (masked to face/eye/mouth bones)
            //   2 = Domain Expansion Base Body (SuperCursedEnergy 01 / 02 / 03)
            //   3 = Domain Expansion Clip 02 Upper-Body-Only Override (Sukuna shoulder + arm + finger mask)
            _rootLayerMixer = AnimationLayerMixerPlayable.Create(_graph, 4);

            // ---- Layer 0: Locomotion ----
            _locomotionMixer = AnimationMixerPlayable.Create(_graph, 2);
            if (idleClip != null)
            {
                _idlePlayable = AnimationClipPlayable.Create(_graph, idleClip);
                _graph.Connect(_idlePlayable, 0, _locomotionMixer, 0);
                _locomotionMixer.SetInputWeight(0, 1f);
            }
            if (walkClip != null)
            {
                _walkPlayable = AnimationClipPlayable.Create(_graph, walkClip);
                _graph.Connect(_walkPlayable, 0, _locomotionMixer, 1);
                _locomotionMixer.SetInputWeight(1, 0f);
            }
            _graph.Connect(_locomotionMixer, 0, _rootLayerMixer, 0);
            _rootLayerMixer.SetInputWeight(0, 1f);

            // ---- Layer 1: Facial Expressions ----
            _facialMask = BuildBoneMask(IsFacialBoneName);
            _facialMixer = AnimationMixerPlayable.Create(_graph, 5);
            AnimationClip[] faceClips = { facialDefaultClip, facialBlinkClip, facialAttackClip, facialDamageClip, facialSurprisedClip };
            for (int i = 0; i < 5; i++)
            {
                if (faceClips[i] != null)
                {
                    _facialPlayables[i] = AnimationClipPlayable.Create(_graph, faceClips[i]);
                    _graph.Connect(_facialPlayables[i], 0, _facialMixer, i);
                }
                _facialMixer.SetInputWeight(i, i == 0 ? 1f : 0f);
            }
            _graph.Connect(_facialMixer, 0, _rootLayerMixer, 1);
            _rootLayerMixer.SetLayerMaskFromAvatarMask(1, _facialMask);
            _rootLayerMixer.SetInputWeight(1, facialDefaultClip != null ? 1f : 0f);

            // ---- Layer 2: Domain Expansion Base Body ----
            _domainBodyMixer = AnimationMixerPlayable.Create(_graph, 3);
            if (domainClip01 != null)
            {
                _domain01Playable = AnimationClipPlayable.Create(_graph, domainClip01);
                _graph.Connect(_domain01Playable, 0, _domainBodyMixer, 0);
            }
            if (domainClip02 != null)
            {
                _domain02FullPlayable = AnimationClipPlayable.Create(_graph, domainClip02);
                _graph.Connect(_domain02FullPlayable, 0, _domainBodyMixer, 1);
            }
            if (domainClip03 != null)
            {
                _domain03Playable = AnimationClipPlayable.Create(_graph, domainClip03);
                _graph.Connect(_domain03Playable, 0, _domainBodyMixer, 2);
            }
            _graph.Connect(_domainBodyMixer, 0, _rootLayerMixer, 2);
            _rootLayerMixer.SetInputWeight(2, 0f);

            // ---- Layer 3: Domain Clip 02 Upper-Body Mask (Shoulders + Arms + Elbows + Wrists + Fingers) ----
            _upperBodyArmsMask = BuildBoneMask(IsUpperBodyArmOrFingerBoneName);
            if (domainClip02 != null)
            {
                _domain02UpperPlayable = AnimationClipPlayable.Create(_graph, domainClip02);
                _graph.Connect(_domain02UpperPlayable, 0, _rootLayerMixer, 3);
            }
            _rootLayerMixer.SetLayerMaskFromAvatarMask(3, _upperBodyArmsMask);
            _rootLayerMixer.SetInputWeight(3, 0f);

            var output = AnimationPlayableOutput.Create(_graph, "RemoteAvatarOutput", _animator);
            output.SetSourcePlayable(_rootLayerMixer);
            _graph.Play();
        }

        private AvatarMask BuildBoneMask(Func<string, bool> includePredicate)
        {
            var mask = new AvatarMask();
            var allTransforms = GetComponentsInChildren<Transform>(true);
            mask.transformCount = allTransforms.Length;

            for (int i = 0; i < allTransforms.Length; i++)
            {
                Transform t = allTransforms[i];
                string relPath = GetRelativePath(transform, t);
                mask.SetTransformPath(i, relPath);
                mask.SetTransformActive(i, includePredicate(t.name));
            }
            return mask;
        }

        private static bool IsFacialBoneName(string name)
        {
            string n = name.ToLowerInvariant();
            return n.Contains("face") || n.Contains("eye") || n.Contains("brow") ||
                   n.Contains("lid") || n.Contains("mouth") || n.Contains("lip") ||
                   n.Contains("jaw") || n.Contains("tongue") || n.Contains("cheek") ||
                   n.Contains("nose") || n.Contains("teeth") || n.Contains("facial");
        }

        private static bool IsUpperBodyArmOrFingerBoneName(string name)
        {
            for (int i = 0; i < SyncedBoneLayout.BoneCount; i++)
            {
                if (string.Equals(name, SyncedBoneLayout.BoneNames[i], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            string n = name.ToLowerInvariant();
            return n.Contains("collar") || n.Contains("_arm") || n.Contains("elbow") ||
                   n.Contains("hand") || n.Contains("finger") || n.Contains("thumb") ||
                   n.Contains("wrist") || n.Contains("shoulder");
        }

        private static string GetRelativePath(Transform root, Transform target)
        {
            if (target == root) return string.Empty;
            var stack = new Stack<string>();
            Transform cur = target;
            while (cur != null && cur != root)
            {
                stack.Push(cur.name);
                cur = cur.parent;
            }
            return string.Join("/", stack);
        }

        // ------------------------------------------------------------------ Network Receiver API

        /// <summary>Applies an incoming network pose snapshot (position, HMD yaw, walking flag, upper-body poses).</summary>
        public void ApplyPoseSnapshot(in PlayerPoseSnapshot snapshot, bool snapImmediate = false)
        {
            _targetPosition = snapshot.RootPosition;
            _targetYawDeg = snapshot.HeadYawDegrees;
            _targetIsWalking = snapshot.IsWalking;

            if (snapshot.UpperBodyRotations != null)
            {
                int count = Mathf.Min(snapshot.UpperBodyRotations.Length, SyncedBoneLayout.BoneCount);
                for (int i = 0; i < count; i++)
                {
                    _targetBoneRots[i] = snapshot.UpperBodyRotations[i];
                    if (snapImmediate || !_hasPoseSnapshot)
                        _currentBoneRots[i] = _targetBoneRots[i];
                }
            }

            if (snapImmediate || !_hasPoseSnapshot)
            {
                transform.position = _targetPosition;
                transform.rotation = Quaternion.Euler(0f, _targetYawDeg, 0f);
                _hasPoseSnapshot = true;
            }
        }

        /// <summary>Triggers the Attack facial animation when the remote player executes a technique lapse/reversal.</summary>
        public void NotifyTechniqueUsed(RemoteTechniqueKind technique)
        {
            if (technique == RemoteTechniqueKind.MalevolentShrine || technique == RemoteTechniqueKind.UnlimitedVoid)
            {
                TriggerDomainExpansionSequence();
                return;
            }

            SetFacialState(FacialState.Attack, attackFacialDuration);
        }

        /// <summary>Randomly displays Damage or Surprised facial animation when the remote player takes damage.</summary>
        public void NotifyDamageTaken()
        {
            FacialState chosen = UnityEngine.Random.value < 0.5f ? FacialState.Damage : FacialState.Surprised;
            SetFacialState(chosen, damageFacialDuration);
        }

        /// <summary>
        /// Plays the remote player's SuperCursedEnergy_01 -> 02 -> 03 Domain Expansion sequence
        /// uninhibited by synchronized body poses until the sequence completes.
        /// </summary>
        public void TriggerDomainExpansionSequence()
        {
            if (domainClip01 == null && domainClip02 == null && domainClip03 == null)
                return;

            StartDomainPhase(DomainPhase.Clip01);
        }

        // ------------------------------------------------------------------ Frame Update

        private void Update()
        {
            float dt = Time.deltaTime;
            if (dt <= 0.00001f)
                return;

            // Smooth root position & HMD yaw
            if (_hasPoseSnapshot)
            {
                float posK = 1f - Mathf.Exp(-positionLerpSpeed * dt);
                transform.position = Vector3.Lerp(transform.position, _targetPosition, posK);

                float yawK = 1f - Mathf.Exp(-yawLerpSpeed * dt);
                Quaternion targetRot = Quaternion.Euler(0f, _targetYawDeg, 0f);
                transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, yawK);
            }

            // Smooth Idle <-> Walk blend on Layer 0
            float desiredWalk = _targetIsWalking ? 1f : 0f;
            _walkBlend = Mathf.MoveTowards(_walkBlend, desiredWalk, locomotionBlendSpeed * dt);
            _locomotionMixer.SetInputWeight(0, 1f - _walkBlend);
            _locomotionMixer.SetInputWeight(1, _walkBlend);

            UpdateFacialState(dt);
            UpdateDomainSequence(dt);
        }

        private void LateUpdate()
        {
            // During Domain Expansion, SuperCursedEnergy plays completely uninhibited by synchronized poses
            if (!_hasPoseSnapshot || IsPlayingDomainSequence)
                return;

            float dt = Time.deltaTime;
            float k = 1f - Mathf.Exp(-bonePoseLerpSpeed * dt);

            for (int i = 0; i < SyncedBoneLayout.BoneCount; i++)
            {
                Transform bone = _syncedBones[i];
                if (bone == null)
                    continue;

                _currentBoneRots[i] = Quaternion.Slerp(_currentBoneRots[i], _targetBoneRots[i], k);
                bone.localRotation = _currentBoneRots[i];
            }
        }

        // ------------------------------------------------------------------ Facial State Machine

        private void SetFacialState(FacialState newState, float duration)
        {
            _facialState = newState;
            _facialTimer = duration;

            int activeIdx = (int)newState;
            for (int i = 0; i < 5; i++)
            {
                bool active = i == activeIdx && _facialPlayables[i].IsValid();
                _facialMixer.SetInputWeight(i, active ? 1f : 0f);
                if (active)
                {
                    _facialPlayables[i].SetTime(0.0);
                    _facialPlayables[i].SetSpeed(1.0);
                }
            }

            // Fallback to Default if requested facial clip is missing
            if (!_facialPlayables[activeIdx].IsValid() && _facialPlayables[0].IsValid())
                _facialMixer.SetInputWeight(0, 1f);
        }

        private void UpdateFacialState(float dt)
        {
            // Hide separate facial override layer during Domain Expansion so the cinematic owns the face
            bool showFacials = !IsPlayingDomainSequence && facialDefaultClip != null;
            _rootLayerMixer.SetInputWeight(1, showFacials ? 1f : 0f);
            if (!showFacials)
                return;

            if (_facialState == FacialState.Default)
            {
                _nextBlinkTimer -= dt;
                if (_nextBlinkTimer <= 0f && facialBlinkClip != null)
                {
                    _nextBlinkTimer = UnityEngine.Random.Range(minBlinkInterval, maxBlinkInterval);
                    SetFacialState(FacialState.Blink, Mathf.Max(0.15f, facialBlinkClip.length));
                }
                return;
            }

            _facialTimer -= dt;
            if (_facialTimer <= 0f)
                SetFacialState(FacialState.Default, 0f);
        }

        // ------------------------------------------------------------------ Domain Sequence State Machine

        private void StartDomainPhase(DomainPhase phase)
        {
            _domainPhase = phase;
            _domainPhaseTimer = 0f;

            switch (phase)
            {
                case DomainPhase.Clip01:
                    if (domainClip01 == null) { StartDomainPhase(DomainPhase.Clip02); return; }
                    _rootLayerMixer.SetInputWeight(2, 1f);
                    _rootLayerMixer.SetInputWeight(3, 0f);
                    _domainBodyMixer.SetInputWeight(0, 1f);
                    _domainBodyMixer.SetInputWeight(1, 0f);
                    _domainBodyMixer.SetInputWeight(2, 0f);
                    _domain01Playable.SetTime(0.0);
                    _domain01Playable.SetSpeed(1.0);
                    break;

                case DomainPhase.Clip02:
                    if (domainClip02 == null) { StartDomainPhase(DomainPhase.Clip03); return; }
                    _rootLayerMixer.SetInputWeight(2, 1f);
                    if (maskSecondDomainClipToUpperBody && domainClip01 != null)
                    {
                        // Sukuna special case: freeze clip 01's overall pose on base layer and play ONLY
                        // clip 02's shoulder + arm + finger poses on masked Layer 3!
                        _domainBodyMixer.SetInputWeight(0, 1f);
                        _domainBodyMixer.SetInputWeight(1, 0f);
                        _domainBodyMixer.SetInputWeight(2, 0f);
                        _domain01Playable.SetTime(domainClip01.length);
                        _domain01Playable.SetSpeed(0.0);

                        _rootLayerMixer.SetInputWeight(3, 1f);
                        _domain02UpperPlayable.SetTime(0.0);
                        _domain02UpperPlayable.SetSpeed(1.0);
                    }
                    else
                    {
                        _rootLayerMixer.SetInputWeight(3, 0f);
                        _domainBodyMixer.SetInputWeight(0, 0f);
                        _domainBodyMixer.SetInputWeight(1, 1f);
                        _domainBodyMixer.SetInputWeight(2, 0f);
                        _domain02FullPlayable.SetTime(0.0);
                        _domain02FullPlayable.SetSpeed(1.0);
                    }
                    break;

                case DomainPhase.Clip03:
                    if (domainClip03 == null) { EndDomainSequence(); return; }
                    _rootLayerMixer.SetInputWeight(2, 1f);
                    _rootLayerMixer.SetInputWeight(3, 0f);
                    _domainBodyMixer.SetInputWeight(0, 0f);
                    _domainBodyMixer.SetInputWeight(1, 0f);
                    _domainBodyMixer.SetInputWeight(2, 1f);
                    _domain03Playable.SetTime(0.0);
                    _domain03Playable.SetSpeed(1.0);
                    break;

                case DomainPhase.None:
                    EndDomainSequence();
                    break;
            }
        }

        private void UpdateDomainSequence(float dt)
        {
            if (_domainPhase == DomainPhase.None)
                return;

            _domainPhaseTimer += dt;
            switch (_domainPhase)
            {
                case DomainPhase.Clip01:
                    if (domainClip01 == null || _domainPhaseTimer >= domainClip01.length)
                        StartDomainPhase(DomainPhase.Clip02);
                    break;

                case DomainPhase.Clip02:
                    if (domainClip02 == null || _domainPhaseTimer >= domainClip02.length)
                        StartDomainPhase(DomainPhase.Clip03);
                    break;

                case DomainPhase.Clip03:
                    if (domainClip03 == null || _domainPhaseTimer >= domainClip03.length)
                        EndDomainSequence();
                    break;
            }
        }

        private void EndDomainSequence()
        {
            _domainPhase = DomainPhase.None;
            _domainPhaseTimer = 0f;
            _rootLayerMixer.SetInputWeight(2, 0f);
            _rootLayerMixer.SetInputWeight(3, 0f);
            SetFacialState(FacialState.Default, 0f);
        }
    }
}
