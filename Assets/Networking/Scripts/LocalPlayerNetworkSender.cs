using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace JJK.Networking
{
    /// <summary>
    /// Samples the active local player's root position, HMD yaw, walking state, and 38 synchronized
    /// upper-body + finger bone rotations at a fixed tick rate, and broadcasts technique, damage,
    /// and Domain Expansion events over an INetworkTransport.
    /// </summary>
    [DisallowMultipleComponent]
    public class LocalPlayerNetworkSender : MonoBehaviour
    {
        [Header("Network Tick Rate")]
        [Range(10f, 90f)] public float poseSendRateHz = 30f;
        [Tooltip("Horizontal speed threshold (real-world m/s) above which the player counts as walking.")]
        public float walkSpeedThresholdMetersPerSec = 0.35f;

        private INetworkTransport _transport;
        private GameObject _boundCharacterGo;
        private Transform _xrCamera;
        private PlayerStats _stats;
        private SukunaDismantleLauncher _sukunaDismantle;
        private SukunaDomainExpansionLauncher _sukunaDomain;
        private SatoruLimitlessLauncher _satoruLimitless;
        private SatoruDomainExpansionLauncher _satoruDomain;

        private readonly Transform[] _localBones = new Transform[SyncedBoneLayout.BoneCount];
        private PlayerPoseSnapshot _snapshot = PlayerPoseSnapshot.CreateAllocated();
        private readonly MemoryStream _writeStream = new MemoryStream(1024);
        private BinaryWriter _writer;

        private float _worldScale = 100f;
        private float _sendAccumulator;
        private Vector3 _prevRootPos;
        private bool _hasPrevPos;

        private void Awake()
        {
            _writer = new BinaryWriter(_writeStream);
        }

        private void OnEnable()
        {
            MultiplayerCombatEvents.OnLocalAttackSpawned += HandleLocalAttackSpawned;
            MultiplayerCombatEvents.OnLocalAttackHitRemotePlayer += HandleLocalAttackHitRemotePlayer;
            MultiplayerCombatEvents.OnLocalRedCarvedStaticObject += HandleLocalRedCarvedStaticObject;
            MultiplayerCombatEvents.OnLocalDomainSpawned += HandleLocalDomainSpawned;
            MultiplayerCombatEvents.OnLocalDomainEnded += HandleLocalDomainEnded;
            ShibuyaSliceableBuilding.AnyBuildingSlicedForNetwork += HandleBuildingSlicedForNetwork;
        }

        private void OnDisable()
        {
            MultiplayerCombatEvents.OnLocalAttackSpawned -= HandleLocalAttackSpawned;
            MultiplayerCombatEvents.OnLocalAttackHitRemotePlayer -= HandleLocalAttackHitRemotePlayer;
            MultiplayerCombatEvents.OnLocalRedCarvedStaticObject -= HandleLocalRedCarvedStaticObject;
            MultiplayerCombatEvents.OnLocalDomainSpawned -= HandleLocalDomainSpawned;
            MultiplayerCombatEvents.OnLocalDomainEnded -= HandleLocalDomainEnded;
            ShibuyaSliceableBuilding.AnyBuildingSlicedForNetwork -= HandleBuildingSlicedForNetwork;
            UnbindLocalCharacter();
        }

        private void OnDestroy()
        {
            UnbindLocalCharacter();
            _writer?.Dispose();
            _writeStream?.Dispose();
        }

        public void SetTransport(INetworkTransport transport)
        {
            _transport = transport;
        }

        private void LateUpdate()
        {
            if (_transport == null || !_transport.IsConnected)
                return;

            EnsureBoundToActivePlayer();
            if (_boundCharacterGo == null)
                return;

            float dt = Time.deltaTime;
            _sendAccumulator += dt;
            float interval = 1f / Mathf.Max(1f, poseSendRateHz);
            if (_sendAccumulator < interval)
                return;

            _sendAccumulator %= interval;
            SampleAndSendPose(interval);
        }

        private void EnsureBoundToActivePlayer()
        {
            PlayerStats activeStats = PlayerStats.Active;
            GameObject activeGo = activeStats != null ? activeStats.gameObject : null;
            if (activeGo == _boundCharacterGo)
                return;

            UnbindLocalCharacter();
            if (activeGo == null)
                return;

            _boundCharacterGo = activeGo;
            _stats = activeStats;
            _hasPrevPos = false;

            var driver = activeGo.GetComponent<PlayerBodyTrackingDriver>();
            _xrCamera = driver != null && driver.xrCamera != null
                ? driver.xrCamera
                : (Camera.main != null ? Camera.main.transform : null);

            // Resolve bone transforms & world scale
            var lookup = new Dictionary<string, Transform>(StringComparer.OrdinalIgnoreCase);
            foreach (Transform t in activeGo.GetComponentsInChildren<Transform>(true))
            {
                if (!lookup.ContainsKey(t.name))
                    lookup[t.name] = t;
            }
            for (int i = 0; i < SyncedBoneLayout.BoneCount; i++)
                lookup.TryGetValue(SyncedBoneLayout.BoneNames[i], out _localBones[i]);

            if (lookup.TryGetValue("head", out Transform head))
            {
                float headH = head.position.y - activeGo.transform.position.y;
                _worldScale = headH > 20f ? (headH / 1.56f) : 1f;
            }

            // Subscribe to combat events
            if (_stats != null)
                _stats.OnHealthDamaged += HandleHealthDamaged;

            _sukunaDismantle = activeGo.GetComponent<SukunaDismantleLauncher>();
            if (_sukunaDismantle != null)
                _sukunaDismantle.OnSlashLaunched += HandleSukunaSlashLaunched;

            _sukunaDomain = activeGo.GetComponent<SukunaDomainExpansionLauncher>();
            if (_sukunaDomain != null)
                _sukunaDomain.OnDomainCast += HandleSukunaDomainCast;

            _satoruLimitless = activeGo.GetComponent<SatoruLimitlessLauncher>();
            if (_satoruLimitless != null)
                _satoruLimitless.OnLimitlessLaunched += HandleSatoruLimitlessLaunched;

            _satoruDomain = activeGo.GetComponent<SatoruDomainExpansionLauncher>();
            if (_satoruDomain != null)
                _satoruDomain.OnDomainCast += HandleSatoruDomainCast;
        }

        private void UnbindLocalCharacter()
        {
            if (_stats != null)
                _stats.OnHealthDamaged -= HandleHealthDamaged;
            if (_sukunaDismantle != null)
                _sukunaDismantle.OnSlashLaunched -= HandleSukunaSlashLaunched;
            if (_sukunaDomain != null)
                _sukunaDomain.OnDomainCast -= HandleSukunaDomainCast;
            if (_satoruLimitless != null)
                _satoruLimitless.OnLimitlessLaunched -= HandleSatoruLimitlessLaunched;
            if (_satoruDomain != null)
                _satoruDomain.OnDomainCast -= HandleSatoruDomainCast;

            _boundCharacterGo = null;
            _stats = null;
            _sukunaDismantle = null;
            _sukunaDomain = null;
            _satoruLimitless = null;
            _satoruDomain = null;
        }

        private void SampleAndSendPose(float sampleDeltaSeconds)
        {
            Vector3 rootPos = _boundCharacterGo.transform.position;
            bool isWalking = false;
            if (_hasPrevPos && sampleDeltaSeconds > 0.0001f)
            {
                Vector3 horizDelta = rootPos - _prevRootPos;
                horizDelta.y = 0f;
                float speedMetersPerSec = (horizDelta.magnitude / _worldScale) / sampleDeltaSeconds;
                isWalking = speedMetersPerSec >= walkSpeedThresholdMetersPerSec;
            }
            _prevRootPos = rootPos;
            _hasPrevPos = true;

            float headYaw = _xrCamera != null ? _xrCamera.eulerAngles.y : _boundCharacterGo.transform.eulerAngles.y;

            _snapshot.Character = GameSettings.Character;
            _snapshot.RootPosition = rootPos;
            _snapshot.HeadYawDegrees = headYaw;
            _snapshot.IsWalking = isWalking;

            for (int i = 0; i < SyncedBoneLayout.BoneCount; i++)
            {
                Transform b = _localBones[i];
                _snapshot.UpperBodyRotations[i] = b != null ? b.localRotation : Quaternion.identity;
            }

            _writeStream.SetLength(0);
            _writeStream.Position = 0;
            _snapshot.Write(_writer);
            _writer.Flush();
            _transport.Send(_writeStream.ToArray(), reliable: false);
        }

        private void SendCombatEvent(NetworkMessageType type, RemoteTechniqueKind technique, float value = 0f)
        {
            if (_transport == null || !_transport.IsConnected)
                return;

            var evt = new PlayerCombatEvent
            {
                Type = type,
                Character = GameSettings.Character,
                Technique = technique,
                Value = value
            };

            _writeStream.SetLength(0);
            _writeStream.Position = 0;
            evt.Write(_writer);
            _writer.Flush();
            _transport.Send(_writeStream.ToArray(), reliable: true);
        }

        private void HandleHealthDamaged(float oldHealth, float newHealth, float maxHealth)
        {
            SendCombatEvent(NetworkMessageType.DamageEvent, RemoteTechniqueKind.None, oldHealth - newHealth);
            if (MultiplayerCombatEvents.IsMultiplayerActive && newHealth <= 0f)
            {
                SendCombatEvent(NetworkMessageType.PlayerDiedEvent, RemoteTechniqueKind.None, 0f);
                MultiplayerCombatEvents.RaiseLocalPlayerDied();
            }
        }

        private void HandleLocalAttackSpawned(RemoteTechniqueKind technique, Vector3 spawnPos, Vector3 travelDir, Vector3 slashAxis)
        {
            if (_transport == null || !_transport.IsConnected)
                return;

            var pkt = new AttackSpawnEvent
            {
                Caster = GameSettings.Character,
                Technique = technique,
                SpawnPosition = spawnPos,
                TravelDirection = travelDir,
                SlashAxis = slashAxis
            };
            _writeStream.SetLength(0);
            _writeStream.Position = 0;
            pkt.Write(_writer);
            _writer.Flush();
            _transport.Send(_writeStream.ToArray(), reliable: true);
        }

        private void HandleLocalAttackHitRemotePlayer(RemoteTechniqueKind technique, float damage)
        {
            SendCombatEvent(NetworkMessageType.PlayerHitEvent, technique, damage);
        }

        private void HandleBuildingSlicedForNetwork(string stableId, int slashId, int deterministicSeed, Vector3[] cutPoints, Vector3[] cutNormals)
        {
            if (_transport == null || !_transport.IsConnected)
                return;

            var pkt = new BuildingSliceEvent
            {
                BuildingStableId = stableId,
                SlashId = slashId,
                DeterministicSeed = deterministicSeed,
                CutPoints = cutPoints,
                CutNormals = cutNormals
            };
            _writeStream.SetLength(0);
            _writeStream.Position = 0;
            pkt.Write(_writer);
            _writer.Flush();
            _transport.Send(_writeStream.ToArray(), reliable: true);
        }

        private void HandleLocalRedCarvedStaticObject(string hierarchyPath, Vector3 rayOrigin, Vector3 rayDir, float holeRadius)
        {
            if (_transport == null || !_transport.IsConnected)
                return;

            var pkt = new BuildingHoleEvent
            {
                TargetHierarchyPath = hierarchyPath,
                RayOrigin = rayOrigin,
                RayDirection = rayDir,
                HoleRadius = holeRadius
            };
            _writeStream.SetLength(0);
            _writeStream.Position = 0;
            pkt.Write(_writer);
            _writer.Flush();
            _transport.Send(_writeStream.ToArray(), reliable: true);
        }

        private void HandleLocalDomainSpawned(PlayableCharacter caster, Vector3 rootPos, Quaternion rootRot)
        {
            if (_transport == null || !_transport.IsConnected)
                return;

            var pkt = new DomainSpawnPacket
            {
                Caster = caster,
                RootPosition = rootPos,
                RootRotation = rootRot
            };
            _writeStream.SetLength(0);
            _writeStream.Position = 0;
            pkt.Write(_writer);
            _writer.Flush();
            _transport.Send(_writeStream.ToArray(), reliable: true);
        }

        private void HandleLocalDomainEnded()
        {
            SendCombatEvent(NetworkMessageType.DomainEndedEvent, RemoteTechniqueKind.None, 0f);
        }

        private void HandleSukunaSlashLaunched(bool isLeftHand)
        {
            SendCombatEvent(NetworkMessageType.TechniqueEvent, isLeftHand ? RemoteTechniqueKind.Cleave : RemoteTechniqueKind.Dismantle);
        }

        private void HandleSatoruLimitlessLaunched(bool isRed)
        {
            SendCombatEvent(NetworkMessageType.TechniqueEvent, isRed ? RemoteTechniqueKind.Red : RemoteTechniqueKind.Blue);
        }

        private void HandleSukunaDomainCast()
        {
            SendCombatEvent(NetworkMessageType.DomainCastEvent, RemoteTechniqueKind.MalevolentShrine);
        }

        private void HandleSatoruDomainCast()
        {
            SendCombatEvent(NetworkMessageType.DomainCastEvent, RemoteTechniqueKind.UnlimitedVoid);
        }
    }
}
