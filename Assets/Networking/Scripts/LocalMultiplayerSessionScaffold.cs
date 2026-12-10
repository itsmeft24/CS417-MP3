using System.IO;
using UnityEngine;

namespace JJK.Networking
{
    /// <summary>
    /// High-level 1v1 LAN multiplayer session scaffold.
    /// Connects an INetworkTransport (swap in UDP/LiteNetLib/Mirror/NGO later) to:
    ///  - LocalPlayerNetworkSender (outgoing local poses, attacks, building slices/holes, hits, domain events)
    ///  - RemotePlayerAvatarController (remote avatar animation, facials, and upper-body pose sync)
    ///  - Attacker-authoritative environmental sync (deterministic building debris + Red holes)
    ///  - Remote attack replicas (visuals + Blue/Red opponent movement fields)
    ///  - Domain Expansion lockout (blocks the other player's Domain while one is active)
    ///  - Victory notification on opponent death & Ko-Guy disabling during multiplayer.
    /// Does not modify GameSettings so each player controls audio/text/accessibility independently.
    /// </summary>
    [DisallowMultipleComponent]
    public class LocalMultiplayerSessionScaffold : MonoBehaviour
    {
        [Header("Remote Avatar & Attack Prefabs")]
        public RemotePlayerAvatarController remoteSukunaPrefab;
        public RemotePlayerAvatarController remoteSatoruPrefab;
        public GameObject blueOrbPrefab;
        public GameObject redOrbPrefab;

        [Header("World Scale")]
        public float worldScale = 100f;

        [Header("Local Loopback Testing (No Network Dependency Required)")]
        [Tooltip("When enabled, loops local packets back to a mirrored remote avatar so you can test locally.")]
        public bool enableLocalLoopbackMirror = false;
        [Tooltip("World-space offset (real-world meters, auto-scaled) for the loopback mirror avatar.")]
        public Vector3 loopbackOffsetMeters = new Vector3(0f, 0f, 3.0f);
        [Tooltip("Simulated one-way network latency in milliseconds for loopback testing.")]
        [Range(0f, 200f)] public float simulatedLatencyMs = 0f;

        private INetworkTransport _transport;
        private LocalPlayerNetworkSender _sender;
        private MultiplayerVictoryPopup _victoryPopup;
        private RemotePlayerAvatarController _remoteAvatar;
        private PlayableCharacter _remoteCharacter;
        private PlayerPoseSnapshot _incomingSnapshot = PlayerPoseSnapshot.CreateAllocated();
        private Material _remoteSlashMaterial;

        private bool _localDomainActive;
        private bool _remoteDomainActive;
        private GameObject _activeRemoteDomain;

        public RemotePlayerAvatarController RemoteAvatar => _remoteAvatar;

        /// <summary>Raised for lobby/match control packets (ClockSync, MatchStart, Rematch, Quit).</summary>
        public event System.Action<NetworkMessageType, BinaryReader> OnControlPacketReceived;

        /// <summary>Raised when the remote opponent's health reaches 0.</summary>
        public event System.Action OnRemotePlayerDied;

        private void Awake()
        {
            _sender = GetComponent<LocalPlayerNetworkSender>();
            if (_sender == null)
                _sender = gameObject.AddComponent<LocalPlayerNetworkSender>();

            _victoryPopup = GetComponent<MultiplayerVictoryPopup>();
            if (_victoryPopup == null)
                _victoryPopup = gameObject.AddComponent<MultiplayerVictoryPopup>();

            CreateRemoteSlashMaterial();
        }

        private void OnEnable()
        {
            MultiplayerCombatEvents.OnLocalDomainStarted += HandleLocalDomainStarted;
            MultiplayerCombatEvents.OnLocalDomainEnded += HandleLocalDomainEnded;
        }

        private void OnDisable()
        {
            MultiplayerCombatEvents.OnLocalDomainStarted -= HandleLocalDomainStarted;
            MultiplayerCombatEvents.OnLocalDomainEnded -= HandleLocalDomainEnded;
        }

        private void Start()
        {
            if (enableLocalLoopbackMirror && _transport == null)
            {
                var loopback = new LoopbackNetworkTransport(simulatedLatencyMs);
                AttachTransport(loopback);
                loopback.Connect();
            }
        }

        private void OnDestroy()
        {
            DetachTransport();
            if (_remoteSlashMaterial != null)
                Destroy(_remoteSlashMaterial);
        }

        private void Update()
        {
            _transport?.Poll();
        }

        private void CreateRemoteSlashMaterial()
        {
            Shader s = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            _remoteSlashMaterial = new Material(s) { name = "M_RemoteDismantleSlash_Runtime" };
            Color crimson = new Color(4.5f, 0.12f, 0.12f, 1f);
            if (_remoteSlashMaterial.HasProperty("_BaseColor")) _remoteSlashMaterial.SetColor("_BaseColor", crimson);
            if (_remoteSlashMaterial.HasProperty("_Color")) _remoteSlashMaterial.SetColor("_Color", crimson);
        }

        /// <summary>Binds any INetworkTransport implementation (LAN UDP, NGO, Mirror, Loopback, etc.).</summary>
        public void AttachTransport(INetworkTransport transport)
        {
            DetachTransport();
            _transport = transport;
            if (_transport != null)
            {
                _transport.OnDataReceived += HandleDataReceived;
                _transport.OnPeerConnected += HandlePeerConnected;
                _transport.OnPeerDisconnected += HandlePeerDisconnected;
                MultiplayerCombatEvents.IsMultiplayerActive = true;
                // Ko-Guys cannot exist during multiplayer
                KoGuySpawner.StopSpawningAndClear();
            }
            _sender.SetTransport(_transport);
        }

        public void DetachTransport()
        {
            if (_transport != null)
            {
                _transport.OnDataReceived -= HandleDataReceived;
                _transport.OnPeerConnected -= HandlePeerConnected;
                _transport.OnPeerDisconnected -= HandlePeerDisconnected;
                _transport = null;
            }
            if (_sender != null)
                _sender.SetTransport(null);

            _localDomainActive = false;
            _remoteDomainActive = false;
            DestroyActiveRemoteDomain();
            MultiplayerCombatEvents.IsMultiplayerActive = false;
            MultiplayerCombatEvents.IsAnyDomainActive = false;
            MultiplayerCombatEvents.IsStunnedByUnlimitedVoid = false;
        }

        private void HandlePeerConnected()
        {
            MultiplayerCombatEvents.IsMultiplayerActive = true;
            KoGuySpawner.StopSpawningAndClear();
        }

        private void HandlePeerDisconnected()
        {
            _remoteDomainActive = false;
            DestroyActiveRemoteDomain();
            UpdateDomainLockoutFlag();

            if (_remoteAvatar != null)
            {
                Destroy(_remoteAvatar.gameObject);
                _remoteAvatar = null;
            }
        }

        private void HandleLocalDomainStarted()
        {
            _localDomainActive = true;
            UpdateDomainLockoutFlag();
        }

        private void HandleLocalDomainEnded()
        {
            _localDomainActive = false;
            UpdateDomainLockoutFlag();
        }

        private void UpdateDomainLockoutFlag()
        {
            MultiplayerCombatEvents.IsAnyDomainActive = _localDomainActive || _remoteDomainActive;
        }

        private void HandleDataReceived(byte[] data)
        {
            if (data == null || data.Length == 0)
                return;

            using (var ms = new MemoryStream(data))
            using (var reader = new BinaryReader(ms))
            {
                var msgType = (NetworkMessageType)reader.ReadByte();
                switch (msgType)
                {
                    case NetworkMessageType.PoseSnapshot:
                        _incomingSnapshot.ReadBody(reader);
                        if (enableLocalLoopbackMirror)
                        {
                            _incomingSnapshot.RootPosition += loopbackOffsetMeters * worldScale;
                            _incomingSnapshot.HeadYawDegrees = (_incomingSnapshot.HeadYawDegrees + 180f) % 360f;
                        }
                        EnsureRemoteAvatar(_incomingSnapshot.Character);
                        if (_remoteAvatar != null)
                            _remoteAvatar.ApplyPoseSnapshot(in _incomingSnapshot);
                        break;

                    case NetworkMessageType.AttackSpawnEvent:
                        var atk = new AttackSpawnEvent();
                        atk.ReadBody(reader);
                        if (!enableLocalLoopbackMirror)
                            SpawnRemoteAttackReplica(in atk);
                        break;

                    case NetworkMessageType.BuildingSliceEvent:
                        var sliceEvt = new BuildingSliceEvent();
                        sliceEvt.ReadBody(reader);
                        if (!enableLocalLoopbackMirror)
                            ApplyRemoteBuildingSlice(in sliceEvt);
                        break;

                    case NetworkMessageType.BuildingHoleEvent:
                        var holeEvt = new BuildingHoleEvent();
                        holeEvt.ReadBody(reader);
                        if (!enableLocalLoopbackMirror)
                            LimitlessRedProjectile.ApplyRemoteHoleCarve(
                                holeEvt.TargetHierarchyPath, holeEvt.RayOrigin, holeEvt.RayDirection, holeEvt.HoleRadius);
                        break;

                    case NetworkMessageType.DomainSpawnEvent:
                        var domEvt = new DomainSpawnPacket();
                        domEvt.ReadBody(reader);
                        if (!enableLocalLoopbackMirror)
                            SpawnRemoteDomainReplica(in domEvt);
                        break;

                    case NetworkMessageType.TechniqueEvent:
                    case NetworkMessageType.DamageEvent:
                    case NetworkMessageType.DomainCastEvent:
                    case NetworkMessageType.DomainEndedEvent:
                    case NetworkMessageType.PlayerHitEvent:
                    case NetworkMessageType.PlayerDiedEvent:
                        var evt = new PlayerCombatEvent();
                        evt.ReadBody(msgType, reader);
                        HandleCombatEvent(in evt);
                        break;

                    case NetworkMessageType.ClockSyncPing:
                    case NetworkMessageType.ClockSyncPong:
                    case NetworkMessageType.MatchStartSchedule:
                    case NetworkMessageType.MatchRematchVote:
                    case NetworkMessageType.MatchQuitToLobby:
                        OnControlPacketReceived?.Invoke(msgType, reader);
                        break;
                }
            }
        }

        private void HandleCombatEvent(in PlayerCombatEvent evt)
        {
            EnsureRemoteAvatar(evt.Character);

            switch (evt.Type)
            {
                case NetworkMessageType.TechniqueEvent:
                    if (_remoteAvatar != null)
                        _remoteAvatar.NotifyTechniqueUsed(evt.Technique);
                    break;

                case NetworkMessageType.DamageEvent:
                    if (_remoteAvatar != null)
                        _remoteAvatar.NotifyDamageTaken();
                    break;

                case NetworkMessageType.DomainCastEvent:
                    if (!enableLocalLoopbackMirror)
                    {
                        _remoteDomainActive = true;
                        UpdateDomainLockoutFlag();
                    }
                    if (_remoteAvatar != null)
                        _remoteAvatar.TriggerDomainExpansionSequence();
                    break;

                case NetworkMessageType.DomainEndedEvent:
                    _remoteDomainActive = false;
                    DestroyActiveRemoteDomain();
                    UpdateDomainLockoutFlag();
                    break;

                case NetworkMessageType.PlayerHitEvent:
                    // Trust the attacker: apply damage locally (5 health = 1 Ko-Guy bullet) -> triggers pronounced HUD shake
                    if (!enableLocalLoopbackMirror && PlayerStats.Active != null)
                        PlayerStats.Active.TakeDamage(evt.Value > 0f ? evt.Value : MultiplayerCombatEvents.AttackDamageAmount);
                    break;

                case NetworkMessageType.PlayerDiedEvent:
                    // Opponent died -> notify match coordinator (or show Victory directly if standalone)
                    if (!enableLocalLoopbackMirror)
                    {
                        if (OnRemotePlayerDied != null)
                            OnRemotePlayerDied.Invoke();
                        else if (_victoryPopup != null)
                            _victoryPopup.ShowVictory("VICTORY", "Your opponent has fallen.");
                    }
                    break;
            }
        }

        private void SpawnRemoteDomainReplica(in DomainSpawnPacket dom)
        {
            DestroyActiveRemoteDomain();
            _remoteDomainActive = true;
            UpdateDomainLockoutFlag();

            if (dom.Caster == PlayableCharacter.Gojo)
            {
                var launcher = FindAnyObjectByType<SatoruDomainExpansionLauncher>(FindObjectsInactive.Include);
                GameObject prefab = launcher != null ? launcher.domainExpansionPrefab : null;
                if (prefab == null)
                    return;

                _activeRemoteDomain = Instantiate(prefab, dom.RootPosition, dom.RootRotation);
                var ctrl = _activeRemoteDomain.GetComponent<SatoruDomainExpansionController>()
                           ?? _activeRemoteDomain.AddComponent<SatoruDomainExpansionController>();
                ctrl.isRemoteReplica = true;
                ctrl.PlayFromStart();
            }
            else
            {
                var launcher = FindAnyObjectByType<SukunaDomainExpansionLauncher>(FindObjectsInactive.Include);
                GameObject prefab = launcher != null ? launcher.domainExpansionPrefab : null;
                if (prefab == null)
                    return;

                _activeRemoteDomain = Instantiate(prefab, dom.RootPosition, dom.RootRotation);
                var ctrl = _activeRemoteDomain.GetComponent<SukunaDomainExpansionController>()
                           ?? _activeRemoteDomain.AddComponent<SukunaDomainExpansionController>();
                ctrl.BeginDomain(
                    dom.RootPosition,
                    dom.RootRotation,
                    dom.RootPosition.y,
                    worldScale,
                    xrOrigin: null,
                    xrCamera: null,
                    isRemoteReplica: true);
            }
        }

        private void DestroyActiveRemoteDomain()
        {
            if (_activeRemoteDomain != null)
            {
                Destroy(_activeRemoteDomain);
                _activeRemoteDomain = null;
            }
            MultiplayerCombatEvents.IsStunnedByUnlimitedVoid = false;
        }

        private void SpawnRemoteAttackReplica(in AttackSpawnEvent atk)
        {
            switch (atk.Technique)
            {
                case RemoteTechniqueKind.Dismantle:
                {
                    GameObject go = new GameObject("Remote_Dismantle_Slash");
                    var proj = go.AddComponent<DismantleSlashProjectile>();
                    proj.Initialize(
                        atk.SpawnPosition, atk.TravelDirection, atk.SlashAxis,
                        55f * worldScale, 1.4f * worldScale, 22f * worldScale,
                        0.045f * worldScale, 140f * worldScale, _remoteSlashMaterial,
                        isRemoteReplica: true);
                    break;
                }
                case RemoteTechniqueKind.Cleave:
                {
                    GameObject go = new GameObject("Remote_Cleave_Grid3x3");
                    var grid = go.AddComponent<DismantleGridProjectile>();
                    grid.Initialize(
                        atk.SpawnPosition, atk.TravelDirection, atk.SlashAxis,
                        55f * worldScale, 1.8f * worldScale, 22f * worldScale,
                        0.045f * worldScale, 140f * worldScale, _remoteSlashMaterial,
                        isRemoteReplica: true);
                    break;
                }
                case RemoteTechniqueKind.Blue:
                {
                    GameObject go = blueOrbPrefab != null
                        ? Instantiate(blueOrbPrefab, atk.SpawnPosition, Quaternion.identity)
                        : CreateFallbackSphere("Remote_Limitless_Blue", new Color(0.12f, 0.52f, 1.0f, 1f));
                    var blue = go.GetComponent<LimitlessBlueProjectile>() ?? go.AddComponent<LimitlessBlueProjectile>();
                    blue.Initialize(
                        atk.SpawnPosition, atk.TravelDirection,
                        42f * worldScale, 55f * worldScale, 0.55f * worldScale,
                        24f * worldScale, 34f * worldScale, 3.2f, 5.0f,
                        0.08f * worldScale, isRemoteReplica: true);
                    break;
                }
                case RemoteTechniqueKind.Red:
                {
                    GameObject go = redOrbPrefab != null
                        ? Instantiate(redOrbPrefab, atk.SpawnPosition, Quaternion.identity)
                        : CreateFallbackSphere("Remote_Limitless_Red", new Color(1.0f, 0.12f, 0.12f, 1f));
                    var red = go.GetComponent<LimitlessRedProjectile>() ?? go.AddComponent<LimitlessRedProjectile>();
                    red.Initialize(
                        atk.SpawnPosition, atk.TravelDirection,
                        75f * worldScale, 0.55f * worldScale, 1.65f * worldScale,
                        16f * worldScale, 42f * worldScale, 180f * worldScale,
                        0.08f * worldScale, isRemoteReplica: true);
                    break;
                }
            }
        }

        private static void ApplyRemoteBuildingSlice(in BuildingSliceEvent evt)
        {
            ShibuyaSliceableBuilding bldg = ShibuyaSliceableBuilding.FindByStableId(evt.BuildingStableId);
            if (bldg == null || evt.CutPoints == null || evt.CutNormals == null || evt.CutPoints.Length == 0)
                return;

            if (evt.CutPoints.Length == 1)
                bldg.TryApplyDismantleSlice(evt.SlashId, evt.CutPoints[0], evt.CutNormals[0], evt.DeterministicSeed, broadcastToNetwork: false);
            else
                bldg.TryApplyDismantleMultiSlice(evt.SlashId, evt.CutPoints, evt.CutNormals, evt.CutPoints.Length, 25, evt.DeterministicSeed, broadcastToNetwork: false);
        }

        private static GameObject CreateFallbackSphere(string name, Color col)
        {
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = name;
            Collider c = go.GetComponent<Collider>();
            if (c != null) Destroy(c);
            MeshRenderer mr = go.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                Shader s = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
                Material m = new Material(s);
                if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", col);
                if (m.HasProperty("_Color")) m.SetColor("_Color", col);
                mr.material = m;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
            }
            return go;
        }

        private void EnsureRemoteAvatar(PlayableCharacter character)
        {
            if (_remoteAvatar != null && _remoteCharacter == character)
                return;

            if (_remoteAvatar != null)
            {
                Destroy(_remoteAvatar.gameObject);
                _remoteAvatar = null;
            }

            RemotePlayerAvatarController prefab = character == PlayableCharacter.Gojo
                ? remoteSatoruPrefab
                : remoteSukunaPrefab;

            if (prefab == null)
            {
                string resName = character == PlayableCharacter.Gojo ? "RemoteSatoru" : "RemoteSukuna";
                prefab = Resources.Load<RemotePlayerAvatarController>(resName);
            }

            if (prefab == null)
                return;

            _remoteAvatar = Instantiate(prefab);
            _remoteAvatar.name = character == PlayableCharacter.Gojo ? "Remote_Satoru" : "Remote_Sukuna";
            _remoteCharacter = character;
        }
    }
}
